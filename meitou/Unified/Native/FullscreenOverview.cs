using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class FullscreenOverview
{
    internal static void Install(ModContext context)
    {
        var overview = NativeHud.Ui("Hud.MeitouOverviewWindow");
        context.Harmony.Patch(AccessTools.Method(overview, "ResolveBounds",
            [typeof(float), typeof(float), typeof(float), typeof(float)]),
            prefix: new HarmonyMethod(typeof(FullscreenOverview), nameof(FillViewport)));
        context.Harmony.Patch(AccessTools.Method(overview, "HandleHeaderDrag"),
            prefix: new HarmonyMethod(typeof(FullscreenOverview), nameof(DisableDrag)));
    }

    // The tab strip, active tab and pointer coverage all use these same bounds.
    // Keep the native scaled header and let the body take the remaining pixels.
    private static bool FillViewport(float __0, float __1, float __2,
        ref (UiRect Win, UiRect Head, UiRect Body) __result)
    {
        float width = __0, height = __1, scale = __2;
        float inset = 10 * scale, top = 8 * scale, header = 38 * scale;
        __result = (new UiRect(0, 0, width, height),
            new UiRect(inset, top, width - 2 * inset, header),
            new UiRect(0, top + header, width, height - top - header));
        return false;
    }

    private static bool DisableDrag() => false;
}
