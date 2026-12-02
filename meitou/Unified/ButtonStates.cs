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
        if (MyGuiPresentation.HitTest(controls, p.X, p.Y) is { Type: "Button", Enabled: true, Action.Length: > 0 } hit)
            pressed = (hit.Name, hit.Action);
    }

    private static void Release(MouseButton button)
    {
        if (button == MouseButton.Left) pressed = null;
    }

    private static void PaintPressed(UiControl c, Vector2 mouse, ref string? active)
    {
        if (pressed is { } target && c.Name == target.Name && c.Action == target.Action &&
            (c.Clip ?? c.Bounds).Intersect(c.Bounds).Contains(mouse.X, mouse.Y))
            active = c.Action;
    }
}
