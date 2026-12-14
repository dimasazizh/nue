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
    private readonly List<Face> faces = [];
    private readonly List<Edge> edges = [];
    private readonly int[] cells;
    private readonly int side;

    private readonly record struct Face(Vector2 A, Vector2 B, Vector2 C, int Region);
    private readonly record struct Edge(Vector2 A, Vector2 B, int First, int Second);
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

}
