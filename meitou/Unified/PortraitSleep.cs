using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;

namespace Nue.Unified;

internal static class PortraitSleep
{
    private static readonly Stopwatch SleepClock = Stopwatch.StartNew();
    private static readonly Vector3 SleepBrown = new(.35f, .24f, .16f);
    private static readonly Vector2[] OutlineOffsets =
    [
        new(-1, 0), new(1, 0), new(0, -1), new(0, 1),
        new(-.707f, -.707f), new(.707f, -.707f), new(-.707f, .707f), new(.707f, .707f)
    ];

    internal static void AddLetters(List<UiControl> controls, int index, string name, UiRect area, UiRect clip)
    {
        if (clip.Width <= 0 || clip.Height <= 0) return;
        const float lifetime = 1.65f, spacing = .34f, cycle = 2.65f;
        float phase = (float)(SleepClock.Elapsed.TotalSeconds % cycle);
        for (int letter = 0; letter < 3; letter++)
        {
            float t = (phase - letter * spacing) / lifetime;
            if (t < 0 || t >= 1) continue;
            float fade = Math.Min(SleepEase(t / .20f), SleepEase((1 - t) / .23f));
            float size = area.Width * (.072f + .112f * MathF.Sin(MathF.PI * t));
            float u = 1 - t;
            // Cubic Bézier, from the sleeping pose toward the upper-right of the preview.
            float x = u*u*u*.37f + 3*u*u*t*.24f + 3*u*t*t*.72f + t*t*t*.84f;
            float y = u*u*u*.65f + 3*u*u*t*.50f + 3*u*t*t*.29f + t*t*t*.12f;
            var bounds = new UiRect(area.X + x * area.Width - size, area.Y + y * area.Height - size,
                2 * size, 2 * size);
            var style = new Dictionary<string, string>
            {
                ["FontName"] = "Kenshi_BannerTextFont",
                ["FontPixels"] = Math.Max(1, (int)MathF.Round(size)).ToString(CultureInfo.InvariantCulture),
                ["TextAlign"] = "Center VCenter"
            };
            var glyph = new UiControl($"{name}-nue-sleep-{letter}", "TextBox", bounds, "Z", "", "", true,
                style, default, TextColour: new(SleepBrown, fade), Pickable: false, Clip: clip);
            float weight = Math.Clamp(size * .10f, .8f, 2.5f);
            for (int i = 0; i < OutlineOffsets.Length; i++)
            {
                var offset = OutlineOffsets[i] * weight;
                controls.Insert(index++, glyph with
                {
                    Name = $"{glyph.Name}-outline-{i}",
                    Bounds = bounds with { X = bounds.X + offset.X, Y = bounds.Y + offset.Y },
                    TextColour = new(SleepBrown, fade * .65f)
                });
            }
            controls.Insert(index++, glyph);
        }
    }

    private static float SleepEase(float value)
    {
        float t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
