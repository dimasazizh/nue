namespace Nue.Unified;

internal static class UiThemes
{
    internal static string Asset(string name, string fallback)
    {
        var folder = Path.GetDirectoryName(fallback);
        if (folder == null || File.Exists(fallback)) return fallback;
        var path = Path.Combine(folder, "Skimsands", name);
        return File.Exists(path) ? path : fallback;
    }
}
