using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class AspectFit
{
    private const float ReferenceAspect = 16f / 9;
    private static FieldInfo width = null!, height = null!, hud = null!;

    internal static void Install(ModContext context)
    {
        var player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        width = AccessTools.Field(player, "Width");
        height = AccessTools.Field(player, "Height");
        hud = AccessTools.Field(player, "FaithfulHud");
        context.Harmony.Patch(AccessTools.PropertyGetter(player, "UiScale"),
            postfix: new HarmonyMethod(typeof(AspectFit), nameof(FitWindowScale)));
        context.Harmony.Patch(AccessTools.Method(player, "ArrangeHud"),
            prefix: new HarmonyMethod(typeof(AspectFit), nameof(FitHud)) { priority = Priority.First });
        context.Harmony.Patch(AccessTools.Method(typeof(MyGuiScreenHost), "PlaceRoots"),
            transpiler: new HarmonyMethod(typeof(AspectFit), nameof(FitRelativeWindows)));
    }

    private static (float X, float Y) Fit(object player)
    {
        return Fit((int)width.GetValue(player)!, (int)height.GetValue(player)!);
    }

    private static (float X, float Y) Fit(float w, float h)
    {
        if (w <= 0 || h <= 0) return (1, 1);
        float aspect = w / h;
        return (Math.Min(1, ReferenceAspect / aspect), Math.Min(1, aspect / ReferenceAspect));
    }

    private static void FitWindowScale(object __instance, ref float __result) =>
        __result *= Fit(__instance).Y;

    private static IEnumerable<CodeInstruction> FitRelativeWindows(IEnumerable<CodeInstruction> instructions)
    {
        var native = AccessTools.Method(typeof(UiRect), "RelativeTo", [typeof(UiRect), typeof(bool)]);
        var fitted = AccessTools.Method(typeof(AspectFit), nameof(FittedWindowRect));
        foreach (var instruction in instructions)
        {
            if (native is not null && instruction.Calls(native))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = fitted;
            }
            yield return instruction;
        }
    }

    private static UiRect FittedWindowRect(in UiRect rect, UiRect viewport, bool relative)
    {
        if (!relative) return rect.RelativeTo(viewport, false);
        var (x, y) = Fit(viewport.Width, viewport.Height);
        var fitted = viewport with
        {
            Width = rect.Width >= 1 ? viewport.Width : viewport.Width * x,
            Height = rect.Height >= 1 ? viewport.Height : viewport.Height * y
        };
        return rect.RelativeTo(fitted, true);
    }

    private static void FitHud(object __instance, UiBindings b)
    {
        var (x, y) = Fit(__instance);
        if ((x == 1 && y == 1) || hud.GetValue(__instance) is not MyGuiLayout layout ||
            layout.Find("Root") is not { } root)
            return;

        foreach (var widget in root.Children)
        {
            if (!widget.RealPosition) continue;
            var position = widget.Position;
            float horizontal = widget.Name switch
            {
                "SquadPanelDragAndMove" or "TimeMoneyPanelDragAndMove" or "ShortcutsPanelHideEdge" or
                "BuildPanel" or "SpeedButtonsPanel" or "FloorPanelDragAndMove" or "OrdersPanelDragAndMove" or
                "NUE_JobsList" or "TownPanel" => 1,
                "MessagePanel" or "PausedPanel" or "LoadingPanel" or "BiomeTextPanel" => .5f,
                _ => 0
            };
            float vertical = widget.Name switch
            {
                "NUE_JobsList" or "PausedPanel" or "LoadingPanel" => 0,
                "TownPanel" or "BiomeTextPanel" => .5f,
                _ => 1
            };
            float fitX = position.Width >= 1 ? 1 : x;
            b.RelativePositions[widget] = new(position.X * fitX + horizontal * (1 - fitX),
                position.Y * y + vertical * (1 - y), position.Width * fitX, position.Height * y);
        }
    }
}
