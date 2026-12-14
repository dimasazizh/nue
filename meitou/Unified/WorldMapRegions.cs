using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class WorldMapRegions
{
    private const int Cells = 64;
    private const string Prefix = "nue-map-layer:";
    private static PropertyInfo session = null!;
    private static FieldInfo player = null!, routerPlayer = null!, mouse = null!, uiBaseKey = null!, mapViewport = null!;
    private static MethodInfo population = null!;
    private static float extent;
    private static string layer = "elevation";
    private static bool names = true, showFill = true;
    private static int page;
    private static readonly ConditionalWeakTable<World, OverlayState> Worlds = new();

    private sealed class OverlayState(BiomeMap biomes)
    {
        public readonly int[] Regions = ReadRegions(biomes);
        public int[] Owners = [];
        public int[] DisplayCells = [];
        public Dictionary<int, LegendEntry> Entries = [];
        public KeyValuePair<int, LegendEntry>[] Legend = [];
        public Dictionary<int, Vector3> Colours = [];
        public WorldMapRegionMesh? Mesh, Borders;
        public Dictionary<int, Vector3> BorderColours = [];
        public string? Layer;
        public long RefreshAt;
    }

    private readonly record struct LegendEntry(string Label, Vector3 Colour);

    internal static void Install(ModContext context)
    {
        layer = Preferences.Current.Map;
        names = Preferences.Current.Labels;
        showFill = Preferences.Current.Fill;
        WorldMapRegionMesh.Install(context);
        var tab = NativeHud.Ui("Hud.OverviewMapTab");
        context.Harmony.Patch(AccessTools.Method(tab, "Draw"),
            prefix: new HarmonyMethod(typeof(WorldMapRegions), nameof(NativeToolbar)));
        context.Harmony.Patch(AccessTools.Method(tab, "DrawMapSurface"),
            postfix: new HarmonyMethod(typeof(WorldMapRegions), nameof(NativeLayers)));
        var game = typeof(IMod).Assembly;
        var map = game.GetType("Meitou.Game.Ui.WorldMap", true)!;
        player = AccessTools.Field(map, "<player>P");
        mapViewport = AccessTools.Field(map, "_mapViewport");
        var playerType = player.FieldType;
        var router = game.GetType("Meitou.Game.Ui.ScreenRouter", true)!;
        routerPlayer = AccessTools.Field(router, "<player>P");
        uiBaseKey = AccessTools.Field(playerType, "_uiBaseKey");
        session = AccessTools.Property(playerType, "Session");
        mouse = AccessTools.Field(player.FieldType, "Mouse");
        population = AccessTools.Method(typeof(World), "SystemOf", Type.EmptyTypes, [typeof(PopulationSystem)]);
        extent = Convert.ToSingle(AccessTools.Field(map, "MapExtent").GetRawConstantValue());
        context.Harmony.Patch(AccessTools.Method(router, "FaithfulAction"),
            prefix: new HarmonyMethod(typeof(WorldMapRegions), nameof(HandleAction)));
        context.Harmony.Patch(AccessTools.Method(map, "AddMapContent"),
            postfix: new HarmonyMethod(typeof(WorldMapRegions), nameof(BuildMapControls)) { priority = Priority.Last });
        context.Harmony.Patch(AccessTools.Method(playerType, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(WorldMapRegions), nameof(DrawOverlay)));
    }

    private static bool HandleAction(object __instance, MyGuiEvent e)
    {
        if (e.Screen != "overview" || !e.Action.StartsWith(Prefix, StringComparison.Ordinal)) return true;
        string action = e.Action[Prefix.Length..];
        Choose(action);
        // The overlay settings are external to the native base-layout cache key.
        uiBaseKey.SetValue(routerPlayer.GetValue(__instance), null);
        return false;
    }

    private static void Choose(string action)
    {
        if (action == "names") names = !names;
        else if (action == "fill") showFill = !showFill;
        else if (action == "page") page++;
        else
        {
            layer = action switch
            {
                "biomes" when layer == "political" => "combined",
                "political" when layer == "biomes" => "combined",
                "biomes" when layer == "combined" => "political",
                "political" when layer == "combined" => "biomes",
                "biomes" or "political" when action == layer => "elevation",
                _ => action
            };
            page = 0;
        }
        Preferences.Current.Map = layer;
        Preferences.Current.Labels = names;
        Preferences.Current.Fill = showFill;
        if (action != "page") Preferences.Save();
    }

    private static UiRect viewport;
    private static readonly PropertyInfo Renderer = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Renderer");
    private static readonly MethodInfo Text = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "DrawCenteredText");

    private static void NativeToolbar(object canvas, ref UiRect r, float s)
    {
        float w = Math.Min(122*s, r.Width/5);
        var button = new UiRect(r.X, r.Y, w - 3*s, 27*s);
        void Toggle(int index, string key, string label, bool on)
        {
            if (NativeHud.Tab(canvas, 0x4e554520UL + (ulong)index, button with { X = button.X + index*w }, label, on))
                Choose(key);
        }
        Toggle(0, "elevation", "Default", layer == "elevation");
        Toggle(1, "biomes", "Biomes", layer is "biomes" or "combined");
        Toggle(2, "political", "Political", layer is "political" or "combined");
        Toggle(3, "names", "Labels", names);
        Toggle(4, "fill", "Fill", showFill);
        r = r with { Y = r.Y + 32*s, Height = r.Height - 32*s };
        viewport = new(r.X + 3*s, r.Y + 3*s, r.Width - 6*s, r.Height - 48*s);
    }

    // The native map has already established its zoom transform and clip here.
    // Draw below the game's markers, pins and input handlers.
    private static void NativeLayers(object canvas, object player, UiRect imageBounds)
    {
        var clip = viewport.Intersect(imageBounds);
        if (layer == "elevation" || clip.Width <= 0 || clip.Height <= 0 || State(player) is not {} state) return;
        var renderer = Renderer.GetValue(canvas)!;
        state.Mesh!.DrawNative(renderer, imageBounds, clip, state.Colours, showFill);
        state.Borders?.DrawNative(renderer, imageBounds, clip, state.BorderColours, false, 2.5f);
        if (!names) return;
        var labels = new List<UiControl>();
        DrawNames(labels, state, imageBounds, clip);
        foreach (var label in labels)
        {
            var box = label.Bounds;
            Text.Invoke(canvas, [label.Caption, box with { X = box.X+1, Y = box.Y+1 }, 12f, Vector4.UnitW, 0f, false]);
            Text.Invoke(canvas, [label.Caption, box, 12f, Vector4.One, 0f, false]);
        }
    }

    private static void BuildMapControls(object __instance, string id, List<UiControl> controls)
    {
        if (id != "overview" || controls.Find(c => c.Name == "NueMapLayerBar") is not {} toolbar ||
            controls.Find(c => c.Name == "MapImage") is not {} map) return;
        FillMapMargins(__instance, controls, map);
        var bar = toolbar.Bounds;
        float width = bar.Width / 5;
        Button(controls, "elevation", "ELEVATION", new(bar.X, bar.Y, width - 3, bar.Height));
        Button(controls, "biomes", "BIOMES", new(bar.X + width, bar.Y, width - 3, bar.Height));
        Button(controls, "political", "POLITICAL", new(bar.X + 2 * width, bar.Y, width - 3, bar.Height));
        if (layer == "elevation") return;
        Button(controls, "names", names ? "HIDE LABELS" : "SHOW LABELS",
            new(bar.X + 3 * width, bar.Y, width - 3, bar.Height));
        Button(controls, "fill", showFill ? "HIDE OVERLAY COLOR" : "SHOW OVERLAY COLOR",
            new(bar.X + 4 * width, bar.Y, width, bar.Height));

        var owner = player.GetValue(__instance);
        if (State(owner) is not {} state) return;
        var clip = map.Bounds.Intersect(map.Clip ?? map.Bounds);
        if (clip.Width <= 0 || clip.Height <= 0) return;
        if (names) DrawNames(controls, state, map.Bounds, clip);
        if (controls.Find(c => c.Name == "NueMapLegend") is {} legend)
            DrawLegend(controls, state.Legend, legend.Bounds);
    }

    private static OverlayState? State(object? owner)
    {
        if (session.GetValue(owner) is not WorldSession current ||
            population.Invoke(current.World, null) is not PopulationSystem system || system.Data.Biomes is not {} biomes) return null;
        var state = Worlds.GetValue(current.World, _ => new OverlayState(biomes));
        bool political = layer == "political";
        bool repaint = state.Mesh is null || state.Layer != layer;
        bool combined = layer == "combined";
        if ((political || combined) && (repaint || Stopwatch.GetTimestamp() >= state.RefreshAt))
        {
            var owners = ReadOwners(system.Data, biomes.Groups.Count, state.Regions);
            repaint |= !owners.AsSpan().SequenceEqual(state.Owners);
            state.Owners = owners;
            state.RefreshAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
        }
        if (repaint)
        {
            state.Borders = null;
            if (combined)
            {
                var factions = state.Regions.Select(region => region < 0 ? -1 : state.Owners[region]).ToArray();
                state.Borders = new WorldMapRegionMesh(factions, Cells);
                state.BorderColours = factions.Where(f => f >= 0).Distinct().ToDictionary(f => f, Colour);
            }
            state.DisplayCells = political
                ? state.Regions.Select(region => region < 0 ? -1 : state.Owners[region]).ToArray()
                : state.Regions;
            state.Entries = state.DisplayCells.Where(key => key >= 0).Distinct().ToDictionary(key => key, key =>
                new LegendEntry(political ? system.Data.ShownFactionName(key, null) :
                    combined && state.Owners[key] >= 0
                        ? $"{biomes.Groups[key].Name} / {system.Data.ShownFactionName(state.Owners[key], null)}"
                        : biomes.Groups[key].Name, Colour(key)));
            state.Legend = state.Entries.OrderBy(pair => pair.Value.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
            state.Colours = state.Entries.ToDictionary(pair => pair.Key, pair => pair.Value.Colour);
            state.Mesh = new WorldMapRegionMesh(state.DisplayCells, Cells);
            state.Layer = layer;
        }

        return state;
    }

    private static void FillMapMargins(object worldMap, List<UiControl> controls, UiControl map)
    {
        if (mapViewport.GetValue(worldMap) is not UiRect viewport ||
            viewport.Width <= 0 || viewport.Height <= 0) return;

        int index = controls.IndexOf(map);
        var visible = viewport.Intersect(map.Bounds);
        if (visible == viewport) return;

        // Sample the open sea near the map texture's lower-left corner. Every margin reuses the same GPU image.
        var water = new Dictionary<string, string>(map.Properties)
        {
            ["ImageUv"] = "0.009 0.989 0.002 0.002"
        };
        var sea = new Vector4(109 / 255f, 123 / 255f, 120 / 255f, 1);
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            Add("viewport", viewport);
            return;
        }

        Add("left", new(viewport.X, viewport.Y, visible.X - viewport.X, viewport.Height));
        float right = visible.X + visible.Width;
        Add("right", new(right, viewport.Y, viewport.X + viewport.Width - right, viewport.Height));
        Add("top", new(visible.X, viewport.Y, visible.Width, visible.Y - viewport.Y));
        float bottom = visible.Y + visible.Height;
        Add("bottom", new(visible.X, bottom, visible.Width, viewport.Y + viewport.Height - bottom));

        void Add(string side, UiRect bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            controls.Insert(index++, new("NueMapSea:" + side, "ImageBox", bounds, "", "", "", true,
                water, sea, Pickable: false, Clip: viewport));
        }
    }

    private static void DrawOverlay(object __instance, List<UiControl> controls)
    {
        if (layer == "elevation" ||
            !controls.Exists(c => c.Name == "NueMapLayerBar") ||
            controls.Find(c => c.Name == "MapImage") is not {} map ||
            session.GetValue(__instance) is not WorldSession current ||
            !Worlds.TryGetValue(current.World, out var state) || state.Layer != layer || state.Mesh is null)
            return;
        var clip = map.Bounds.Intersect(map.Clip ?? map.Bounds);
        if (clip.Width <= 0 || clip.Height <= 0) return;
        int index = controls.FindLastIndex(c => c.Name.StartsWith("nue:timelight-world-map", StringComparison.Ordinal));
        if (index < 0) index = controls.IndexOf(map);
        controls.Insert(index + 1, state.Mesh.Control(map.Bounds, clip, state.Colours, -1, showFill));
        if (state.Borders != null)
            controls.Insert(index + 2, state.Borders.Control(map.Bounds, clip, state.BorderColours, -1, false));
        if (names || mouse.GetValue(__instance) is not Vector2 pointer) return;
        int hovered = state.Mesh.HoveredRegion(map.Bounds, clip, pointer);
        if (state.Entries.TryGetValue(hovered, out var region))
        {
            var target = new UiRect(pointer.X - 2, pointer.Y - 2, 4, 4);
            controls.Insert(index + 2, new("NueRegionHover", "Widget", target, "", "", "", true,
                UiTooltips.RowProperties([(region.Label, "")]), default, Pickable: true, Clip: clip));
        }
    }

    private static void DrawNames(List<UiControl> controls, OverlayState state, UiRect map, UiRect clip)
    {
        var points = new Dictionary<int, List<Vector2>>();
        float cellWidth = map.Width / Cells, cellHeight = map.Height / Cells;
        for (int i = 0; i < state.DisplayCells.Length; i++)
        {
            int key = state.DisplayCells[i];
            if (key < 0) continue;
            var area = new UiRect(map.X + i % Cells * cellWidth, map.Y + i / Cells * cellHeight,
                cellWidth, cellHeight).Intersect(clip);
            if (area.Width <= 0 || area.Height <= 0) continue;
            if (!points.TryGetValue(key, out var locations)) points[key] = locations = [];
            locations.Add(new(area.X + area.Width / 2, area.Y + area.Height / 2));
        }
        var drawn = new List<UiRect>();
        foreach (var (key, entry) in state.Legend.Where(pair => points.ContainsKey(pair.Key))
            .OrderByDescending(pair => points[pair.Key].Count))
        {
            var locations = points[key];
            var centre = locations.Aggregate(Vector2.Zero, (sum, point) => sum + point) / locations.Count;
            var anchor = locations.MinBy(point => Vector2.DistanceSquared(centre, point));
            float width = Math.Min(clip.Width, Math.Clamp(entry.Label.Length * 7f + 8, 40, 175));
            var rect = new UiRect(Math.Clamp(anchor.X - width / 2, clip.X, clip.X + clip.Width - width),
                Math.Clamp(anchor.Y - 8, clip.Y, Math.Max(clip.Y, clip.Y + clip.Height - 16)), width, 16);
            if (drawn.Any(other => other.Intersect(rect) is { Width: > 0, Height: > 0 })) continue;
            drawn.Add(rect);
            Caption(controls, "name-" + key, entry.Label, rect, clip, new(.07f, .06f, .05f, .88f), "Center VCenter");
        }
    }

    private static void DrawLegend(List<UiControl> controls, KeyValuePair<int, LegendEntry>[] entries, UiRect bounds)
    {
        if (entries.Length == 0)
        {
            Caption(controls, "empty", NueText.Get(layer == "political" ? "No controlled regions" : "No biome data"),
                bounds, bounds, default, "Center VCenter");
            return;
        }
        const int perPage = 6, columns = 3;
        int pages = (entries.Length + perPage - 1) / perPage;
        int current = page % pages;
        float reserved = pages > 1 ? bounds.Width * .14f : 0;
        float column = (bounds.Width - reserved) / columns, row = bounds.Height / 2;
        for (int i = 0; i < perPage && current * perPage + i < entries.Length; i++)
        {
            var (key, entry) = entries[current * perPage + i];
            float x = bounds.X + i % columns * column + 3, y = bounds.Y + i / columns * row;
            controls.Add(new("NueRegionSwatch-" + key, "Widget", new(x, y + row * .25f, row * .5f, row * .5f),
                "", "", "", true, new Dictionary<string, string>(), new(entry.Colour, 1), Pickable: false, Clip: bounds));
            Caption(controls, "legend-" + key, entry.Label, new(x + row * .6f, y, Math.Max(1, column - row * .6f - 6), row),
                bounds, default, "Left VCenter");
        }
        if (pages > 1) Button(controls, "page", $"{current + 1}/{pages} >",
            new(bounds.X + bounds.Width - reserved, bounds.Y, reserved, bounds.Height));
    }

    private static void Button(List<UiControl> controls, string action, string label, UiRect bounds) =>
        controls.Add(new(Prefix + action, "Button", bounds, NueText.Get(label), Prefix + action, "Kenshi_Button1Skin",
            true, new Dictionary<string, string> { ["TextAlign"] = "Center VCenter",
                ["Checked"] = (action == layer || layer == "combined" && (action is "biomes" or "political") || action == "names" && names || action == "fill" && showFill) ? "true" : "false" }, default,
            Pickable: true, Clip: bounds));

    private static void Caption(List<UiControl> controls, string name, string text, UiRect bounds, UiRect clip,
        Vector4 background, string align) =>
        controls.Add(new("NueRegion-" + name, "TextBox", bounds, text, "", "", true,
            new Dictionary<string, string> { ["TextAlign"] = align, ["FontName"] = "Kenshi_StandardFont_Small" },
            background, TextColour: new(1, .9f, .71f, 1), Pickable: false, Clip: clip));

    private static int[] ReadRegions(BiomeMap map)
    {
        var result = new int[Cells * Cells];
        for (int z = 0; z < Cells; z++)
        for (int x = 0; x < Cells; x++)
        {
            int group = map.GroupOf(x, z);
            float worldX = ((x + .5f) / Cells * 2 - 1) * extent;
            float worldZ = ((z + .5f) / Cells * 2 - 1) * extent;
            result[z * Cells + x] = group >= 0 && group < map.Groups.Count && map.IsPainted(worldX, worldZ) ? group : -1;
        }
        return result;
    }

    private static int[] ReadOwners(PopulationData data, int count, int[] regions)
    {
        var claims = new Dictionary<(int Region, int Faction), int>();
        foreach (var site in data.Sites)
        {
            if (site.Town is not {} town) continue;
            int faction = string.IsNullOrEmpty(town.Faction) ? -1 : data.FactionIndex(town.Faction);
            if (faction < 0 || faction >= data.Factions.Count || faction == data.WildlifeFaction || faction == data.PlayerFaction) continue;
            int x = (int)MathF.Floor((site.Position.X + extent) / (2 * extent) * Cells);
            int z = (int)MathF.Floor((site.Position.Z + extent) / (2 * extent) * Cells);
            if ((uint)x >= Cells || (uint)z >= Cells || regions[z * Cells + x] < 0) continue;
            var key = (regions[z * Cells + x], faction);
            claims[key] = claims.GetValueOrDefault(key) + 1;
        }
        var owners = Enumerable.Repeat(-1, count).ToArray();
        foreach (var region in claims.GroupBy(pair => pair.Key.Region))
            owners[region.Key] = region.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key.Faction).First().Key.Faction;
        return owners;
    }

    private static Vector3 Colour(int key)
    {
        float hue = key * .618034f;
        float Channel(float offset) => .42f + .51f * Math.Clamp(
            MathF.Abs((hue + offset - MathF.Floor(hue + offset)) * 6 - 3) - 1, 0, 1);
        return new(Channel(0), Channel(2f / 3), Channel(1f / 3));
    }
}
