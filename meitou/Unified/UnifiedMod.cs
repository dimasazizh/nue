using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Modding;
using Nue.HoverStats;

namespace Nue.Unified;

public sealed class UnifiedMod : IMod
{
    private const string GameDefaultDelay = "Game default";
    private const string InstantDelay = "Instant";
    private const string CustomDelay = "Custom";
    private const string ComparisonOff = "Off";
    private const string ComparisonAlways = "Always on";
    private const string ComparisonAlt = "Hold Alt to compare";
    private static int tooltipDelayMilliseconds;

    public sealed class Options
    {
        private const string Restart = "(requires restart)";
        private const string Core = "Core Features";
        private const string ItemBackground = "Item Background Colour Picker";
        [Setting("Theme", Hint = "Choose the HUD and window graphics. " + Restart, SubGroup = "Appearance",
            Options = new[] { UiThemes.Default })]
        public string Theme { get; set; } = UiThemes.Default;
        [Setting("Transparency", Min = 0, Max = 100, Step = 1,
            Hint = "At 0% the background is solid, and at 100% it is invisible.", SubGroup = ItemBackground)]
        public int ItemBackgroundTransparency { get; set; }
        [Setting(ItemBackgroundPreview.Red, Min = 0, Max = 255, Step = 1, SubGroup = ItemBackground)]
        public int ItemBackgroundRed { get; set; } = 64;
        [Setting(ItemBackgroundPreview.Green, Min = 0, Max = 255, Step = 1, SubGroup = ItemBackground)]
        public int ItemBackgroundGreen { get; set; } = 54;
        [Setting(ItemBackgroundPreview.Blue, Min = 0, Max = 255, Step = 1, SubGroup = ItemBackground)]
        public int ItemBackgroundBlue { get; set; } = 41;
        [Setting("Tooltips follow the cursor", Hint = Restart, SubGroup = Core)] public bool CursorTooltips { get; set; } = true;
        [Setting("Tooltip delay", Hint = Restart, SubGroup = Core, Options = new[] { GameDefaultDelay, InstantDelay, CustomDelay })]
        public string TooltipDelayMode { get; set; } = CustomDelay;
        public bool UsesCustomTooltipDelay => TooltipDelayMode == CustomDelay;
        [Setting("Tooltip delay (ms)", Hint = Restart, SubGroup = Core, Min = 0, Max = 2000, Step = 50,
            VisibleWhen = nameof(UsesCustomTooltipDelay))]
        public int TooltipDelayMilliseconds { get; set; } = 400;
        [Setting("HUD compass", Hint = Restart, SubGroup = Core)] public bool Compass { get; set; } = true;
        [Setting("Health and Stats tabs and building panel", Hint = Restart, SubGroup = Core)] public bool Tabs { get; set; } = true;
        [Setting("Hover stats", Hint = "Show a character's stats in the HUD when you hover over them in the world. " + Restart,
            SubGroup = Core)]
        public bool Hover { get; set; } = true;
        [Setting("↳ Show character hover outline", Hint = "Requires Hover stats and the game's hover outline.",
            SubGroup = Core, VisibleWhen = nameof(Hover))]
        public bool ShowOutline { get; set; } = true;
        [Setting("Hold Alt to reveal character names", Hint = "Applies when MeitouClient's Show Character Names option is off.",
            SubGroup = Core)]
        public bool AltCharacterNames { get; set; } = true;
        public bool ContainerHighlights { get; set; }
        public string ContainerHighlightKey { get; set; } = "";
        [Setting("Inspect", Hint = "Add Inspect to the NPC context menu so you can open their Skills window. " + Restart,
            SubGroup = Core)]
        public bool Examine { get; set; } = true;
        [Setting("Inventory inspection and avatar", Hint = Restart, SubGroup = Core)] public bool Avatar { get; set; } = true;
        [Setting("Extra inventory slots",
            Hint = "Enable accessory slots and quick equip. Equipped accessories stay accessible when disabled. " + Restart,
            SubGroup = Core, VisibleWhen = nameof(Avatar))]
        public bool ExtraInventorySlots { get; set; } = true;
        public const string SplitEyeSlots = "3×1 Eyes + 3×1 Extra Hat";
        public const string TallEyeSlot = "3×2 Eyes";
        [Setting("Extra slot layout", Hint = Restart, SubGroup = Core, VisibleWhen = nameof(ExtraInventorySlots),
            Options = new[] { SplitEyeSlots, TallEyeSlot })]
        public string ExtraSlotLayout { get; set; } = SplitEyeSlots;
        [Setting("Inventory search", Hint = Restart, SubGroup = Core)] public bool Search { get; set; } = true;
        [Setting("Crafting search", Hint = Restart, SubGroup = Core)] public bool CraftingSearch { get; set; } = true;
        [Setting("Research search", Hint = Restart, SubGroup = Core)] public bool ResearchSearch { get; set; } = true;
        [Setting("Gear comparison", Hint = Restart, SubGroup = Core,
            Options = new[] { ComparisonOff, ComparisonAlways, ComparisonAlt })]
        public string GearComparisonMode { get; set; } = ComparisonAlways;
        [Setting("Character inspector", Hint = Restart, SubGroup = Core)] public bool CharacterInspector { get; set; } = true;
        [Setting("Item Markers compatibility", Hint = "Fit Item Markers to NUE equipment slots. Requires Item Markers. " + Restart,
            SubGroup = "Mod Compatibility")]
        public bool ItemMarkersCompatibility { get; set; } = true;
        [Setting("Timelight world map", Hint = "Show Timelight's live view in the interactive map when its embedding API is available. " + Restart,
            SubGroup = "Mod Compatibility")]
        public bool TimelightWorldMap { get; set; } = true;
    }

    private static void FollowPointer(ref Meitou.Game.Ui.TooltipKind kind, ref Meitou.Data.Ui.UiRect? given,
        ref System.Numerics.Vector2? point, string prefix)
    {
        if(prefix!="tooltip" || kind==Meitou.Game.Ui.TooltipKind.Static) return;
        kind=Meitou.Game.Ui.TooltipKind.Floating;
        given=null;
        point=null;
    }

    private static void PlaceFloatingTooltip(Meitou.Game.Ui.TooltipKind kind, System.Numerics.Vector2 pointer,
        float width, int screenWidth, ref (float X, float Top) __result)
    {
        if (kind != Meitou.Game.Ui.TooltipKind.Floating) return;
        const float gapX = 16, gapY = 20;
        float right = pointer.X + gapX;
        __result = (right + width <= screenWidth ? right : pointer.X - gapX - width, pointer.Y + gapY);
    }

    private static IEnumerable<CodeInstruction> SetTooltipDelay(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        for (int i = 0; i + 1 < code.Count; i++)
        {
            if (code[i].opcode != OpCodes.Ldc_I4_1 || code[i + 1].opcode != OpCodes.Stfld
                || code[i + 1].operand is not FieldInfo { Name: "_tipShown" } shown
                || AccessTools.Field(shown.DeclaringType!, "_tipSince") is not { } since) continue;

            // Gate the transition to visible, including the paths that normally show immediately.
            code[i].opcode = OpCodes.Ldarg_0;
            code[i].operand = null;
            code.Insert(i + 1, new CodeInstruction(OpCodes.Ldfld, since));
            code.Insert(i + 2, new CodeInstruction(OpCodes.Call,
                AccessTools.Method(typeof(UnifiedMod), nameof(TooltipDelayElapsed))));
            // Let every path reach the gate, even if the custom delay is shorter than the native delay.
            for (int j = i - 1; j >= 0; j--)
            {
                if (code[j].opcode == OpCodes.Ldc_R8 && code[j].operand is 0.5d)
                {
                    code[j].operand = 0d;
                    break;
                }
                if (code[j].opcode == OpCodes.Ldc_R4 && code[j].operand is 0.5f)
                {
                    code[j].operand = 0f;
                    break;
                }
            }
            break;
        }
        return code;
    }

    private static bool TooltipDelayElapsed(long since) =>
        Stopwatch.GetElapsedTime(since).TotalMilliseconds >= tooltipDelayMilliseconds;

    public void Initialize(ModContext context)
    {
        var options = new Options();
        SearchCompare.NueText.Register(context);
        UiThemes.Register(context, options);
        AspectFit.Install(context);
        ButtonStates.Install(context);
        var tooltipRuntime = typeof(IMod).Assembly.GetType("Meitou.Game.Ui.TooltipRuntime", true);
        if (options.TooltipDelayMode is InstantDelay or CustomDelay)
        {
            tooltipDelayMilliseconds = options.TooltipDelayMode == InstantDelay
                ? 0 : Math.Clamp(options.TooltipDelayMilliseconds, 0, 2000);
            context.Harmony.Patch(AccessTools.Method(tooltipRuntime, "AddHoverLabel"),
                transpiler: new HarmonyMethod(typeof(UnifiedMod), nameof(SetTooltipDelay)));
        }
        InventoryAvatar.AvatarMod.ItemBackgroundColour = () => new(
            Math.Clamp(options.ItemBackgroundRed, 0, 255) / 255f,
            Math.Clamp(options.ItemBackgroundGreen, 0, 255) / 255f,
            Math.Clamp(options.ItemBackgroundBlue, 0, 255) / 255f,
            1 - Math.Clamp(options.ItemBackgroundTransparency, 0, 100) / 100f);
        ItemBackgroundPreview.Install(context);
        CharacterNameReveal.Install(context, options);
        if (options.CursorTooltips)
        {
            context.Harmony.Patch(AccessTools.Method(tooltipRuntime, "PlaceTooltip"),
                prefix: new HarmonyMethod(typeof(UnifiedMod), nameof(FollowPointer)));
            var tooltipLayout = typeof(IMod).Assembly.GetType("Meitou.Game.Ui.UiTooltips", true);
            context.Harmony.Patch(AccessTools.Method(tooltipLayout, "Place"),
                postfix: new HarmonyMethod(typeof(UnifiedMod), nameof(PlaceFloatingTooltip)));
        }
        new StatsMod().Install(context, () => options.Hover && options.ShowOutline,
            options.Hover, options.Examine, racialXp: true, publishInventoryReadouts: options.Avatar);
        HudTabs.HudTabsMod.InstallReadouts(context);
        FloorControl.Install(context);
        CharacterWindowReveal.Install(context);
        SquadSpeedHover.Install(context);
        if (options.Tabs) new HudTabs.HudTabsMod().Initialize(context);
        if (options.Compass) new Compass.CompassMod().Initialize(context);
        new InventoryAvatar.AvatarMod().Install(context, options.Avatar, options.ExtraInventorySlots,
            options.ExtraSlotLayout == Options.TallEyeSlot);
        if (options.Avatar && options.ItemMarkersCompatibility)
            InventoryAvatar.AvatarMod.EnableItemMarkersCompatibility(context);
        var comparison = options.GearComparisonMode switch
        {
            ComparisonOff => SearchCompare.SearchMod.ComparisonMode.Off,
            ComparisonAlt => SearchCompare.SearchMod.ComparisonMode.HoldAlt,
            _ => SearchCompare.SearchMod.ComparisonMode.Always
        };
        if (options.Search || options.CraftingSearch || options.ResearchSearch || comparison != SearchCompare.SearchMod.ComparisonMode.Off)
            new SearchCompare.SearchMod().Install(context, options.Search, options.CraftingSearch, options.ResearchSearch, comparison);
        new SkillPortrait.PortraitMod().Initialize(context);
        SquadPortraitPulse.Install(context);
        SmoothInventoryMeters.Install(context);
        SearchCompare.SearchMod.InstallQueueCancelStyle(context);
        SkillsLayout.Install(context);
        if (options.CharacterInspector) CharacterInspector.Enable(context);
        if (options.TimelightWorldMap) TimelightWorldMap.Install(context);
        WorldMapRegions.Install(context);
        BuildMenuLayout.Install(context);
    }
}
