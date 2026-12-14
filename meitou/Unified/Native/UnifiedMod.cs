using Meitou.Modding;

namespace Nue.Unified;

public sealed class UnifiedMod : IMod
{
    public sealed class Options
    {
        [Setting("Inspector layouts")] public bool Tabs { get; set; } = true;
        [Setting("Hover inspection")] public bool Hover { get; set; } = true;
        [Setting("Compass")] public bool Compass { get; set; } = true;
        [Setting("Alt names")] public bool AltCharacterNames { get; set; } = true;
        [Setting("Alt highlights")] public bool AltHighlights { get; set; } = true;
        [Setting("Map layers")] public bool Map { get; set; } = true;
    }

    public void Initialize(ModContext context)
    {
        var options = new Options();
        context.AddSettings(options);
        NativeHud.Install(context, options);
        if (options.AltCharacterNames) CharacterNameReveal.Install(context, options);
        if (options.AltHighlights) CharacterNameReveal.InstallHighlights(context);
        if (options.Map) WorldMapRegions.Install(context);
        context.Log("NUE native HUD initialized");
    }
}
