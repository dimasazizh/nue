using Meitou.Modding;

namespace Nue.Unified;

public sealed class UnifiedMod : IMod
{
    public sealed class Options
    {
        [Setting("UI theme", Options=new[] {"Native","Fallout"})]
        public string Theme { get; set; } = "Native";
        [Setting("Inspector layouts")] public bool Tabs { get; set; } = true;
        [Setting("Hover inspection")] public bool Hover { get; set; } = true;
        [Setting("Inventory preview and equipment (restart)")] public bool Inventory { get; set; } = true;
        [Setting("3D crafting preview")] public bool CraftPreview { get; set; } = true;
        [Setting("Use native windows for world trade, barter and looting",VisibleWhen=nameof(Inventory))]
        public bool NativeInteractions { get; set; }
        [Setting("Extra inventory slots (restart)",VisibleWhen=nameof(Inventory))]
        public bool ExtraSlots { get; set; } = true;
        [Setting("Use NUE item icons (restart)")] public bool ItemIcons { get; set; } = true;
        [Setting("Item icon sharpness (restart)", VisibleWhen=nameof(ItemIcons),
            Options=new[] {"Soft","Normal","Sharp","Very Sharp"})]
        public string ItemIconSharpness { get; set; } = "Sharp";
        [Setting("Default inventory inspector", VisibleWhen=nameof(Inventory),
            Options=new[] {"Empty","Spider chart","Armor stack graph","Health bars"})]
        public string InventoryInspector { get; set; } = "Empty";
        [Setting("Default squad members in Barter", VisibleWhen=nameof(Inventory),
            Options=new[] {"2","3","4"})]
        public string BarterMembers { get; set; } = "2";
        [Setting("Default squad members in vendor trade and looting", VisibleWhen=nameof(Inventory),
            Options=new[] {"1","2","3"})]
        public string TradeMembers { get; set; } = "1";
        [Setting("Pause game while Overview is open")] public bool PauseOverview { get; set; } = true;
        [Setting("Animate and center overview tabs")] public bool CenterTabs { get; set; } = true;
        [Setting("Fullscreen animation speed", Options=new[] {"Off","Fast","Normal","Slow"})]
        public string AnimationSpeed { get; set; } = "Normal";
        [Setting("Equipment animations",VisibleWhen=nameof(Inventory))] public bool EquipmentAnimations { get; set; } = true;
        [Setting("Item movement animations",VisibleWhen=nameof(Inventory))] public bool MovementAnimations { get; set; } = true;
        [Setting("Hover animations",VisibleWhen=nameof(Inventory))] public bool HoverAnimations { get; set; } = true;
        [Setting("Tooltip animations",VisibleWhen=nameof(Inventory))] public bool TooltipAnimations { get; set; } = true;
        [Setting("Compass")] public bool Compass { get; set; } = true;
        [Setting("Alt names")] public bool AltCharacterNames { get; set; } = true;
        [Setting("Alt highlights")] public bool AltHighlights { get; set; } = true;
        [Setting("Map layers")] public bool Map { get; set; } = true;
    }

    public void Initialize(ModContext context)
    {
        var options = new Options();
        context.AddSettings(options);
        NativeArtwork.InstallTheme(context,options);
        if (!options.ItemIcons) ItemIconOverrides.Disable(context);
        IconMipmaps.Install(context,options.ItemIcons,options.ItemIconSharpness);
        NativeAtlasIcons.Install(context);
        WorldOrbitCursor.Install(context);
        NativePanelText.Install(context);
        NativeHud.Install(context, options);
        FullscreenOverview.Install(context);
        OverviewInventory.Install(context,options);
        NativeInventory.Install(context,options);
        if (options.AltCharacterNames) CharacterNameReveal.Install(context, options);
        if (options.AltHighlights) CharacterNameReveal.InstallHighlights(context);
        if (options.Map) WorldMapRegions.Install(context);
        context.Log("NUE native HUD initialized");
    }
}
