using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private static readonly Stopwatch SleepClock = Stopwatch.StartNew();
    private static readonly Vector3 SleepBrown = new(.35f, .24f, .16f);

    private static void DrawAvatarSleep(List<UiControl> controls)
    {
        const float lifetime = 1.65f, spacing = .34f, cycle = 2.65f;
        float phase = (float)(SleepClock.Elapsed.TotalSeconds % cycle);
        for (int index = controls.Count - 1; index >= 0; index--)
        {
            var avatar = controls[index];
            if (avatar.Name != "NueAvatar" || !avatar.Properties.ContainsKey("NueAvatarSleeping")) continue;
            var area = avatar.Bounds;
            var clip = area.Intersect(avatar.Clip ?? area);
            for (int letter = 0; letter < 3; letter++)
            {
                float t = (phase - letter * spacing) / lifetime;
                if (t < 0 || t >= 1) continue;
                float fade = Math.Min(SleepEase(t / .20f), SleepEase((1 - t) / .23f));
                float size = area.Width * (.046f + .064f * MathF.Sin(MathF.PI * t));
                float u = 1 - t;
                // Cubic Bézier, from the sleeping pose toward the upper-right of the preview.
                float x = u*u*u*.43f + 3*u*u*t*.37f + 3*u*t*t*.72f + t*t*t*.74f;
                float y = u*u*u*.53f + 3*u*u*t*.43f + 3*u*t*t*.35f + t*t*t*.19f;
                var bounds = new UiRect(area.X + x * area.Width - size, area.Y + y * area.Height - size,
                    2 * size, 2 * size);
                var style = new Dictionary<string, string>
                {
                    ["FontName"] = "Kenshi_PaintedTextFont_Medium",
                    ["FontPixels"] = Math.Max(1, (int)MathF.Round(size)).ToString(CultureInfo.InvariantCulture),
                    ["TextAlign"] = "Center VCenter",
                    ["Alpha"] = fade.ToString(CultureInfo.InvariantCulture)
                };
                controls.Insert(index + 1, new("NueAvatarSleep-" + letter, "TextBox", bounds, "Z", "", "", true,
                    style, default, TextColour: new(SleepBrown, 1), Pickable: false, Clip: clip));
            }
        }
    }

    private static float SleepEase(float value)
    {
        float t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
