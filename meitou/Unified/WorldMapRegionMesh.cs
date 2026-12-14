using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal sealed class WorldMapRegionMesh
{
    private const string ControlPrefix = "nue:map-region-mesh:";
    private static FieldInfo overlayField = null!;
    private static MethodInfo flush = null!;
    private static int nextMeshId;
    private readonly int meshId = System.Threading.Interlocked.Increment(ref nextMeshId);
    private readonly Dictionary<(int Hovered, bool Fill), DrawState> states = [];
    private readonly List<Face> faces = [];
    private readonly List<Edge> edges = [];
    private readonly int[] cells;
    private readonly int side;

    private readonly record struct Face(Vector2 A, Vector2 B, Vector2 C, int Region);
    private readonly record struct Edge(Vector2 A, Vector2 B, int First, int Second);
    private sealed class DrawState(WorldMapRegionMesh mesh, IReadOnlyDictionary<int, Vector3> colours, int hovered, bool fill)
        : Dictionary<string, string>
    {
        public readonly WorldMapRegionMesh Mesh = mesh;
        public readonly IReadOnlyDictionary<int, Vector3> Colours = colours;
        public readonly int Hovered = hovered;
        public readonly bool Fill = fill;
    }

    internal static void Install(ModContext context)
    {
        overlayField = AccessTools.Field(typeof(UiPainter), "_overlay");
        var paint = AccessTools.Method(typeof(UiPainter), "PaintControl");
        var pass = paint.GetParameters()[6].ParameterType;
        flush = AccessTools.Method(typeof(DebugOverlay), "Flush", [typeof(int), typeof(int), typeof(UiRect?), pass]);
        context.Harmony.Patch(paint, prefix: new HarmonyMethod(typeof(WorldMapRegionMesh), nameof(Paint)));
        context.Harmony.Patch(AccessTools.Method(typeof(UiPainter), "PaintCached"),
            prefix: new HarmonyMethod(typeof(WorldMapRegionMesh), nameof(SelectPaintState)));
    }

    internal WorldMapRegionMesh(int[] cells, int side)
    {
        this.cells = cells;
        this.side = side;
        for (int y = 0; y <= side; y++)
        {
            int x = 0;
            while (x <= side)
            {
                var a = Point(x, y);
                var b = Point(x + 1, y);
                var c = Point(x + 1, y + 1);
                var d = Point(x, y + 1);
                int ka = Cell(x, y), kb = Cell(x + 1, y), kc = Cell(x + 1, y + 1), kd = Cell(x, y + 1);
                if (ka == kb && ka == kc && ka == kd)
                {
                    // Coalesce uninterrupted fill into a strip.
                    int end = x + 1;
                    while (end <= side && Cell(end + 1, y) == ka && Cell(end + 1, y + 1) == ka) end++;
                    b = Point(end, y);
                    c = Point(end, y + 1);
                    Add(a, b, c, ka);
                    Add(a, c, d, ka);
                    x = end;
                    continue;
                }

                Split(a, b, c, ka, kb, kc);
                Split(a, c, d, ka, kc, kd);
                x++;
            }
        }
    }

    internal int RegionAt(float u, float v)
    {
        int x = Math.Clamp((int)(u * side + .5f), 0, side);
        int y = Math.Clamp((int)(v * side + .5f), 0, side);
        var a = Point(x, y);
        var c = Point(x + 1, y + 1);
        float fx = (u - a.X) / (c.X - a.X), fy = (v - a.Y) / (c.Y - a.Y);
        float middle = Math.Abs(fx - fy);
        float diagonal = Math.Min(fx, fy);
        float first = 1 - Math.Max(fx, fy);
        int ka = Cell(x, y), kb = fx >= fy ? Cell(x + 1, y) : Cell(x, y + 1), kc = Cell(x + 1, y + 1);
        if (ka == kb) return diagonal >= .5f ? kc : ka;
        if (ka == kc) return middle >= .5f ? kb : ka;
        if (kb == kc) return first >= .5f ? ka : kb;
        return first >= middle && first >= diagonal ? ka : middle >= diagonal ? kb : kc;
    }

    internal UiControl Control(UiRect bounds, UiRect clip, IReadOnlyDictionary<int, Vector3> colours, int hovered, bool fill)
    {
        var key = (hovered, fill);
        if (!states.TryGetValue(key, out var state))
        {
            // Stable properties let UiPainter replay the same geometry while the view is unchanged.
            state = new(this, colours, hovered, fill);
            states.Add(key, state);
        }
        return new(ControlPrefix + meshId + ":" + hovered + ":" + fill, "Widget", bounds,
            "", "", "", true, state, default, Pickable: false, Clip: clip);
    }

    internal int HoveredRegion(UiRect bounds, UiRect clip, Vector2 pointer)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 ||
            !(pointer.X >= clip.X && pointer.X < clip.X + clip.Width &&
              pointer.Y >= clip.Y && pointer.Y < clip.Y + clip.Height))
            return -1;
        return RegionAt((pointer.X - bounds.X) / bounds.Width, (pointer.Y - bounds.Y) / bounds.Height);
    }

    private static void SelectPaintState(ref UiControl __0, Vector2 __3)
    {
        if (__0.Properties is not DrawState state) return;
        var bounds = __0.Bounds;
        var clip = __0.Clip ?? bounds;
        int hovered = state.Mesh.HoveredRegion(bounds, clip, __3);
        if (hovered != state.Hovered)
            __0 = state.Mesh.Control(bounds, clip, state.Colours, hovered, state.Fill);
    }

    private Vector2 Point(int x, int y) =>
        new(Math.Clamp((x - .5f) / side, 0, 1), Math.Clamp((y - .5f) / side, 0, 1));

    private int Cell(int x, int y) =>
        cells[Math.Clamp(y - 1, 0, side - 1) * side + Math.Clamp(x - 1, 0, side - 1)];

    private void Add(Vector2 a, Vector2 b, Vector2 c, int region)
    {
        if (region >= 0) faces.Add(new(a, b, c, region));
    }

    private void Split(Vector2 a, Vector2 b, Vector2 c, int ka, int kb, int kc)
    {
        if (ka == kb && kb == kc)
        {
            Add(a, b, c, ka);
            return;
        }
        if (ka == kb || kb == kc || kc == ka)
        {
            if (ka == kb) (a, b, c, ka, kb, kc) = (c, a, b, kc, ka, kb);
            else if (ka == kc) (a, b, c, ka, kb, kc) = (b, c, a, kb, kc, ka);
            var ab = (a + b) / 2;
            var ca = (c + a) / 2;
            Add(a, ab, ca, ka);
            Add(ab, b, c, kb);
            Add(ab, c, ca, kb);
            edges.Add(new(ab, ca, ka, kb));
            return;
        }
        var m = (a + b + c) / 3;
        var p = (a + b) / 2;
        var q = (b + c) / 2;
        var r = (c + a) / 2;
        Add(a, p, m, ka);
        Add(a, m, r, ka);
        Add(b, q, m, kb);
        Add(b, m, p, kb);
        Add(c, r, m, kc);
        Add(c, m, q, kc);
        edges.Add(new(p, m, ka, kb));
        edges.Add(new(q, m, kb, kc));
        edges.Add(new(r, m, kc, ka));
    }

    internal void DrawNative(object renderer, UiRect bounds, UiRect clip,
        IReadOnlyDictionary<int, Vector3> colours, bool fill, float thickness = 1.15f)
    {
        var triangle = AccessTools.Method(renderer.GetType(), "Triangle")
            .CreateDelegate<Action<Vector2, Vector2, Vector2, Vector4>>(renderer);
        var line = AccessTools.Method(renderer.GetType(), "Line")
            .CreateDelegate<Action<Vector2, Vector2, float, Vector4>>(renderer);
        var origin = new Vector2(bounds.X, bounds.Y);
        var scale = new Vector2(bounds.Width, bounds.Height);
        bool Visible(Vector2 lo, Vector2 hi) => lo.X <= clip.X + clip.Width && lo.Y <= clip.Y + clip.Height &&
            hi.X >= clip.X && hi.Y >= clip.Y;
        if (fill)
        {
            foreach (var face in faces)
            {
                var a = origin + face.A * scale;
                var b = origin + face.B * scale;
                var c = origin + face.C * scale;
                if (Visible(Vector2.Min(a, Vector2.Min(b,c)), Vector2.Max(a, Vector2.Max(b,c))) &&
                    colours.TryGetValue(face.Region, out var rgb))
                    triangle(a, b, c, new(rgb, .31f));
            }
        }
        foreach (var edge in edges)
        {
            var a = origin + edge.A * scale;
            var b = origin + edge.B * scale;
            if (!Visible(Vector2.Min(a,b), Vector2.Max(a,b))) continue;
            if (!colours.TryGetValue(edge.First, out var rgb) && !colours.TryGetValue(edge.Second, out rgb)) continue;
            line(a, b, thickness, new(rgb, thickness > 2 ? .95f : .65f));
        }
    }

    private static bool Paint(UiPainter __instance, UiControl c, int width, int height, object? pass)
    {
        if (c.Properties is not DrawState state) return true;
        var bounds = c.Bounds;
        var clip = (c.Clip ?? bounds).Intersect(new(0, 0, width, height));
        if (clip.Width <= 0 || clip.Height <= 0 || overlayField.GetValue(__instance) is not DebugOverlay overlay)
            return false;

        var origin = new Vector2(bounds.X, bounds.Y);
        var scale = new Vector2(bounds.Width, bounds.Height);
        var min = new Vector2(clip.X, clip.Y);
        var max = min + new Vector2(clip.Width, clip.Height);
        if (state.Fill)
        {
            foreach (var face in state.Mesh.faces)
            {
                var a = Project(face.A);
                var b = Project(face.B);
                var d = Project(face.C);
                if (!Visible(Vector2.Min(a, Vector2.Min(b, d)), Vector2.Max(a, Vector2.Max(b, d))) ||
                    !state.Colours.TryGetValue(face.Region, out var rgb)) continue;
                bool highlighted = face.Region == state.Hovered;
                if (highlighted) rgb = Vector3.Lerp(rgb, Vector3.One, .3f);
                overlay.Triangle(a, b, d, new(rgb, highlighted ? .53f : .31f));
            }
        }

        foreach (var edge in state.Mesh.edges)
        {
            var a = Project(edge.A);
            var b = Project(edge.B);
            if (!Visible(Vector2.Min(a, b) - Vector2.One, Vector2.Max(a, b) + Vector2.One)) continue;
            bool first = state.Colours.TryGetValue(edge.First, out var rgb);
            if (state.Colours.TryGetValue(edge.Second, out var second))
                rgb = first ? (rgb + second) / 2 : second;
            else if (!first) continue;
            bool highlighted = state.Hovered >= 0 && (edge.First == state.Hovered || edge.Second == state.Hovered);
            if (highlighted) rgb = Vector3.Lerp(rgb, Vector3.One, .3f);
            overlay.Line(a.X, a.Y, b.X, b.Y, 2.5f, new(rgb, highlighted ? .45f : .27f));
            overlay.Line(a.X, a.Y, b.X, b.Y, 1.25f, new(rgb, highlighted ? .85f : .65f));
        }

        // Use the current UI pass so clipping, ordering and paint replay match native controls.
        flush.Invoke(overlay, [width, height, clip, pass]);
        return false;

        Vector2 Project(Vector2 p) => origin + p * scale;
        bool Visible(Vector2 a, Vector2 b) => a.X <= max.X && a.Y <= max.Y && b.X >= min.X && b.Y >= min.Y;
    }
}