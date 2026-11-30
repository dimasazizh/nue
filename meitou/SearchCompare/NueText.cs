using Meitou.Modding;

namespace Nue.SearchCompare;

internal static class NueText
{
    private static Func<string, string>? translate;

    internal static void Register(ModContext context)
    {
        bool loaded = context.AddTranslations("nue");
        translate = context.Tr;
        string catalog = loaded ? "NUE catalog loaded" : "using game catalog and source text";
        context.Log($"Language: {context.Language} ({catalog}).");
    }

    internal static string Get(string english) => translate?.Invoke(english) ?? english;
}
