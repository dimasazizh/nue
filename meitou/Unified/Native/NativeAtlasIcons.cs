using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class NativeAtlasIcons
{
    private static readonly Type TitleMenu = typeof(IMod).Assembly.GetType("Meitou.Game.Title.TitleMenu", true)!;
    private static readonly FieldInfo Player = AccessTools.Field(TitleMenu, "<player>P");
    private static readonly FieldInfo Resources = AccessTools.Field(Player.FieldType, "UiResources");
    private static readonly Dictionary<UiRect, string> TitleIcons = new()
    {
        [new(108, 88, 33, 37)] = "pic_PointerMed",
        [new(222, 90, 32, 23)] = "pic_PointerLift",
        [new(165, 0, 31, 36)] = "pic_PointerDoor",
        [new(146, 88, 34, 37)] = "pic_PointerUse",
        [new(49, 0, 44, 36)] = "pic_PointerTalk",
        [new(202, 126, 30, 36)] = "pic_PointerDoorEscape"
    };
    private static readonly ConditionalWeakTable<MyGuiResources, Dictionary<UiRect, UiRect>> Bounds = new();

    internal static void Install(ModContext context) => context.Harmony.Patch(
        AccessTools.Method(TitleMenu, "TightIconBounds"),
        prefix: new HarmonyMethod(typeof(NativeAtlasIcons), nameof(UseImageSetBounds)));

    private static void UseImageSetBounds(object __instance, ref UiRect __0)
    {
        if (!TitleIcons.TryGetValue(__0, out string? resource) ||
            Resources.GetValue(Player.GetValue(__instance)) is not MyGuiResources resources) return;
        var cache = Bounds.GetOrCreateValue(resources);
        if (!cache.TryGetValue(__0, out var bounds))
        {
            var properties = new Dictionary<string, string>
            {
                ["ImageResource"] = resource,
                ["ImageGroup"] = "Pointer",
                ["ImageName"] = "Pointer"
            };
            var image = MyGuiImages.Resolve(resources, properties);
            if (image == null || !string.Equals(image.Texture, "Kenshi_UI.png", StringComparison.OrdinalIgnoreCase)) return;
            bounds = image.Source;
            cache[__0] = bounds;
        }
        // The native title menu trims its hard-coded rectangles. Supply the same
        // atlas region the pointer renderer uses before it trims transparent pixels.
        __0 = bounds;
    }
}
