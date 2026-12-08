using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class ButtonStates
{
    private static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
    private static readonly System.Reflection.MethodInfo ArrangeUi = AccessTools.Method(Player, "ArrangeUi");
    private static readonly System.Reflection.PropertyInfo UiVisible = AccessTools.Property(Player, "UiVisible");
    private static readonly System.Reflection.FieldInfo Mouse = AccessTools.Field(Player, "Mouse");
    private static readonly ConditionalWeakTable<object, CloseHover> CloseHovers = new();
    private const string CloseHoverSuffix = "-nue-close-hover";
    private static (string Name, string Action)? pressed;
    private static string closeTint = "";

    private sealed class CloseHover
    {
        public long Updated;
        public Dictionary<(string Name, string Action, string Argument, UiRect Bounds), float> Opacities = [];
    }

    internal static void Install(ModContext context)
    {
        var type = typeof(ButtonStates);
        const string atlas = "nue_build_commands.png";
        closeTint = UiPainter.IconTexture(UiThemes.Asset(atlas, Path.Combine(context.Folder, "gui", "gfx", "Skimsands", atlas)));
        context.Harmony.Patch(ArrangeUi, postfix: new HarmonyMethod(type, nameof(AddCloseHover)));
        context.Harmony.Patch(AccessTools.Method(Player, "MouseDown"),
            prefix: new HarmonyMethod(type, nameof(Press)));
        context.Harmony.Patch(AccessTools.Method(Player, "MouseUp"),
            prefix: new HarmonyMethod(type, nameof(Release)));
        context.Harmony.Patch(AccessTools.Method(typeof(UiPainter), "PaintCached"),
            prefix: new HarmonyMethod(type, nameof(PaintPressed)));
    }

    private static void AddCloseHover(object __instance, object __result)
    {
        if (__result is not List<UiControl> controls || Mouse.GetValue(__instance) is not Vector2 pointer) return;
        controls.RemoveAll(c => c.Name.EndsWith(CloseHoverSuffix, StringComparison.Ordinal));
        var hovered = MyGuiPresentation.HitTest(controls, pointer.X, pointer.Y);
        var state = CloseHovers.GetValue(__instance, static _ => new CloseHover());
        long now = Stopwatch.GetTimestamp();
        float seconds = state.Updated == 0 ? 0 : (float)Stopwatch.GetElapsedTime(state.Updated, now).TotalSeconds;
        state.Updated = now;
        var visible = new Dictionary<(string Name, string Action, string Argument, UiRect Bounds), float>();
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var button = controls[i];
            if (button.Type != "Button" || button.Enabled == false ||
                !(button.Skin == "Kenshi_CloseButtonSkin" || button.Name == "CloseButton" ||
                  button.Action.EndsWith(":close", StringComparison.OrdinalIgnoreCase))) continue;

            var key = (button.Name, button.Action, button.Argument, button.Bounds);
            bool over = ReferenceEquals(hovered, button);
            float alpha = Math.Clamp(state.Opacities.GetValueOrDefault(key) +
                (over ? seconds / .13f : -seconds / .19f), 0, 1);
            if (alpha <= 0) continue;
            visible[key] = alpha;
            var clip = button.Bounds.Intersect(button.Clip ?? button.Bounds);
            controls.Insert(i + 1, new(button.Name + CloseHoverSuffix, "ImageBox", button.Bounds, "", "", "", true,
                new Dictionary<string, string>
                {
                    ["ImageTexture"] = closeTint,
                    ["ImageRect"] = "202 12 4 4",
                    ["Alpha"] = (.55f * alpha * alpha * (3 - 2 * alpha)).ToString(CultureInfo.InvariantCulture)
                }, default, Pickable: false, Clip: clip));
        }
        state.Opacities = visible;
    }

    private static void Press(object __instance, MouseButton button, Vector2 p)
    {
        if (button != MouseButton.Left) return;
        pressed = null;
        if (UiVisible.GetValue(__instance) is not true ||
            ArrangeUi.Invoke(__instance, null) is not IReadOnlyList<UiControl> controls) return;
        if (MyGuiPresentation.HitTest(controls, p.X, p.Y) is { Type: "Button", Enabled: true, Action.Length: > 0 } hit
            && !SwitchesCaption(hit))
            pressed = (hit.Name, hit.Action);
    }

    private static void Release(MouseButton button)
    {
        if (button == MouseButton.Left) pressed = null;
    }

    private static bool SwitchesCaption(UiControl c) =>
        c.Name == "OpenBagButton" ||
        c.Action is "OpenBagButton" or "nue-toggle-accessories" or "nue-avatar-vitals" or "nue-skills-modifiers" or
            "nue-inspector:figure-mode" or "nue-map-layer:names" or "nue-map-layer:fill" or
            "nue-build:commands" or "nue-build:expand" ||
        c.Action.StartsWith("nue-rack:", StringComparison.Ordinal);

    private static void PaintPressed(ref UiControl c, Vector2 mouse, ref string? active)
    {
        if (c.Type == "Button" && SwitchesCaption(c))
        {
            if (active == c.Action) active = null;
            // Native screen captures can also set a pressed state directly.
            if (c.Properties.GetValueOrDefault("State") is "pushed" or "pushed_checked")
            {
                var properties = new Dictionary<string, string>(c.Properties);
                if (properties["State"] == "pushed_checked") properties["Checked"] = "true";
                properties.Remove("State");
                c = c with { Properties = properties };
            }
            return;
        }
        if (pressed is { } target && c.Name == target.Name && c.Action == target.Action &&
            (c.Clip ?? c.Bounds).Intersect(c.Bounds).Contains(mouse.X, mouse.Y))
            active = c.Action;
    }
}
