using System.Numerics;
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
    private static (string Name, string Action)? pressed;

    internal static void Install(ModContext context)
    {
        var type = typeof(ButtonStates);
        context.Harmony.Patch(AccessTools.Method(Player, "MouseDown"),
            prefix: new HarmonyMethod(type, nameof(Press)));
        context.Harmony.Patch(AccessTools.Method(Player, "MouseUp"),
            prefix: new HarmonyMethod(type, nameof(Release)));
        context.Harmony.Patch(AccessTools.Method(typeof(UiPainter), "PaintCached"),
            prefix: new HarmonyMethod(type, nameof(PaintPressed)));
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
