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

internal static partial class WorldMapRegions
{
    private const int SamplesPerCell = 4;
    private const int BiomeSide = 64;
    private const int Cells = BiomeSide * SamplesPerCell;
    private const float SeaLevel = 100f;
    private static ModTerrain terrain = null!;
    private static MethodInfo population = null!;
    private static float extent;
    private static string layer = "elevation";
    private static bool names = true;
    private static readonly ConditionalWeakTable<World, OverlayState> Worlds = new();

    private sealed class OverlayState(BiomeMap biomes)
    {
        public readonly int[] Regions = ReadRegions(biomes);
        public int[] Owners = [];
        public int[] DisplayCells = [];
        public Dictionary<int, LegendEntry> Entries = [];
        public List<MapLabel>? Labels;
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
        terrain = context.Terrain;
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
    private static readonly PropertyInfo Input = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Input");
    private static readonly PropertyInfo Pointer = AccessTools.Property(Input.PropertyType, "Pointer");
    private static readonly PropertyInfo Blocked = AccessTools.Property(Input.PropertyType, "BlockedByWindow");
    private static readonly MethodInfo Hint = AccessTools.Method(Input.PropertyType,"SetTooltip",[typeof(UiRect),typeof(string)]);

    private static void NativeToolbar(object canvas, object player, ref UiRect r, float s)
    {
        filterBounds=default;
        // Replica sessions do not carry the population system used by these overlays.
        if (NativeSubject.Session(player) is not Meitou.Game.Host.WorldSession)
        {
            viewport=default;
            return;
        }
        float w = Math.Min(122*s, r.Width/(filterRow==null?4:1));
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
        PushClip.Invoke(renderer,[clip]);
        try { DrawLayer(); }
        finally { PopClip.Invoke(renderer,null); }

        void DrawLayer()
        {
            int hovered=Hover(state.Mesh!);
            state.Mesh!.DrawNative(renderer, imageBounds, clip, state.Colours, true, hovered);
            if (state.Borders is {} borders)
                borders.DrawNative(renderer,imageBounds,clip,state.BorderColours,false,Hover(borders),2.5f);
            if (!names)
            {
                if (state.Entries.TryGetValue(hovered,out var entry))
                    Hint.Invoke(input,[new UiRect(pointer.X-2,pointer.Y-2,4,4),entry.Label]);
                return;
            }
            DrawNames(renderer,state,imageBounds,clip);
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
            state.Labels = null;
            state.Colours = state.Entries.ToDictionary(pair => pair.Key, pair => pair.Value.Colour);
            state.Mesh = new WorldMapRegionMesh(state.DisplayCells, Cells);
            state.Layer = layer;
        }

        return state;
    }

    private static int[] ReadRegions(BiomeMap map)
    {
        // GroupOf addresses the 64x64 simulation grid. Sample the painted
        // mask and the terrain at finer intervals for the actual coast.
        var groups = new int[BiomeSide * BiomeSide];
        for (int i=0;i<groups.Length;i++)
            groups[i]=map.GroupOf(i%BiomeSide,i/BiomeSide);

        // Blend votes for the surrounding biome IDs, never the IDs themselves.
        // This rounds stair steps without inventing a third region at a seam.
        int RegionAt(int x,int z)
        {
            float u=Math.Clamp((x+.5f)/SamplesPerCell-.5f,0,BiomeSide-1);
            float v=Math.Clamp((z+.5f)/SamplesPerCell-.5f,0,BiomeSide-1);
            int left=(int)u,top=(int)v,right=Math.Min(left+1,BiomeSide-1),bottom=Math.Min(top+1,BiomeSide-1);
            float dx=u-left,dz=v-top;
            ReadOnlySpan<int> keys=[groups[top*BiomeSide+left],groups[top*BiomeSide+right],
                groups[bottom*BiomeSide+left],groups[bottom*BiomeSide+right]];
            ReadOnlySpan<float> weights=[(1-dx)*(1-dz),dx*(1-dz),(1-dx)*dz,dx*dz];
            float best=-1;
            int region=-1;
            for (int a=0;a<4;a++)
            {
                float vote=0;
                for (int b=0;b<4;b++) if (keys[a]==keys[b]) vote+=weights[b];
                if (vote>best) { region=keys[a]; best=vote; }
            }
            return region;
        }
        var result = new int[Cells * Cells];
        var submerged = new bool[result.Length];
        var sea = new Queue<int>();
        for (int z = 0; z < Cells; z++)
        for (int x = 0; x < Cells; x++)
        {
            int group = RegionAt(x,z);
            float worldX = ((x + .5f) / Cells * 2 - 1) * extent;
            float worldZ = ((z + .5f) / Cells * 2 - 1) * extent;
            int i = z * Cells + x;
            submerged[i] = terrain.HeightAt(worldX,worldZ) < SeaLevel;
            if (x==0 || z==0 || x==Cells-1 || z==Cells-1) Visit(i);
            result[i] = group >= 0 && group < map.Groups.Count && map.IsPainted(worldX, worldZ) ? group : -1;
        }
        // Only trim water connected to the ocean, not inland depressions.
        void Visit(int i)
        {
            if (!submerged[i]) return;
            submerged[i]=false;
            sea.Enqueue(i);
        }
        while (sea.TryDequeue(out int water))
        {
            result[water]=-1;
            if (water%Cells>0) Visit(water-1);
            if (water%Cells<Cells-1) Visit(water+1);
            if (water>=Cells) Visit(water-Cells);
            if (water<result.Length-Cells) Visit(water+Cells);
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
