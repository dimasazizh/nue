using System.Reflection;
using HarmonyLib;
using Meitou.Modding;

namespace Nue.Unified;

internal static class UiThemes
{
    internal const string Default = "Skimsands";
    private static string[] choices = [Default];
    private static Dictionary<string, string> textures = new(StringComparer.OrdinalIgnoreCase);

    internal static void Register(ModContext context, UnifiedMod.Options options)
    {
        string root = Path.Combine(context.Folder, "gui", "gfx");
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(root))
            foreach (string folder in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
                folders.TryAdd(Path.GetFileName(folder), folder);

        choices = [Default, .. folders.Keys.Where(name => !name.Equals(Default, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase)];
        var settingConstructor = AccessTools.Constructor(typeof(ModSetting),
            [typeof(ModSettingsGroup), typeof(object), typeof(PropertyInfo), typeof(SettingAttribute)]);
        var choicesHook = AccessTools.Method(typeof(UiThemes), nameof(ThemeChoices));
        context.Harmony.Patch(settingConstructor, prefix: new HarmonyMethod(choicesHook));
        try
        {
            context.AddSettings(options);
        }
        finally
        {
            context.Harmony.Unpatch(settingConstructor, choicesHook);
        }

        textures = new(StringComparer.OrdinalIgnoreCase);
        if (!folders.TryGetValue(Default, out string? master)) return;
        foreach (string file in PngFiles(master))
            textures.TryAdd(Path.GetFileName(file), file);
        if (!options.Theme.Equals(Default, StringComparison.OrdinalIgnoreCase) &&
            folders.TryGetValue(options.Theme, out string? selected))
        {
            foreach (string file in PngFiles(selected))
            {
                string name = Path.GetFileName(file);
                if (textures.ContainsKey(name)) textures[name] = file;
            }
        }

        var painter = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        context.Harmony.Patch(AccessTools.Method(painter, "CreateUiPainter"),
            prefix: new HarmonyMethod(typeof(UiThemes), nameof(UseThemeTextures)));
        context.Log($"UI theme: {options.Theme}");
    }

    private static IEnumerable<string> PngFiles(string folder) => Directory.EnumerateFiles(folder)
        .Where(file => Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase))
        .Order(StringComparer.Ordinal);

    private static void ThemeChoices(PropertyInfo property, ref SettingAttribute about)
    {
        if (property.DeclaringType != typeof(UnifiedMod.Options) || property.Name != nameof(UnifiedMod.Options.Theme)) return;
        about = new SettingAttribute(about.Label) { Hint = about.Hint, SubGroup = about.SubGroup, Options = choices };
    }

    private static void UseThemeTextures(ref Func<string, string?> resolve)
    {
        var original = resolve;
        resolve = name => textures.TryGetValue(name, out string? file) ? file : original(name);
    }

    internal static string Asset(string name, string fallback) =>
        textures.TryGetValue(name, out string? file) ? file : fallback;
}
