using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class ArmourBodyFigure
{
    internal const int Width = 96, Height = 146;

    internal enum Tone { Neutral, Highlight, High, Medium, Low }

    private sealed class PaintStyle(Vector4 fill) : Dictionary<string, string>
    {
        public readonly Vector4 Fill = fill;
        public readonly Vector4 Stroke = new(fill.X * .65f, fill.Y * .68f, fill.Z * .70f, 1);
    }

    private static readonly PaintStyle[] Styles =
    [
        new(new(.84f, .87f, .90f, 1)),
        new(new(.84f, .72f, .41f, 1)),
        new(new(.47f, .78f, .44f, 1)),
        new(new(.76f, .65f, .40f, 1)),
        new(new(.79f, .46f, .36f, 1))
    ];

    // Traced from the alpha contour of nue_body.png in the original skin's coordinates.
    private static readonly Vector2[] Outline = Smooth(
    [
        new(0, 101.5f), new(1, 101.5f), new(6.5f, 95), new(10, 94), new(10.5f, 93),
        new(13, 78), new(15.5f, 70.5f), new(17.5f, 67.5f), new(18, 57.5f), new(19.5f, 53.5f),
        new(19.5f, 43.5f), new(22.5f, 37), new(27, 34), new(35.5f, 33.5f), new(39, 30.5f),
        new(41, 30), new(41.5f, 24.5f), new(39.5f, 22.5f), new(37.5f, 15), new(37.5f, 8.5f),
        new(39.5f, 3), new(44.5f, 0), new(51.5f, 0), new(54, 1), new(57, 4),
        new(58.5f, 10), new(57.5f, 18.5f), new(55.5f, 24), new(54.5f, 24), new(55, 30),
        new(60.5f, 33.5f), new(68.5f, 34), new(71.5f, 35.5f), new(75, 40), new(76.5f, 44),
        new(76.5f, 54.5f), new(78, 60), new(78, 67), new(82, 75), new(82, 77.5f),
        new(83.5f, 81), new(83.5f, 86.5f), new(85.5f, 93.5f), new(89.5f, 95), new(92.5f, 99.5f),
        new(96, 102), new(95.5f, 104), new(91, 103), new(94, 108), new(94, 110),
        new(91.5f, 110), new(89.5f, 107.5f), new(90.5f, 110.5f), new(90, 113), new(88.5f, 113),
        new(87.5f, 111), new(86.5f, 111), new(85, 113), new(83.5f, 111), new(81, 111),
        new(79, 96), new(70.5f, 79.5f), new(68.5f, 69.5f), new(66.5f, 64.5f), new(64.5f, 68.5f),
        new(64.5f, 84.5f), new(66.5f, 94), new(66.5f, 106), new(64.5f, 125), new(61, 136.5f),
        new(61, 144), new(62, 146), new(48.5f, 146), new(48, 142), new(47, 143.5f),
        new(47, 146), new(34, 146), new(35, 138.5f), new(32.5f, 127), new(31.5f, 126),
        new(29.5f, 110), new(29, 99), new(29.5f, 91), new(31, 85), new(31, 70),
        new(29.5f, 65), new(27.5f, 69), new(26.5f, 76), new(23.5f, 84), new(22, 85.5f),
        new(16.5f, 97), new(17, 99.5f), new(15.5f, 103), new(14.5f, 111.5f), new(12, 111),
        new(12, 112.5f), new(10.5f, 113), new(9.5f, 112.5f), new(9, 109), new(8, 112.5f),
        new(6, 113), new(5.5f, 109.5f), new(6.5f, 107), new(4, 110), new(2, 110),
        new(2, 107.5f), new(5.5f, 102), new(4, 103.5f), new(0.5f, 104),
    ], closed: true);

    private static readonly Vector2[][] Details = SmoothDetails(
    [
        [new(41, 24), new(44, 26), new(48, 26.5f), new(52, 26), new(55, 24)],
        [new(28, 49), new(27.5f, 56), new(29, 61), new(33, 62), new(40, 62.5f), new(45, 59)],
        [new(68, 49), new(68.5f, 56), new(67, 61), new(63, 62), new(56, 62.5f), new(51, 59)],
        [new(47.5f, 81), new(47.5f, 82)],
        [new(44.5f, 103), new(46, 105), new(50, 105), new(51.5f, 103)],
        [new(48, 105), new(48, 122), new(47.5f, 133), new(48, 142)],
        [new(37, 141), new(39, 143), new(43, 143.5f), new(45, 142)],
        [new(51, 142), new(53, 143.5f), new(57, 143), new(59, 141)]
    ]);

    private readonly record struct Triangle(Vector2 A, Vector2 B, Vector2 C);
    private static readonly Vector2[][] HandDetails = SmoothDetails(
    [
        // Thumb web, palm crease and knuckle marks in the figure's left hand on screen.
        [new(9.5f, 95), new(12, 95), new(14.5f, 96.5f)],
        [new(7.5f, 100.5f), new(9, 100), new(11, 98.5f), new(12, 97)],
        [new(5.5f, 102), new(7, 101.5f), new(7, 103), new(6.5f, 104.5f)],
        [new(7.5f, 107), new(8.1f, 107.4f)],
        [new(10.3f, 108), new(11, 108.3f)],
        [new(13.1f, 107.5f), new(13.7f, 107.7f)],
        // The other hand follows its own contour from the trace.
        [new(81.5f, 96.5f), new(84, 95), new(86.5f, 95)],
        [new(84, 97), new(85, 98.5f), new(87, 100), new(88.5f, 100.5f)],
        [new(90.5f, 102), new(89, 101.5f), new(89, 103), new(89.5f, 104.5f)],
        [new(88, 107.4f), new(88.6f, 107)],
        [new(85.2f, 108.3f), new(85.9f, 108)],
        [new(82.4f, 107.7f), new(83, 107.5f)]
    ]);

    private static readonly Triangle[] Fill = Tessellate();
    private static FieldInfo overlayField = null!;
    private static MethodInfo flush = null!;

    internal static void Install(ModContext context)
    {
        overlayField = AccessTools.Field(typeof(UiPainter), "_overlay");
        var paint = AccessTools.Method(typeof(UiPainter), "PaintControl");
        var pass = paint.GetParameters()[6].ParameterType;
        flush = AccessTools.Method(typeof(DebugOverlay), "Flush", [typeof(int), typeof(int), typeof(UiRect?), pass]);
        context.Harmony.Patch(paint, prefix: new HarmonyMethod(typeof(ArmourBodyFigure), nameof(Paint)));
    }

    internal static UiControl Control(string name, UiRect bounds, UiRect clip, Tone tone) =>
        new(name + "-" + (int)tone, "Widget", bounds, "", "", "", true, Styles[(int)tone], default,
            Pickable: false, Clip: clip);

    private static bool Paint(UiPainter __instance, UiControl c, int width, int height, object? pass)
    {
        if (c.Properties is not PaintStyle style) return true;
        var bounds = c.Bounds;
        var clip = (c.Clip ?? bounds).Intersect(new(0, 0, width, height));
        if (clip.Width <= 0 || clip.Height <= 0 || overlayField.GetValue(__instance) is not DebugOverlay overlay)
            return false;

        var origin = new Vector2(bounds.X, bounds.Y);
        var scale = new Vector2(bounds.Width / Width, bounds.Height / Height);
        var clipMin = new Vector2(clip.X, clip.Y);
        var clipMax = clipMin + new Vector2(clip.Width, clip.Height);
        foreach (var face in Fill)
        {
            var a = Project(face.A);
            var b = Project(face.B);
            var d = Project(face.C);
            if (Visible(Vector2.Min(a, Vector2.Min(b, d)), Vector2.Max(a, Vector2.Max(b, d))))
                overlay.Triangle(a, b, d, style.Fill);
        }

        float thickness = Math.Clamp(scale.X * .75f, .65f, 2);
        Stroke(Outline, thickness, closed: true);
        foreach (var detail in Details) Stroke(detail, thickness, closed: false);
        float handThickness = Math.Clamp(scale.X * .48f, .4f, 1.3f);
        foreach (var detail in HandDetails) Stroke(detail, handThickness, closed: false);
        flush.Invoke(overlay, [width, height, clip, pass]);
        return false;

        Vector2 Project(Vector2 point) => origin + point * scale;
        bool Visible(Vector2 min, Vector2 max) =>
            min.X <= clipMax.X && min.Y <= clipMax.Y && max.X >= clipMin.X && max.Y >= clipMin.Y;

        void Stroke(Vector2[] points, float lineWidth, bool closed)
        {
            for (int i = 0; i < (closed ? points.Length : points.Length - 1); i++)
            {
                var a = Project(points[i]);
                var b = Project(points[(i + 1) % points.Length]);
                var padding = new Vector2(lineWidth);
                if (Visible(Vector2.Min(a, b) - padding, Vector2.Max(a, b) + padding))
                    overlay.Line(a.X, a.Y, b.X, b.Y, lineWidth, style.Stroke);
            }
        }
    }

    private static Vector2[][] SmoothDetails(Vector2[][] paths) =>
        paths.Select(path => Smooth(path, closed: false)).ToArray();

    private static Vector2[] Smooth(Vector2[] points, bool closed)
    {
        var path = new List<Vector2>();
        for (int i = 0; i < points.Length; i++)
        {
            var corner = points[i];
            if (!closed && (i == 0 || i == points.Length - 1))
            {
                path.Add(corner);
                continue;
            }

            var incoming = points[(i + points.Length - 1) % points.Length] - corner;
            var outgoing = points[(i + 1) % points.Length] - corner;
            float before = incoming.Length(), after = outgoing.Length();
            // Scale the rounding to the neighbouring edges so fingers keep their smaller contours.
            float radius = Math.Min(3, .4f * Math.Min(before, after));
            if (radius == 0 || (corner.Y == Height && (incoming.Y == 0 || outgoing.Y == 0)))
            {
                path.Add(corner);
                continue;
            }

            var start = corner + incoming * (radius / before);
            var end = corner + outgoing * (radius / after);
            int segments = radius > 1 ? 4 : 2;
            for (int step = 0; step <= segments; step++)
            {
                float t = (float)step / segments;
                path.Add(Vector2.Lerp(Vector2.Lerp(start, corner, t), Vector2.Lerp(corner, end, t), t));
            }
        }
        return path.ToArray();
    }

    private static Triangle[] Tessellate()
    {
        // Between consecutive vertex heights, paired edges bound trapezoids entirely inside the silhouette.
        var heights = Outline.Select(p => p.Y).Distinct().Order().ToArray();
        var edges = Outline.Select((a, i) => (A: a, B: Outline[(i + 1) % Outline.Length])).ToArray();
        var triangles = new List<Triangle>();
        for (int i = 1; i < heights.Length; i++)
        {
            float top = heights[i - 1], bottom = heights[i], mid = (top + bottom) / 2;
            var crossings = edges.Where(e => Math.Min(e.A.Y, e.B.Y) < mid && mid < Math.Max(e.A.Y, e.B.Y))
                .OrderBy(e => XAt(e, mid)).ToArray();
            for (int j = 1; j < crossings.Length; j += 2)
            {
                var left = crossings[j - 1];
                var right = crossings[j];
                Vector2 a = new(XAt(left, top), top), b = new(XAt(right, top), top);
                Vector2 c = new(XAt(right, bottom), bottom), d = new(XAt(left, bottom), bottom);
                if (a != b) triangles.Add(new(a, b, c));
                if (c != d) triangles.Add(new(a, c, d));
            }
        }
        return triangles.ToArray();

        static float XAt((Vector2 A, Vector2 B) edge, float y) =>
            edge.A.X + (edge.B.X - edge.A.X) * (y - edge.A.Y) / (edge.B.Y - edge.A.Y);
    }
}
