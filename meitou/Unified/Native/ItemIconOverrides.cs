using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Data.Ogre;
using Meitou.Modding;

namespace Nue.Unified;

internal static class ItemIconOverrides
{
    private static string folder = "";
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static void Disable(ModContext context)
    {
        folder = Path.GetFullPath(Path.Combine(context.Folder, "items", "icons"));
        context.Harmony.Patch(AccessTools.Constructor(typeof(ItemIconCache), [typeof(string[])]),
            prefix: new HarmonyMethod(typeof(ItemIconOverrides), nameof(FilterCache)));
        context.Harmony.Patch(AccessTools.Method(typeof(AssetLocator), nameof(AssetLocator.FindInGroup)),
            postfix: new HarmonyMethod(typeof(ItemIconOverrides), nameof(RestoreIcon)));
    }

    private static bool IsOurs(string path) =>
        path.Equals(folder, Comparison) || path.StartsWith(folder + Path.DirectorySeparatorChar, Comparison);

    private static void FilterCache(ref string[] __0) =>
        __0 = __0.Where(directory => !IsOurs(directory)).ToArray();

    // The resource index can already contain NUE when mod settings are loaded.
    // Replay its last-folder-wins lookup only for files supplied by this mod.
    private static void RestoreIcon(AssetLocator __instance, string __1, ref string? __result)
    {
        if (__1 != "Icons" || __result == null || !IsOurs(__result)) return;
        string name = Path.GetFileName(__result);
        __result = null;
        foreach (var location in __instance.Configured.Locations)
        {
            if (location.Group != "Icons" || location.Type != "FileSystem" || IsOurs(location.Path)) continue;
            string candidate = Path.Combine(location.Path, name);
            if (File.Exists(candidate)) __result = candidate;
            else if (!OperatingSystem.IsWindows() && Directory.Exists(location.Path))
                __result = Directory.EnumerateFiles(location.Path, name, new EnumerationOptions
                {
                    MatchCasing = MatchCasing.CaseInsensitive
                }).FirstOrDefault() ?? __result;
        }
    }
}
