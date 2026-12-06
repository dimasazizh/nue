using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class FloorControl
{
    private const float IconDuration = .32f;
    private const float NumberDuration = .18f;
    private static readonly ConditionalWeakTable<object, Pulse> Pulses = new();
    private static MethodInfo getFloor = null!;
    private static string iconTexture = "";

    private sealed class Pulse
    {
        public int Direction;
        public int PreviousFloor;
        public int TargetFloor;
        public long Started;
    }

    internal static void Install(ModContext context)
    {
        const string atlas = "nue_floor_icons.png";
        iconTexture = UiPainter.IconTexture(UiThemes.Asset(atlas, Path.Combine(context.Folder, "gui", "gfx", "Skimsands", atlas)));
        var player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        getFloor = AccessTools.PropertyGetter(player, "Floor");
        context.Harmony.Patch(AccessTools.Method(player, "ExecuteUiAction"),
            prefix: new HarmonyMethod(typeof(FloorControl), nameof(CaptureFloor)),
            postfix: new HarmonyMethod(typeof(FloorControl), nameof(AnimateStep)));
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(FloorControl), nameof(DrawButton)) { priority = Priority.Last });
    }

    private static Func<int>? FloorNumber(object player) =>
        getFloor.Invoke(player, null) is ITuple { Length: 2 } floor ? floor[0] as Func<int> : null;

    private static void CaptureFloor(object __instance, string action, out int? __state)
    {
        __state = Direction(action) != 0 ? ReadFloor(__instance) : null;
    }

    private static int Direction(string action) => action switch
    {
        "floor-up" or "meitou:floor-up" => 1,
        "floor-down" or "meitou:floor-down" => -1,
        _ => 0
    };

    private static void AnimateStep(object __instance, string action, int? __state) =>
        Animate(__instance, Direction(action), __state);

    internal static int? ReadFloor(object player) => FloorNumber(player)?.Invoke();

    internal static void Animate(object player, int direction, int? previous)
    {
        if (direction == 0 || ReadFloor(player) is not int target) return;
        var pulse = Pulses.GetValue(player, static _ => new Pulse());
        pulse.Direction = direction;
        pulse.PreviousFloor = previous ?? target;
        pulse.TargetFloor = target;
        pulse.Started = Stopwatch.GetTimestamp();
    }

    private static void DrawButton(object __instance, List<UiControl> controls)
    {
        if (FloorNumber(__instance) is not { } number) return;
        var button = controls.FindLast(c => c.Name == "FloorArrowUp" && c.Pickable != false);
        if (button is null || button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return;
        var bounds = button.Bounds;
        bool vertical = button.Action == "FloorArrowUp";
        if (!vertical)
        {
            float compactHeight = Math.Min(bounds.Height, bounds.Width * .60f);
            bounds = bounds with { Y = bounds.Y + (bounds.Height - compactHeight) / 2, Height = compactHeight };
        }
        var clip = bounds.Intersect(button.Clip ?? bounds);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        controls.RemoveAll(c => c.Name is "FloorText" or "FloorArrowDown" or "nue-build:FloorArrowUp" or "nue-build:FloorArrowDown");
        int index = controls.IndexOf(button);
        var style = new Dictionary<string, string>(button.Properties)
        {
            ["tooltip_type"] = "0",
            ["tooltip_text"] = NueText.Get("Left-click to go up a floor. Right-click to go down.")
        };
        controls[index] = button with { Bounds = bounds, Clip = clip, Caption = "", Action = vertical ? button.Action : "meitou:floor-up",
            Skin = "NUE_FloorReadoutButton", Properties = style };
        float iconSize = vertical ? Math.Min(bounds.Width * .70f, bounds.Height * .41f)
            : Math.Min(bounds.Width * .37f, bounds.Height * .67f);
        var iconBounds = vertical
            ? new UiRect(bounds.X + (bounds.Width - iconSize) / 2, bounds.Y + bounds.Height * .51f, iconSize, iconSize)
            : new UiRect(bounds.X + bounds.Width * .12f, bounds.Y + (bounds.Height - iconSize) / 2, iconSize, iconSize);
        float elapsed = Pulses.TryGetValue(__instance, out var pulse)
            ? (float)Stopwatch.GetElapsedTime(pulse.Started).TotalSeconds
            : float.PositiveInfinity;
        int currentFloor = number();
        int textIndex = InsertIcons(controls, index + 1, iconBounds, clip, currentFloor, pulse?.Direction ?? 0, elapsed);
        var numberBounds = vertical ? bounds with { Height = bounds.Height * .51f }
            : new UiRect(bounds.X + bounds.Width * .52f, bounds.Y, bounds.Width * .40f, bounds.Height);
        var numberStyle = new Dictionary<string, string>
        {
            ["TextAlign"] = "Center VCenter",
            ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["FontPixels"] = Math.Max(1, (int)Math.Min(numberBounds.Height * .68f, numberBounds.Width * .72f))
                .ToString(CultureInfo.InvariantCulture)
        };
        float offset = 0;
        if (pulse is not null && elapsed < NumberDuration &&
            pulse.TargetFloor == currentFloor && pulse.PreviousFloor != currentFloor)
        {
            float progress = elapsed / NumberDuration;
            float eased = 1 - MathF.Pow(1 - progress, 3);
            float travel = pulse.Direction * numberBounds.Height;
            offset = travel * (1 - eased);
            controls.Insert(textIndex++, NumberText("NueFloorPreviousText", pulse.PreviousFloor, -travel * eased));
        }
        controls.Insert(textIndex, NumberText("FloorText", currentFloor, offset));

        UiControl NumberText(string name, int value, float yOffset) =>
            new(name, "TextBox", numberBounds with { Y = numberBounds.Y + yOffset },
                value.ToString(CultureInfo.CurrentCulture), "", "", true, numberStyle, default,
                TextColour: new(.94f, .88f, .73f, 1), Pickable: false, Clip: numberBounds.Intersect(clip));
    }

    private static int InsertIcons(List<UiControl> controls, int index, UiRect bounds, UiRect clip,
        int floor, int direction, float elapsed)
    {
        float stackAlpha = Math.Clamp((elapsed - .25f) / (IconDuration - .25f), 0, 1);
        if (stackAlpha > 0)
        {
            // Floor zero is the ground layer. Basement floors stack below it.
            int layers = (int)Math.Min(1L + Math.Abs((long)floor), Math.Max(1, (int)(bounds.Height / 2)));
            float layerHeight = bounds.Height * .58f;
            float spacing = layers > 1 ? Math.Min(bounds.Height * .22f, (bounds.Height - layerHeight) / (layers - 1)) : 0;
            float top = bounds.Y + (bounds.Height - layerHeight - spacing * (layers - 1)) / 2;
            int active = floor < 0 ? layers - 1 : 0;
            for (int layer = layers - 1; layer >= 0; layer--)
            {
                string sprite = (layer == 0, layer == active) switch
                {
                    (true, true) => "70 42 64 32",
                    (true, false) => "2 42 64 32",
                    (false, true) => "70 78 64 32",
                    _ => "2 78 64 32"
                };
                AddImage($"NueFloorStack-{layer}", sprite, bounds with { Y = top + layer * spacing, Height = layerHeight }, stackAlpha);
            }
        }
        if (elapsed >= IconDuration)
            return index;

        string chevron = direction > 0 ? "70 2 64 16" : "70 22 64 16";
        for (int step = 0; step < 3; step++)
        {
            float age = elapsed - step * .055f;
            if (age < 0 || age >= .21f) continue;
            float alpha = Math.Min(1, age / .017f + .45f) * (1 - Math.Clamp((age - .045f) / .165f, 0, 1));
            float center = .24f + (direction > 0 ? 2 - step : step) * .24f;
            var frame = bounds with { Y = bounds.Y + (center - .125f) * bounds.Height, Height = bounds.Height * .25f };
            AddImage($"NueFloorChevron{step}", chevron, frame, alpha * (1 - stackAlpha));
        }
        return index;

        void AddImage(string name, string source, UiRect frame, float alpha)
        {
            var style = new Dictionary<string, string>
            {
                ["ImageTexture"] = iconTexture,
                ["ImageRect"] = source,
                ["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture)
            };
            controls.Insert(index++, new(name, "ImageBox", frame, "", "", "", true, style, default,
                Pickable: false, Clip: frame.Intersect(clip)));
        }
    }
}
