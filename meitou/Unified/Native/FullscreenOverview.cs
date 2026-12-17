using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class FullscreenOverview
{
    internal static void Install(ModContext context)
    {
        var overview = NativeHud.Ui("Hud.MeitouOverviewWindow");
        // 0.33 adds a pointer argument. Both versions have one ResolveBounds
        // method and share the first three parameters consumed by FillViewport.
        var bounds = AccessTools.Method(overview, "ResolveBounds")
            ?? throw new MissingMethodException(overview.FullName, "ResolveBounds");
        context.Harmony.Patch(bounds,
            prefix: new HarmonyMethod(typeof(FullscreenOverview), nameof(FillViewport)));
        // 0.33 moved dragging into shared helpers. Fullscreen bounds already
        // ignore drag offsets, so leave the helpers used by other windows alone.
        if (overview.GetMethod("HandleHeaderDrag", AccessTools.all) is {} drag)
            context.Harmony.Patch(drag,
                prefix: new HarmonyMethod(typeof(FullscreenOverview), nameof(DisableDrag)));
    }

    // The tab strip, active tab and pointer coverage all use these same bounds.
    // Reserve the native header height for the taller overview tabs.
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
