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


namespace Nue.Unified;

internal static class WorldMapRegions
{
    private const int Cells = 64;
    private static MethodInfo population = null!;
    private static float extent;
    private static string layer = "elevation";
    private static bool names = true, showFill = true;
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
        var tab = NativeHud.Ui("Hud.OverviewMapTab");
        // Older clients have no filter card. Keep their toolbar intact.
        if (AccessTools.Method(tab,"ResolveFiltersRect") is {} resolve &&
            AccessTools.Method(tab,"DrawFiltersCard") is {} card &&
            ResolveFilterRow(tab) is {} row)
        {
            filterRow=row;
            filterRowNeedsPlayer=row.GetParameters().Length==11;
            context.Harmony.Patch(resolve,postfix:new HarmonyMethod(typeof(WorldMapRegions),nameof(ExtendFilters)));
            context.Harmony.Patch(card,postfix:new HarmonyMethod(typeof(WorldMapRegions),nameof(DrawRegionFilters)));
        }
        context.Harmony.Patch(AccessTools.Method(tab, "Draw"),
            prefix: new HarmonyMethod(typeof(WorldMapRegions), nameof(NativeToolbar)));
        context.Harmony.Patch(AccessTools.Method(tab, "DrawMapSurface"),
            postfix: new HarmonyMethod(typeof(WorldMapRegions), nameof(NativeLayers)));
        var game = typeof(IMod).Assembly;
        var map = game.GetType("Meitou.Game.Ui.WorldMap", true)!;
        population = AccessTools.Method(typeof(World), "SystemOf", Type.EmptyTypes, [typeof(PopulationSystem)]);
        extent = Convert.ToSingle(AccessTools.Field(map, "MapExtent").GetRawConstantValue());
    }

    private static void Choose(string action)
    {
        if (action == "names") names = !names;
        else if (action == "fill") showFill = !showFill;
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
        }
        Preferences.Current.Map = layer;
        Preferences.Current.Labels = names;
        Preferences.Current.Fill = showFill;
        Preferences.Save();
    }

    private static UiRect viewport;
    private static MethodInfo? filterRow;
    private static bool filterRowNeedsPlayer;
    private static MethodInfo? ResolveFilterRow(Type tab)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.ExactBinding;
        var canvas = NativeHud.Ui("Kit.KitCanvas");
        var player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        Type[] row = [typeof(float).MakeByRefType(), typeof(float), typeof(float), typeof(int),
            typeof(Vector4), typeof(string), typeof(bool), typeof(float)];
        var method = tab.GetMethod("DrawFilterRow", flags, null, [canvas, player, .. row, typeof(string)], null)
            ?? tab.GetMethod("DrawFilterRow", flags, null, [canvas, .. row], null);
        return method?.ReturnType == typeof(bool) ? method : null;
    }
    private static UiRect filterBounds;
    private const float RegionRowsHeight=3*25;

    private static void ExtendFilters(float s,ref UiRect __result)
    {
        if (viewport.Width<=0) return;
        // Map input and marker hover use this same rectangle.
        filterBounds=__result=__result with {Height=__result.Height+RegionRowsHeight*s};
    }

    private static void DrawRegionFilters(object canvas,object player,UiRect r,float s)
    {
        if (viewport.Width<=0) return;
        float y=r.Y+r.Height-(RegionRowsHeight+10)*s;
        void Row(int id,string key,string label,bool active,Vector4 colour)
        {
            // 0.50 inserted player before ref y and appended an optional icon group.
            float x=r.X+10*s, width=r.Width-20*s;
            object[] args=filterRowNeedsPlayer
                ? [canvas,player,y,x,width,id,colour,label,active,s,Type.Missing]
                : [canvas,y,x,width,id,colour,label,active,s];
            if ((bool)filterRow!.Invoke(null,args)! != active) Choose(key);
            y=(float)args[filterRowNeedsPlayer ? 2 : 1];
        }
        Row(100,"biomes","Biomes",layer is "biomes" or "combined",new(.53f,.71f,.41f,1));
        Row(101,"political","Political",layer is "political" or "combined",new(.88f,.63f,.32f,1));
        Row(102,"names","Labels",names,new(.87f,.82f,.72f,1));
    }
    private static readonly PropertyInfo Renderer = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Renderer");
    private static readonly PropertyInfo Input = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Input");
    private static readonly PropertyInfo Pointer = AccessTools.Property(Input.PropertyType, "Pointer");
    private static readonly PropertyInfo Blocked = AccessTools.Property(Input.PropertyType, "BlockedByWindow");
    private static readonly MethodInfo Hint = AccessTools.Method(Input.PropertyType,"SetTooltip",[typeof(UiRect),typeof(string)]);
    private static readonly MethodInfo Text = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "DrawCenteredText");

    private static void NativeToolbar(object canvas, object player, ref UiRect r, float s)
    {
        filterBounds=default;
        // Replica sessions do not carry the population system used by these overlays.
        if (NativeSubject.Session(player) is not Meitou.Game.Host.WorldSession)
        {
            viewport=default;
            return;
        }
        float w = Math.Min(122*s, r.Width/(filterRow==null?5:2));
        var button = new UiRect(r.X, r.Y, w - 3*s, 27*s);
        void Toggle(int index, string key, string label, bool on)
        {
            if (NativeHud.Tab(canvas, 0x4e554520UL + (ulong)index, button with { X = button.X + index*w }, label, on))
                Choose(key);
        }
        Toggle(0, "elevation", "Default", layer == "elevation");
        if (filterRow==null)
        {
            Toggle(1, "biomes", "Biomes", layer is "biomes" or "combined");
            Toggle(2, "political", "Political", layer is "political" or "combined");
            Toggle(3, "names", "Labels", names);
        }
        Toggle(filterRow==null?4:1, "fill", "Fill", showFill);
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
        var input=Input.GetValue(canvas);
        var pointer=(Vector2)Pointer.GetValue(input)!;
        int Hover(WorldMapRegionMesh mesh)=>Blocked.GetValue(input) is true || filterBounds.Contains(pointer.X,pointer.Y)
            ? -1 : mesh.HoveredRegion(imageBounds,clip,pointer);
        int hovered=Hover(state.Mesh!);
        state.Mesh!.DrawNative(renderer, imageBounds, clip, state.Colours, showFill, hovered);
        if (state.Borders is {} borders)
            borders.DrawNative(renderer,imageBounds,clip,state.BorderColours,false,Hover(borders),2.5f);
        if (!names)
        {
            if (state.Entries.TryGetValue(hovered,out var entry))
                Hint.Invoke(input,[new UiRect(pointer.X-2,pointer.Y-2,4,4),entry.Label]);
            return;
        }
        var labels = new List<(string Caption, UiRect Bounds)>();
        DrawNames(labels, state, imageBounds, clip);
        foreach (var label in labels)
        {
            var box = label.Bounds;
            Text.Invoke(canvas, [label.Caption, box with { X = box.X+1, Y = box.Y+1 }, 12f, Vector4.UnitW, 0f, false]);
            Text.Invoke(canvas, [label.Caption, box, 12f, Vector4.One, 0f, false]);
        }
    }

    private static OverlayState? State(object? owner)
    {
        if (owner == null || NativeSubject.Session(owner) is not Meitou.Game.Host.WorldSession current ||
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

    private static void DrawNames(List<(string Caption, UiRect Bounds)> controls, OverlayState state, UiRect map, UiRect clip)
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
            controls.Add((entry.Label, rect));
        }
    }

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
