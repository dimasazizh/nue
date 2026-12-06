using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class FloorControl
{
    private const float Duration = .25f;
    private static readonly ConditionalWeakTable<object, Pulse> Pulses = new();
    private static MethodInfo getFloor = null!, flush = null!;
    private static FieldInfo overlayField = null!;

    private sealed class Pulse
    {
        public int Direction;
        public long Started;
    }

    private sealed class Icon(int direction, int frame) : Dictionary<string, string>
    {
        public readonly int Direction = direction;
        public readonly int Frame = frame;
    }

    private static readonly Icon Rest = new(0, 0);
    private static readonly Icon[] Up = Enumerable.Range(0, 25).Select(frame => new Icon(1, frame)).ToArray();
    private static readonly Icon[] Down = Enumerable.Range(0, 25).Select(frame => new Icon(-1, frame)).ToArray();

    internal static void Install(ModContext context)
    {
        var player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        getFloor = AccessTools.PropertyGetter(player, "Floor");
        overlayField = AccessTools.Field(typeof(UiPainter), "_overlay");
        var paint = AccessTools.Method(typeof(UiPainter), "PaintControl");
        var pass = paint.GetParameters()[6].ParameterType;
        flush = AccessTools.Method(typeof(DebugOverlay), "Flush", [typeof(int), typeof(int), typeof(UiRect?), pass]);
        context.Harmony.Patch(AccessTools.Method(player, "ExecuteUiAction"),
            postfix: new HarmonyMethod(typeof(FloorControl), nameof(AnimateStep)));
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(FloorControl), nameof(DrawButton)) { priority = Priority.Last });
        context.Harmony.Patch(paint, prefix: new HarmonyMethod(typeof(FloorControl), nameof(PaintIcon)));
    }

    private static void AnimateStep(object __instance, string action)
    {
        int direction = action switch { "floor-up" => 1, "floor-down" => -1, _ => 0 };
        if (direction == 0) return;
        var pulse = Pulses.GetValue(__instance, static _ => new Pulse());
        pulse.Direction = direction;
        pulse.Started = Stopwatch.GetTimestamp();
    }

    private static void DrawButton(object __instance, List<UiControl> controls)
    {
        if (getFloor.Invoke(__instance, null) is not ITuple { Length: 2 } floor ||
            floor[0] is not Func<int> number) return;
        var button = controls.FindLast(c => c.Name == "FloorArrowUp" && c.Pickable != false);
        if (button is null || button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return;
        var bounds = button.Bounds;
        float compactHeight = Math.Min(bounds.Height, bounds.Width * .60f);
        bounds = bounds with { Y = bounds.Y + (bounds.Height - compactHeight) / 2, Height = compactHeight };
        var clip = bounds.Intersect(button.Clip ?? bounds);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        controls.RemoveAll(c => c.Name is "FloorText" or "FloorArrowDown" or "nue-build:FloorArrowUp" or "nue-build:FloorArrowDown");
        int index = controls.IndexOf(button);
        var style = new Dictionary<string, string>(button.Properties)
        {
            ["tooltip_type"] = "0",
            ["tooltip_text"] = NueText.Get("Left-click to go up a floor. Right-click to go down.")
        };
        controls[index] = button with { Bounds = bounds, Clip = clip, Caption = "", Action = "meitou:floor-up",
            Skin = "NUE_FloorReadoutButton", Properties = style };
        float iconSize = Math.Min(bounds.Width * .37f, bounds.Height * .67f);
        float iconX = bounds.X + bounds.Width * .12f;
        var iconBounds = new UiRect(iconX, bounds.Y + (bounds.Height - iconSize) / 2, iconSize, iconSize);
        Icon icon = Rest;
        if (Pulses.TryGetValue(__instance, out var pulse))
        {
            double elapsed = Stopwatch.GetElapsedTime(pulse.Started).TotalSeconds;
            if (elapsed < Duration) icon = (pulse.Direction > 0 ? Up : Down)[Math.Min(24, (int)(elapsed * 100))];
        }
        controls.Insert(index + 1, new($"NueFloorIcon-{icon.Direction}-{icon.Frame}", "Widget", iconBounds,
            "", "", "", true, icon, default, Pickable: false, Clip: iconBounds.Intersect(clip)));
        float numberX = bounds.X + bounds.Width * .52f;
        var numberBounds = new UiRect(numberX, bounds.Y, bounds.Width * .40f, bounds.Height);
        var numberStyle = new Dictionary<string, string>
        {
            ["TextAlign"] = "Center VCenter",
            ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["FontPixels"] = Math.Max(1, (int)(bounds.Height * .68f)).ToString(CultureInfo.InvariantCulture)
        };
        controls.Insert(index + 2, new("FloorText", "TextBox", numberBounds, number().ToString(CultureInfo.CurrentCulture),
            "", "", true, numberStyle, default, TextColour: new(.94f, .88f, .73f, 1),
            Pickable: false, Clip: numberBounds.Intersect(clip)));
    }

    private static bool PaintIcon(UiPainter __instance, UiControl c, int width, int height, object? pass)
    {
        if (c.Properties is not Icon icon) return true;
        if (overlayField.GetValue(__instance) is not DebugOverlay overlay || c.Clip is not {} clip ||
            clip.Width <= 0 || clip.Height <= 0) return false;
        var bounds = c.Bounds;
        var cream = new Vector3(.94f, .88f, .73f);
        float elapsed = icon.Frame * .01f;
        float stackAlpha = icon.Direction == 0 ? 1 : Math.Clamp((elapsed - .19f) / .06f, 0, 1);
        if (stackAlpha > 0)
        {
            var ink = new Vector4(cream, stackAlpha);
            for (int layer = 1; layer <= 2; layer++)
            {
                float y = .30f + layer * .20f;
                var left = Point(.08f, y);
                var right = Point(.92f, y);
                var bottom = Point(.5f, y + .22f);
                float thickness = Math.Max(1, bounds.Width * .095f);
                overlay.Line(left.X, left.Y, bottom.X, bottom.Y, thickness, ink);
                overlay.Line(bottom.X, bottom.Y, right.X, right.Y, thickness, ink);
            }
            var topLeft = Point(.04f, .30f);
            var topRight = Point(.96f, .30f);
            overlay.Triangle(topLeft, Point(.5f, .06f), topRight, ink);
            overlay.Triangle(topLeft, topRight, Point(.5f, .54f), ink);
        }
        if (icon.Direction != 0)
        {
            float thickness = Math.Max(1.2f, bounds.Width * .095f);
            for (int step = 0; step < 3; step++)
            {
                float age = elapsed - step * .055f;
                if (age < 0 || age >= .135f) continue;
                float alpha = Math.Min(1, age / .017f + .28f) * (1 - Math.Clamp((age - .035f) / .10f, 0, 1));
                float y = .24f + (icon.Direction > 0 ? 2 - step : step) * .24f;
                var left = Point(.19f, y + icon.Direction * .085f);
                var peak = Point(.5f, y - icon.Direction * .085f);
                var right = Point(.81f, y + icon.Direction * .085f);
                var ink = new Vector4(Vector3.Lerp(cream, Vector3.One, .50f), alpha * (1 - stackAlpha));
                overlay.Line(left.X, left.Y, peak.X, peak.Y, thickness, ink);
                overlay.Line(peak.X, peak.Y, right.X, right.Y, thickness, ink);
            }
        }
        flush.Invoke(overlay, [width, height, clip, pass]);
        return false;

        Vector2 Point(float x, float y) => new(bounds.X + x * bounds.Width, bounds.Y + y * bounds.Height);
    }
}
