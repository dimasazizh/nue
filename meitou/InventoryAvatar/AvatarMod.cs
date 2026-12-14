using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation.Items;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Characters;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod : IMod
{
    private const string Texture = "nue:inventory-avatar";
    private static readonly string[] Labels = ["Idle", "Attack stance", "Sitting on mat", "Sleeping / lying"];
    private static readonly string[] StandingIdles =
        ["idle_stand_normal", "idle_stand_relax", "idle_stand_confident", "idle_stand_guard"];
    private sealed class PreviewState
    {
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public int choice, background, width = 280, height = 540, framedPose = -1;
        public float yaw = .12f, zoom = 1f, framePadding, eyeHeight;
        public SkeletonRig? idleRig;
        public string[] idleStances = [];
        public bool idleBreathing;
        public float? idleFootHeight;
        public bool expanded, backgroundsOpen;
        public bool showAccessories = true;
        public CharacterId subject = CharacterId.None;
        public UiPainter? publishedPainter;
        public CharacterId publishedSubject = CharacterId.None;
        public EditorStageRequest? request;
        public Vector3[]? framePoints;
        public object? framedAsset;
        public long framedKey;
        public string? openRack;
        public PrimaryStackPreview? primaryStack;
        public string? pinnedPrimaryStack;
        public bool suppressStackHover, primaryStackHovered;
        public UiRect? primaryStackPopup;
        public UiRect bagArea;
        public float inventoryCell, inventoryTitleHeight, footerButtonHeight;
        public bool? showHealthOverride;
        public bool mainHudShowsStats;
#if NUE_UNIFIED
        public readonly Nue.Unified.CharacterInspector.View Inspector = new();
#endif
    }
    private static readonly PreviewState own = new(), other = new();
    private static PreviewState active = own, dragged = own;
    private static float lastDragX;
    private static MyGuiScreenHost? dragHost;
    private static readonly string[] Backgrounds = ["Desert", "Swamp", "Black"];
#if NUE_UNIFIED
    private static readonly (string Widget, string Caption)[] InventoryCaptions =
    [
        ("InventoryMainTitle", "INVENTORY"), ("ArrangeButton", "ARRANGE"), ("lbBackpack", "BACKPACK"),
        ("lbWeapon1", "PRIMARY"), ("lbWeapon2", "SECONDARY"), ("lbShirt", "SHIRT"),
        ("lbHead", "HELMET"), ("lbPants", "PANTS"), ("lbArmor", "BODY ARMOR"),
        ("lbBoots", "BOOTS"), ("lbBelt", "BELT"), ("NueArmTitle", "ARMS"), ("NueLegTitle", "LEGS")
    ];
#endif
    private static string folder = "";
    private static MyGuiLayout inspection = null!;
    private static object? ui, renderer;

    private static Type GameType(string name) => typeof(IMod).Assembly.GetType("Meitou.Game." + name, true)!;
    private static readonly Type Player = GameType("PlayerInterface"), Host = GameType("GameHost"),
        Render = GameType("Rendering.Characters.CharacterRenderer");
    private static readonly FieldInfo PlayerField = AccessTools.Field(Host, "Player");
    private static readonly Type? CharacterFeed = Host.Assembly.GetType("Meitou.Game.Host.WorldSync.CharacterFeed");
    private static readonly FieldInfo? CharacterFeedHost = CharacterFeed is null ? null : AccessTools.Field(CharacterFeed, "<host>P");
    private static readonly FieldInfo Screens = AccessTools.Field(Player, "FaithfulScreens");
    private static readonly MethodInfo GetInventory = AccessTools.PropertyGetter(Player, "InventoryWindows");
    private static readonly MethodInfo Owner = AccessTools.Method(GameType("Ui.InventoryWindows"), "WindowCharacter");
    private static readonly MethodInfo GetRenderer = AccessTools.PropertyGetter(Host, "ActiveCharacters");
    private static readonly PropertyInfo Stage = AccessTools.Property(Render, "StageRequest");
    private static readonly MethodInfo Draw = AccessTools.Method(Render, "DrawStage"), Resolve = AccessTools.Method(Render, "ResolveStage");
    private static readonly PropertyInfo Picture = AccessTools.Property(Render, "StageTexture");
    private static readonly FieldInfo Painter = AccessTools.Field(Player, "UiPainter");
    private static readonly PropertyInfo StageView = AccessTools.Property(Render, "StageView");
    private static string TextureName => active == other ? Texture+"-partner" : Texture;
    private static string InventoryText(string english)
    {
#if NUE_UNIFIED
        return Nue.SearchCompare.NueText.Get(english);
#else
        return english;
#endif
    }
    private static readonly FieldInfo Library = AccessTools.Field(Host, "AnimationLibrary");

    private static readonly FieldInfo Editor = AccessTools.Field(Host, "CharacterEditor");
    private static readonly MethodInfo Bar = AccessTools.PropertyGetter(Editor.FieldType, "Bar");
    private static readonly MethodInfo ClipTime = AccessTools.Method(Bar.ReturnType, "EditorClipTime");

    private static bool extraInventorySlots;

    public void Initialize(ModContext context) => Install(context, true, true);

    internal void Install(ModContext context, bool preview, bool extraSlots, bool tallEyes = false)
    {
        tallEyeSlot = tallEyes;
        int eyes = Array.FindIndex(Accessories, slot => slot.Section == "eyes_eyes");
        Accessories[eyes].Rows = tallEyes ? 2 : 1;
        extraInventorySlots = extraSlots;
        folder = context.Folder;
        inspection = MyGuiReader.ReadLayout(Path.Combine(folder, "InventoryInspection.layout"));
        ConfigurePockets(inspection.Roots[0]);
        After(typeof(ItemFactory), nameof(ItemFactory.MainSize), nameof(PocketSize));
        context.Harmony.Patch(SavedInventoryMethod(),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(BeforeLoad)),
            postfix: new HarmonyMethod(typeof(AvatarMod), nameof(FitSavedPockets)),
            finalizer: new HarmonyMethod(typeof(AvatarMod), nameof(EndLoad)));
        // Keep the slot registrations so saved equipment continues to load.
        foreach (var slot in Accessories)
            context.AddEquipmentSlot(new ModSlot(slot.Section, slot.Fcs, slot.Columns, slot.Rows, slot.X, slot.Y)
            {
                MaxItems = slot.Limit,
                Secondary = slot.Secondary,
                RollFromClothing = extraSlots && !slot.Secondary
            });
        context.Harmony.Patch(AccessTools.Method(typeof(CharacterAppearance), "WornArmour", [typeof(List<GameRecord>)]),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(KeepAllWornArmour)));
        After(GameType("Ui.InventoryLayout"), "AddModSlots", nameof(PlaceAccessories));
        if (extraSlots) InstallAccessoryQuickEquip(context);
        if (!preview) return;
        After(Render, "StageCamera", nameof(FrameAvatar));
        context.Harmony.Patch(AccessTools.Method(GameType("Ui.ScreenRouter"), "BindFaithfulScreen"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(SelectLayout)),
            postfix: new HarmonyMethod(typeof(AvatarMod), nameof(BindTradeChrome)));
        After(GameType("Ui.ScreenRouter"), "AddFaithfulContent", nameof(FitTradeArrangeButton));
        After(typeof(MyGuiScreenHost), "PlaceRoots", nameof(PlaceVendorViewport));
        After(GameType("Ui.TradeWindows"), "ArrangeTraderWindow", nameof(FinishVendorLayout));
        var presentation = typeof(MyGuiLayout).Assembly.GetType("Meitou.Data.Ui.MyGuiPresentation", true)!;
        context.Harmony.Patch(AccessTools.Method(presentation, "VisitScrollView"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(PrepareVendorScrollView)));
        After(GameType("Ui.InventoryWindows"), "SectionsOf", nameof(IncludeLimbTargets));
        After(GameType("Ui.InventoryWindows"), "BagWanted", nameof(DefaultBag));
        After(Layout, "ArrangeEquipmentGrid", nameof(FitPocketGrid));
        After(Layout, "ArrangeEquipmentGrid", nameof(FitAnimalGrid));
        context.Harmony.Patch(AccessTools.Method(Layout, "TrimAnimalWindow"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(KeepAnimalPanelHeight)));
        After(Layout, "ArrangeContainerGrid", nameof(FitBagCells));
        context.Harmony.Patch(AccessTools.Method(GameType("Ui.TradeWindows"), "SyncLootScreen"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(EndTradeOnPartnerSelection)));
        context.Harmony.Patch(AccessTools.Method(GameType("Ui.InventoryWindows"),"Spot"),
            prefix:new HarmonyMethod(typeof(AvatarMod),nameof(WeaponDrop)));
        InstallEquipmentDropPreview(context);
        InstallInventoryFeedback(context);
        void After(Type type, string target, string method) => context.Harmony.Patch(AccessTools.Method(type,target),
            postfix: new HarmonyMethod(typeof(AvatarMod),method));
        foreach(string name in new[]{"PlaceCharacterWindow","PlaceBagWindow"})
            context.Harmony.Patch(AccessTools.Method(Layout,name),prefix:new HarmonyMethod(typeof(AvatarMod),nameof(NormalPlacement)));
        After(GameType("Ui.InventoryLayout"), "BindInventoryGeometry", nameof(DockInventory));
        After(GameType("Ui.ScreenRouter"), "AddInventoryContent", nameof(Controls));
        After(GameType("Ui.ScreenRouter"), "FaithfulAction", nameof(Click));
#if NUE_UNIFIED
        context.Harmony.Patch(AccessTools.Method(GameType("Ui.ScreenRouter"), "FaithfulAction"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(InspectorAction)));
#endif
        After(CharacterFeed ?? Host, "FillDrawList", nameof(Prepare));
        After(typeof(MyGuiScreenHost),"Raise",nameof(KeepBagAbove));
        After(Render,"GatherPortraitKeys",nameof(IncludePartnerPose));
        context.Harmony.Patch(AccessTools.Method(Render,"Dispose"), prefix:new HarmonyMethod(typeof(AvatarMod),nameof(ReleasePartnerTargets)));
        After(Render, "DrawPortraits", nameof(Paint));
        After(Player, "MouseDown", nameof(StartDrag));
        context.Harmony.Patch(AccessTools.Method(Player, "MouseDown"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(ClickPrimaryStack)));
        After(Player, "MouseMove", nameof(RefreshPrimaryStackHover));
        InstallPrimaryStackPocket(context);
        After(Player, "MouseMove", nameof(Rotate));
        After(Player, "MouseUp", nameof(EndDrag));
        After(typeof(MyGuiScreenHost), "Wheel", nameof(Zoom));
    }

    private static bool tallEyeSlot;
    private static readonly (string Section, string Label, int Fcs, int Columns, int Rows,
        int Limit, bool Secondary, int X, int Y)[] Accessories =
    [
        ("eyes_hats", "EXTRA HAT", 3, 3, 1, 1, true, 280, 294),
        ("eyes_eyes", "EYES", 4, 3, 1, 1, false, 280, 240),
        ("eyes_belts", "EXTRA BELT", 14, 3, 1, 1, true, 280, 267),
        ("gloves", "HANDS", 10, 2, 2, 4, false, 362, 240),
        ("neck", "NECK", 11, 2, 2, 1, false, 424, 240)
    ];

    private static bool KeepAllWornArmour(List<GameRecord> items, ref List<GameRecord> __result)
    {
        // The native collector replaces earlier armour with the same FCS attach slot.
        // Equipment in secondary sections still shares the attachment point with the primary section.
        __result = items.FindAll(item => item.Type == FcsRecordType.Armour);
        return false;
    }

    // The native item icons and hit targets are arranged after these slot controls.
    private static void PlaceAccessories(List<UiControl> controls)
    {
        if (controls.Find(c => c.Name == "NueAccessoriesArea") is not {} strip) return;
        var clip = strip.Bounds.Intersect(strip.Clip ?? strip.Bounds);
        if (clip.Width <= 0 || clip.Height <= 0) return;
        bool showing = strip.Properties.GetValueOrDefault("NueShowAccessories") == "true";
        if (strip.Properties.GetValueOrDefault("NueCanShowAccessories") == "true" &&
            controls.Find(c => c.Name == "NueToggleAccessoriesArea") is {} toggle)
        {
            controls.Add(new("NueToggleAccessories", "Button", toggle.Bounds,
                InventoryText(showing ? "LIMBS" : "EXTRA SLOTS"), "nue-toggle-accessories", "Kenshi_Button1Skin",
                true, new Dictionary<string, string> { ["TextAlign"] = "Center VCenter",
                    ["FontName"] = "Kenshi_PaintedTextFont_Medium" }, default,
                Pickable: true, Clip: toggle.Clip ?? toggle.Bounds));
        }
        if (!showing)
        {
            controls.RemoveAll(c => Accessories.Any(slot => slot.Section == c.Name));
            return;
        }
        bool showHat = strip.Properties.GetValueOrDefault("NueShowExtraHat") != "false";
        if (!showHat) controls.RemoveAll(c => c.Name == "eyes_hats");
        if (controls.Find(c => c.Name == "main") is not {} inventory ||
            controls.Find(c => c.Name == "NueTile-boots") is not {} boots) return;
        float side = Math.Min(boots.Bounds.Width, boots.Bounds.Height);
        if (side <= 0) return;
        float left = boots.Bounds.X + (boots.Bounds.Width - side) / 2;
        clip = clip with { X = left, Width = side };
        int wideRows = tallEyeSlot && showHat ? 4 : 3;
        float available = Math.Min(clip.Y + clip.Height, inventory.Bounds.Y + inventory.Bounds.Height) - inventory.Bounds.Y;
        float labelHeight = Math.Min(side * .16f, Math.Max(0, available - side) / 6);
        var bootsLabel = controls.Find(c => c.Name == "lbBoots");
        float captionHeight = bootsLabel?.Bounds.Height ?? labelHeight;
        float captionOffset = bootsLabel is null ? labelHeight : boots.Bounds.Y - bootsLabel.Bounds.Y;
        float gap = side * .04f;
        float pairedWidth = (side - gap) / 2;
        int rows = showHat ? 4 : 3;
        float thinHeight = tallEyeSlot
            ? Math.Min(side / 3, Math.Max(0, available - (rows - 1) * labelHeight) / (wideRows + 1.5f))
            : side / 3;
        float wideHeight = wideRows * thinHeight;
        float pairedHeight = Math.Min(pairedWidth, available - wideHeight - (rows - 1) * labelHeight);
        if (pairedHeight <= 0) return;
        float rowGap = Math.Max(0, (available - wideHeight - pairedHeight - (rows - 1) * labelHeight) / (rows - 1));
        float y = inventory.Bounds.Y - labelHeight;
        foreach (var slot in Accessories.OrderBy(slot => slot.Section switch
            { "eyes_hats" => 0, "eyes_eyes" => 1, "gloves" => 2, "neck" => 3, _ => 4 }))
        {
            int index = controls.FindIndex(c => c.Name == slot.Section);
            if (index < 0) continue;
            var tile = controls[index];
            bool paired = slot.Section is "gloves" or "neck";
            float x = slot.Section == "neck" ? left + pairedWidth + gap : left;
            var bounds = new UiRect(x, y + labelHeight, paired ? pairedWidth : side, paired ? pairedHeight : thinHeight * slot.Rows);
            var properties = new Dictionary<string, string>(tile.Properties)
            {
                ["TileSize"] = FormattableString.Invariant($"{bounds.Width / slot.Columns} {bounds.Height / slot.Rows}")
            };
            string skin = slot.Section switch
            {
                "eyes_hats" => "NUE_Equipment_hat",
                "eyes_eyes" => "NUE_Equipment_eyes",
                "eyes_belts" => "NUE_Equipment_belt",
                "gloves" => "NUE_Equipment_gloves",
                _ => "NUE_Equipment_armour"
            };
            controls[index] = tile with { Bounds = bounds, Clip = clip, Properties = properties, Skin = skin };
            controls.Add(new(slot.Section + "-label", "TextBox",
                new(x, bounds.Y - captionOffset, bounds.Width, captionHeight), InventoryText(slot.Label),
                "", "", true, new Dictionary<string, string> { ["TextAlign"] = "Center VCenter",
                    ["TextColour"] = "0.91 0.74 0.45", ["FontName"] = "Kenshi_StandardFont_Small" },
                default, Pickable: false, Clip: clip));
            if (slot.Section != "gloves") y += labelHeight + bounds.Height + rowGap;
        }
    }

    private static readonly Type Layout = GameType("Ui.InventoryLayout");
    private static readonly FieldInfo LayoutPlayer = Layout.GetFields(AccessTools.allDeclared).Single(f=>f.FieldType==Player);
    private static readonly FieldInfo Width = AccessTools.Field(Player,"Width"), Height = AccessTools.Field(Player,"Height");
    private static readonly MethodInfo GetLayout = AccessTools.PropertyGetter(Player,"InventoryLayout"),
        Linked = AccessTools.Method(Layout,"InWindowRow");

    private static CharacterSnapshot? Subject(object player)
    {
        var screens=(MyGuiScreenHost)Screens.GetValue(player)!;
        if (!screens.IsOpen("inventory")) return null;
        var inventories = GetInventory.Invoke(player,null);
        var owner = Owner.Invoke(inventories,["inventory"]) as CharacterSnapshot;
        var partner = screens.IsOpen("loot") ? Owner.Invoke(inventories,["loot"]) as CharacterSnapshot : null;
        if (active == other)
            return TradePartner(screens.IsOpen("trader"),owner,partner);
        if (partner == null && LinkedStockScreen(player) is null && (bool)Linked.Invoke(GetLayout.Invoke(player,null),null)!) return null;
        return owner is {Animal:false, Appearance:not null} ? owner : null;
    }

    private static CharacterSnapshot? TradePartner(bool merchant, CharacterSnapshot? owner, CharacterSnapshot? partner) =>
        !merchant && owner != null && partner is { Animal:false, Appearance:not null } && partner.Id != owner.Id
            ? partner : null;

    private static bool NormalPlacement(object __instance)
    {
        var player = LayoutPlayer.GetValue(__instance)!;
        if (Screens.GetValue(player) is MyGuiScreenHost screens && StandaloneAnimal(player, screens) != null) return false;
        return LinkedStockScreen(player) is not null || Subject(player) == null;
    }

    private static void SelectLayout(string id, object __instance)
    {
        if (id is not ("inventory" or "loot")) return;
        var player = RouterPlayer.GetValue(__instance)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        active = id == "loot" ? other : own;
        var character = Owner.Invoke(GetInventory.Invoke(player, null), [id]) as CharacterSnapshot;
        var current = screens.Layout(id);
        if (character is { Animal: true })
        {
            var animal = NativeInventoryLayout(player, animal: true);
            if (current.Find("MainSectionName") == null ||
                current.Roots[0].Position != animal.Roots[0].Position)
                screens.Replace(id, animal);
            active.bagArea = default;
            active.inventoryTitleHeight = 0;
            return;
        }

        bool inspecting = Subject(player) != null;
        if (inspecting)
        {
            if (current.Find("NuePreviewArea") == null)
                screens.Replace(id, id == "loot" ? MirroredInspection() : inspection);
            return;
        }
        if (current.Find("NuePreviewArea") != null || current.Find("MainSectionName") != null)
            screens.Replace(id, NativeInventoryLayout(player, animal: false));
        active.bagArea = default;
        active.inventoryTitleHeight = 0;
    }

    private static MyGuiLayout NativeInventoryLayout(object player, bool animal)
    {
        var trade = AccessTools.PropertyGetter(Player, "TradeWindows").Invoke(player, null)!;
        string field = animal ? "AnimalInventoryLayout" : "CharacterInventoryLayout";
        return (MyGuiLayout)AccessTools.Field(trade.GetType(), field).GetValue(trade)!;
    }

    private static void DockInventory(string id, UiBindings b, object __instance)
    {
        if (!b.Positions.TryGetValue("Root", out var root)) return;
        active = id is "loot" or "loot-bag" ? other : own;
        bool paired = DockTrade(id, b, __instance, root);
        if (id is not ("inventory" or "bag" or "loot" or "loot-bag")) return;
        var player = LayoutPlayer.GetValue(__instance)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        if (!paired && id is ("inventory" or "bag") && StandaloneAnimal(player, screens) is {} animal)
        {
            var (width, height, gap, half, panelHeight) = TradeDimensions(player);
            BindAnimalInventory(id, b, root, player, screens, animal, width, height, gap, half, panelHeight, trading: false);
            return;
        }
        if (paired && id == "loot" &&
            Owner.Invoke(GetInventory.Invoke(player, null), ["loot"]) is CharacterSnapshot { IsPlayer: true })
        {
            b.Disabled.Remove("ArrangeButton");
            b.Actions["ArrangeButton"] = "ArrangeButton";
        }
        if (Subject(player) is not {} subject) return;
        if (id is "bag" or "loot-bag")
        {
            if (active.bagArea.Width <= 0 || active.bagArea.Height <= 0) return;
            b.Positions["Root"] = root with { Width = active.bagArea.Width, Height = active.bagArea.Height };
            b.WindowPosition = new Vector2(active.bagArea.X, active.bagArea.Y) - screens.GetOffset(id);
            return;
        }

#if NUE_UNIFIED
        foreach (var (widget, caption) in InventoryCaptions)
            b.Text[widget] = InventoryText(caption);
        if (Nue.Unified.CharacterInspector.Enabled)
        {
            active.Inspector.Use(subject.Id);
            const string button = "OpenBagButton";
            bool hasBag = subject.ItemGrid is { BagWidth: > 0, BagHeight: > 0 } grid &&
                grid.Items.Any(item => item.Section == "backpack_attach");
            bool bagOpen = hasBag && screens.IsOpen(id == "loot" ? "loot-bag" : "bag");
            b.Text[button] = InventoryText(bagOpen ? "CHARACTER INSPECTOR" : "OPEN BAG");
            if (hasBag)
            {
                b.Disabled.Remove(button);
                b.Actions[button] = button;
            }
            else
            {
                b.Disabled.Add(button);
                b.Actions.Remove(button);
            }
        }
        if (Nue.SearchCompare.SearchMod.Installed)
        {
            b.Disabled.Remove("NueClear");
            b.Actions["NueClear"]="nue-search-clear";
        }
        else
#endif
        {
            b.Hidden.Add("NueClear");
            b.Hidden.Add("NueSearch."+id);
        }
        var origin = inspection.Roots[0].Position.RelativeTo(new(0, 0, (int)Width.GetValue(player)!, (int)Height.GetValue(player)!), true);
        if (!paired && LinkedStockScreen(player) is null)
            b.WindowPosition = new Vector2(origin.X, origin.Y) - screens.GetOffset(id);
        // The native character fitter bottom-anchors the heading for its own template.
        var title = screens.Layout(id).Find("InventoryMainTitle")!;
        b.RelativePositions[title] = title.Position;
        b.Properties["NuePocketArea"] = new Dictionary<string, string> { ["NueBagScreen"] = id == "loot" ? "loot-bag" : "bag" };
        bool canShowAccessories = extraInventorySlots || subject.ItemGrid is { } accessoriesGrid &&
            accessoriesGrid.Items.Any(item => Accessories.Any(slot => slot.Section == item.Section));
        bool showAccessories = canShowAccessories && active.showAccessories;
        b.Properties["NueAccessoriesArea"] = new Dictionary<string, string>
        {
            ["NueCanShowAccessories"] = canShowAccessories ? "true" : "false",
            ["NueShowAccessories"] = showAccessories ? "true" : "false",
            ["NueShowExtraHat"] = !tallEyeSlot || subject.ItemGrid?.Items.Any(item => item.Section == "eyes_hats") == true
                ? "true" : "false"
        };
        if (showAccessories)
        {
            foreach (string limb in LimbSections) b.Hidden.Add(limb);
            b.Hidden.Add("NueArmTitle");
            b.Hidden.Add("NueLegTitle");
        }
    }

    private static readonly string[] LimbSections = ["left_arm_replace","right_arm_replace","left_leg_replace","right_leg_replace"];
    private static void IncludeLimbTargets(string screen, ref (string,string)[] __result)
    {
        if (screen is "inventory" or "loot") __result = [..__result, ..LimbSections.Select(n => (n,n))];
    }

    private static void DefaultBag(CharacterId id, HashSet<CharacterId> ____bagClosed, ref bool __result, object __instance)
    {
        if (__result || ____bagClosed.Contains(id) ||
            Owner.Invoke(__instance, ["inventory"]) is not CharacterSnapshot owner || owner.Id != id ||
            Screens.GetValue(InventoryPlayer.GetValue(__instance)) is not MyGuiScreenHost screens ||
            !screens.IsOpen("inventory")) return;
        __result = !owner.Animal || screens.IsOpen("trader") &&
            owner.ItemGrid is { BagWidth: > 0, BagHeight: > 0 };
    }

    private static void FitPocketGrid(List<UiControl> controls, InventoryView grid, object __instance)
    {
        if (controls.Find(c => c.Name == "NuePocketArea") is not {} anchor) return;
        int index = controls.FindIndex(c => c.Name == "main");
        if (index < 0 || grid.Width <= 0 || grid.Height <= 0) return;
        var slot = controls[index];
        var pocket = anchor.Bounds;
        if (controls.Find(c => c.Name == "NueTile-belt") is { } belt)
        {
            float left = SquareEquipmentTile(belt.Bounds).X;
            pocket = pocket with { X = left, Width = pocket.X + pocket.Width - left };
            int headingIndex = controls.FindIndex(c => c.Name == "InventoryMainTitle");
            if (headingIndex >= 0)
            {
                var heading = controls[headingIndex];
                controls[headingIndex] = heading with { Bounds = heading.Bounds with { X = left } };
            }
        }
        float side = Math.Min(CharacterInventoryCell(LayoutPlayer.GetValue(__instance)!),
            Math.Min(pocket.Width / grid.Width, pocket.Height / grid.Height));
        string bag = anchor.Properties.GetValueOrDefault("NueBagScreen", "bag");
        var view = bag == "loot-bag" ? other : own;
        view.inventoryCell = side;
        view.inventoryTitleHeight = controls.Find(c => c.Skin == "Kenshi_GenericWindowHeaderSkin")?.Bounds.Height ?? 0;
        controls[index] = WithCells(slot with { Bounds = pocket with {
            Width = side * grid.Width, Height = side * grid.Height }, Clip = pocket }, grid.Width, grid.Height);
        int arrangeIndex = controls.FindIndex(c => c.Name == "ArrangeButton");
        int inspectorIndex = controls.FindIndex(c => c.Name == "OpenBagButton");
        if (inspectorIndex >= 0)
        {
            var footer = controls[inspectorIndex];
            view.footerButtonHeight = footer.Bounds.Height;
            controls[inspectorIndex] = InventoryButtonStyle(footer, footer.Bounds);
            if (arrangeIndex >= 0)
            {
                var button = controls[arrangeIndex];
                var gridBounds = controls[index].Bounds;
                controls[arrangeIndex] = InventoryButtonStyle(button, button.Bounds with {
                    X = gridBounds.X + (gridBounds.Width - button.Bounds.Width) / 2,
                    Y = footer.Bounds.Y, Height = footer.Bounds.Height });
            }
        }

    }

    private static UiControl WithCells(UiControl slot, int cols, int rows) => slot with {
        Properties = new Dictionary<string,string>(slot.Properties) {
            ["TileSize"] = FormattableString.Invariant($"{slot.Bounds.Width / cols} {slot.Bounds.Height / rows}"),
            ["NueFittedGrid"] = "true" } };

    private static void FitBagCells(string id, List<UiControl> controls, object __instance)
    {
        if (id is not ("bag" or "loot-bag")) return;
        var player = LayoutPlayer.GetValue(__instance)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        var owner = Owner.Invoke(GetInventory.Invoke(player, null), [id]) as CharacterSnapshot;
        if (owner?.ItemGrid is not {BagWidth: >0, BagHeight: >0} grid) return;
        if (FitEmbeddedAnimalBag(id, controls, grid) || owner.Animal) return;
        int i = controls.FindIndex(c => c.Name == "backpack_content");
        if (i < 0) return;
        var slot = controls[i];
        string parent = id == "loot-bag" ? "loot" : "inventory";
        var view = id == "loot-bag" ? other : own;
        bool embedded = screens.IsOpen(parent) && screens.Layout(parent).Find("NuePocketArea") != null;
        if (embedded && view.inventoryCell > 0 && controls.Find(c => c.Type == "Window") is {} window)
        {
            var frame = window.Bounds;
            // Use the pocket grid's cell size, which is also the size used by small bags.
            // Fit oversized bags only when the full grid would otherwise be clipped.
            float side = FitBackpackCell(view.inventoryCell, grid, frame.Width * .9f, frame.Height * .8f);
            if (side <= 0) return;
            float width = side * grid.BagWidth;
            float height = side * grid.BagHeight;
            var bounds = new UiRect(frame.X + (frame.Width - width) / 2,
                frame.Y + frame.Height * .1f, width, height);
            slot = slot with { Bounds = bounds, Clip = bounds.Intersect(frame) };
            int arrangeIndex = controls.FindIndex(c => c.Name == "ArrangeButton");
            if (arrangeIndex >= 0)
            {
                var button = controls[arrangeIndex];
                float buttonHeight = view.footerButtonHeight > 0 ? view.footerButtonHeight : view.inventoryTitleHeight;
                if (buttonHeight <= 0) buttonHeight = Math.Min(button.Bounds.Height, frame.Height * .08f);
                var buttonBounds = button.Bounds with { X = frame.X + (frame.Width - button.Bounds.Width) / 2,
                    Y = Math.Min(bounds.Y + height + 4, frame.Y + frame.Height - buttonHeight), Height = buttonHeight };
                controls[arrangeIndex] = InventoryButtonStyle(button, buttonBounds) with { Clip = buttonBounds.Intersect(frame) };
            }
        }
        controls[i] = WithCells(slot, grid.BagWidth, grid.BagHeight);
        float titleHeight = screens.IsOpen(parent) && view.inventoryTitleHeight > 0
            ? view.inventoryTitleHeight : 38 * (float)AccessTools.PropertyGetter(Player, "UiScale").Invoke(player, null)!;
        ResizeBackpackTitle(controls, titleHeight, embedded);
    }

    private static float FitBackpackCell(float preferred, InventoryView grid, float width, float height) =>
        Math.Min(preferred, Math.Min(width / grid.BagWidth, height / grid.BagHeight));

    private static void ResizeBackpackTitle(List<UiControl> controls, float height, bool plainTitle)
    {
        int index = controls.FindIndex(c => c.Skin == "Kenshi_GenericWindowHeaderSkin");
        if (index < 0 || height <= 0 || controls.Find(c => c.Type == "Window") is not {} window) return;
        var header = controls[index];
        var frame = window.Bounds;
        var bounds = frame with { Height = Math.Min(height, frame.Height) };
        controls[index] = plainTitle
            ? header with { Bounds = bounds, Clip = bounds, Skin = "", Background = default }
            : header with { Bounds = bounds, Clip = bounds };
        var body = new UiRect(frame.X, frame.Y + bounds.Height, frame.Width, Math.Max(0, frame.Height - bounds.Height));
        for (int i = 0; i < controls.Count; i++)
        {
            var child = controls[i];
            if (child.Skin == "Kenshi_GenericWindowSkin")
                controls[i] = child with { Bounds = body, Clip = body };
            else if (child.Name == "Caption" || child.Name.EndsWith(".Caption", StringComparison.Ordinal) ||
                child.Properties.GetValueOrDefault("TemplatePart") == "Caption")
            {
                var style = new Dictionary<string, string>(child.Properties) { ["TextAlign"] = "Center VCenter" };
                controls[i] = child with { Bounds = bounds, Clip = bounds, Properties = style };
            }
        }
    }

    private static UiControl InventoryButtonStyle(UiControl button, UiRect bounds)
    {
        var style = new Dictionary<string, string>(button.Properties)
        {
            ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["TextAlign"] = "Center VCenter"
        };
        return button with { Bounds = bounds, Clip = bounds, Skin = "Kenshi_Button1Skin", Properties = style };
    }

    private static readonly FieldInfo RouterPlayer = GameType("Ui.ScreenRouter").GetFields(AccessTools.allDeclared).Single(f=>f.FieldType==Player);


    private static void ArrangeLimbGrids(List<UiControl> controls, UiRect root, CharacterSnapshot owner)
    {
        if (controls.Find(c => c.Name == "main") is not {} pocket ||
            owner.ItemGrid is not { Width: > 0, Height: > 0 } grid) return;
        float cellWidth = pocket.Bounds.Width / grid.Width;
        float cellHeight = pocket.Bounds.Height / grid.Height;
        for (int i = 0; i < LimbSections.Length; i++)
        {
            string section=LimbSections[i];
            int at=controls.FindIndex(c=>c.Name==section);
            if(at<0) continue;
            var native=controls[at];
            const int columns = 2;
            int rows = i < 2 ? 4 : 5;
            var rect = native.Bounds with { Y = pocket.Bounds.Y, Width = columns * cellWidth, Height = rows * cellHeight };
            if (i >= 2)
            {
                rect = rect with { Y = pocket.Bounds.Y + pocket.Bounds.Height - rect.Height };
                if (i == 2)
                {
                    int titleIndex = controls.FindIndex(c => c.Name == "NueLegTitle");
                    if (titleIndex >= 0)
                    {
                        var title = controls[titleIndex];
                        controls[titleIndex] = title with { Bounds = title.Bounds with {
                            Y = title.Bounds.Y + rect.Y - native.Bounds.Y } };
                    }
                }
            }
            var slot=WithCells(native with {Bounds=rect, Clip=rect.Intersect(root)},columns,rows);
            controls[at]=slot with {Properties=new Dictionary<string,string>(slot.Properties) {
                ["State"]=((owner.LimbBits >> (2*i)) & 3)==0 ? "disabled":"normal" }};
            foreach(var item in grid.Items.Where(v=>v.Section==section))
            {
                string name=$"inventory-item-{owner.Id}-{item.Index}";
                var parts=controls.Where(c=>c.Name==name || c.Name.StartsWith(name+"-",StringComparison.Ordinal)).ToList();
                if (parts.Count == 0) continue;
                foreach(var part in parts) controls.Remove(part);
                var footprint = new UiRect(rect.X + item.X * cellWidth, rect.Y + item.Y * cellHeight,
                    item.Width * cellWidth, item.Height * cellHeight);
                PlaceItem(controls,parts,name,footprint,item);
            }
        }
    }

    internal static Func<Vector4> ItemBackgroundColour { get; set; } = () => new(.25f, .21f, .16f, 1);

    private static void DrawInventoryFootprints(string id, List<UiControl> controls)
    {
        var fill = ItemBackgroundColour();
        if (fill.W <= 0) return;
        var rgb = new Vector3(fill.X, fill.Y, fill.Z);
        var edgeColour = new Vector4(Vector3.Lerp(rgb, Vector3.One, .14f), fill.W);
        var softColour = new Vector4(Vector3.Lerp(rgb, Vector3.One, .07f), fill.W);
        string section = id is "bag" or "loot-bag" ? "backpack_content" : "main";
        if (controls.Find(c => c.Name == section) is not {} slot) return;
        foreach (var hit in controls.ToArray())
        {
            if (!hit.Name.StartsWith("inventory-item-", StringComparison.Ordinal) ||
                !hit.Properties.TryGetValue("InventoryItem", out var item)) continue;
            var clip = hit.Bounds.Intersect(hit.Clip ?? slot.Bounds).Intersect(slot.Bounds);
            if (clip.Width <= 0 || clip.Height <= 0) continue;
            int index = controls.FindIndex(c => c.Name == hit.Name || c.Name.StartsWith(hit.Name + "-", StringComparison.Ordinal));
            var bounds = hit.Bounds;
            float edge = Math.Min(2, Math.Min(bounds.Width, bounds.Height) / 8);
            AddRing("edge", bounds, edge / 2, edgeColour);
            AddRing("soft", Inset(bounds, edge / 2), edge / 2, softColour);
            AddLayer("fill", Inset(bounds, edge), fill);

            void AddRing(string layer, UiRect rect, float width, Vector4 colour)
            {
                AddLayer(layer + "-top", rect with { Height = width }, colour);
                AddLayer(layer + "-bottom", rect with { Y = rect.Y + rect.Height - width, Height = width }, colour);
                var side = new UiRect(rect.X, rect.Y + width, width, rect.Height - 2 * width);
                AddLayer(layer + "-left", side, colour);
                AddLayer(layer + "-right", side with { X = rect.X + rect.Width - width }, colour);
            }

            void AddLayer(string layer, UiRect rect, Vector4 colour) =>
                controls.Insert(index++, new($"NueInventoryFootprint-{item}-{layer}", "Widget", rect,
                    "", "", "", true, new Dictionary<string, string>(),
                    colour, Pickable: false, Clip: clip));
        }

        static UiRect Inset(UiRect rect, float inset) =>
            new(rect.X + inset, rect.Y + inset, rect.Width - 2 * inset, rect.Height - 2 * inset);
    }

    private static void Controls(string id, List<UiControl> controls,object __instance)
    {
        active = id == "loot" ? other : own;
        // Native Meitou draws the fill itself, including quality borders and hover tint.
        if (id is "inventory" or "loot" or "bag" or "loot-bag")
        {
            var host = RouterPlayer.GetValue(__instance);
            if (host == null || AccessTools.Property(host.GetType(), "NativeMeitouHud")?.GetValue(host) is not true)
                DrawInventoryFootprints(id, controls);
        }
        if (id is not ("inventory" or "loot") || controls.Find(c => c.Name == "NuePreviewArea") is not {} preview ||
            controls.Find(c=>c.Type=="Window") is not {} window) return;
        var player = RouterPlayer.GetValue(__instance)!;
        if (Subject(player) is not {} owner) return;
#if NUE_UNIFIED
        var markedCells = CaptureMarkedCells(controls);
#endif
        var image = preview.Bounds;
        var root = window.Bounds;
        active.bagArea = controls.First(c => c.Name == "NueBagArea").Bounds;
        ArrangeLimbGrids(controls, root, owner);
        active.width = Math.Max(1,(int)image.Width);
        active.height = Math.Max(1,(int)image.Height);
        var backdrop = new Dictionary<string,string>();
        if (active.background < 2)
        {
            string name = Backgrounds[active.background] + ".png";
            string path = Path.Combine(folder, name);
#if NUE_UNIFIED
            path = Nue.Unified.UiThemes.Asset(name, path);
#endif
            backdrop["ImageTexture"] = Meitou.Game.Rendering.Ui.UiPainter.IconTexture(path);
        }
        // Keep the backdrop at its original proportions behind the shorter viewport.
        float backdropHeight = image.Height / .905f;
        var backdropBounds = image with { Y = image.Y - backdropHeight * .035f, Height = backdropHeight };
        controls.Add(new("NueBackdrop", backdrop.Count == 0 ? "Widget" : "ImageBox", backdropBounds,"","","",true,
            backdrop, backdrop.Count == 0 ? new Vector4(0,0,0,1) : default, Pickable:false, Clip:image));
        if (active.publishedSubject == owner.Id && Painter.GetValue(player) is UiPainter painter &&
            ReferenceEquals(active.publishedPainter,painter) && painter.HasTexture(TextureName))
        {
            var avatarStyle = new Dictionary<string, string> { ["ImageTexture"] = TextureName, ["ImageFlipV"] = "true" };
            controls.Add(new("NueAvatar","ImageBox",image,"","","",true,avatarStyle,default,Pickable:true,Clip:root));
            AddAvatarRotationButtons(controls, image);
        }
        ArrangeEquipment(controls,root,owner,player);
        ArrangeAccessoryItems(controls, owner);
        AddAvatarReadouts(controls, player, owner);
#if NUE_UNIFIED
        PlaceMarkers(controls, player, markedCells);
        if (Nue.Unified.CharacterInspector.Enabled)
        {
            var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
            active.Inspector.Use(owner.Id);
            if (!screens.IsOpen(id == "loot" ? "loot-bag" : "bag"))
            {
                var hit = screens.HitTest((Vector2)Nue.Unified.CharacterInspector.Mouse.GetValue(player)!);
                Nue.Unified.CharacterInspector.Draw(controls, player, owner, active.bagArea, active.Inspector,
                    hit is {} target && target.Screen == id ? target.Control.Action : null);
            }
        }
#endif
        void Menu(string anchor, string action, string[] options, int selected, bool open)
        {
            var bounds = controls.First(c => c.Name == anchor).Bounds;
            var style = new Dictionary<string,string> { ["TextAlign"] = anchor == "NueBackdropMenu" ? "Right VCenter" : "Left VCenter" };
            void Button(int index, string label, float y) => controls.Add(new(anchor+index,"Button",bounds with { Y=y },
                label,action+index,"Kenshi_Button1",true,style,default,Pickable:true,Clip:root));
            Button(-1,InventoryText(options[selected])+"  ▾",bounds.Y);
            if (open) for(int i=0;i<options.Length;i++) Button(i,InventoryText(options[i]),bounds.Y+(i+1)*bounds.Height);
        }
        Menu("NuePoseMenu","nue-avatar:",Labels,active.choice,active.expanded);
        Menu("NueBackdropMenu","nue-background:",Backgrounds,active.background,active.backgroundsOpen);
        DrawPrimaryStack(controls, player);
    }

    private static void AddAvatarRotationButtons(List<UiControl> controls, UiRect viewport)
    {
        float size = Math.Min(viewport.Width * .10f, viewport.Height * .09f);
        if (size <= 0) return;
        float inset = size * .20f;
        float bottom = viewport.Y + viewport.Height - inset - size;
        const string atlas = "nue_build_commands.png";
        string path = Path.Combine(folder, "gui", "gfx", "Skimsands", atlas);
#if NUE_UNIFIED
        path = Nue.Unified.UiThemes.Asset(atlas, path);
#endif
        string texture = UiPainter.IconTexture(path);
        Add("left", "Rotate avatar left", viewport.X + inset, mirror: false);
        Add("right", "Rotate avatar right", viewport.X + viewport.Width - inset - size, mirror: true);

        void Add(string direction, string tooltip, float x, bool mirror)
        {
            var bounds = new UiRect(x, bottom, size, size);
            string key = "NueAvatarRotate-" + direction;
            controls.Add(new(key, "Button", bounds, "", "nue-rotate:" + direction,
                "Kenshi_Button1Skin", true, new Dictionary<string, string>
                {
                    ["tooltip_type"] = "0",
                    ["tooltip_text"] = InventoryText(tooltip)
                }, default, Pickable: true, Clip: viewport));
            float iconInset = size * .23f;
            var icon = new UiRect(x + iconInset, bottom + iconInset, size - 2 * iconInset, size - 2 * iconInset);
            var style = new Dictionary<string, string>
            {
                ["ImageTexture"] = texture,
                ["ImageRect"] = mirror ? "210 2 64 64" : "68 2 64 64"
            };
            controls.Add(new(key + "Icon", "ImageBox", icon, "", "", "", true,
                style, default, Pickable: false, Clip: viewport));
        }
    }

    private static readonly MethodInfo Raise=AccessTools.Method(typeof(MyGuiScreenHost),"Raise");
    private static void KeepBagAbove(MyGuiScreenHost __instance,string id)
    {
        var bag = id == "loot" ? "loot-bag" : "bag";
        if (id is not ("inventory" or "loot") || !__instance.IsOpen(bag)) return;
        var layout = __instance.Layout(id);
        if (layout.Find("NuePreviewArea") != null || layout.Find("MainSectionName") != null)
            Raise.Invoke(__instance,[bag]);
    }

    private static bool OverAvatar(MyGuiScreenHost host, Vector2 p)
    {
        if (host.HitTest(p) is not { Control.Name: "NueAvatar" } hit) return false;
        active = hit.Screen == "loot" ? other : own;
        return true;
    }
    private static void StartDrag(object __instance, MouseButton button, Vector2 p)
    {
        if (button != MouseButton.Left) return;
        dragHost = null;
        if (Screens.GetValue(__instance) is not MyGuiScreenHost host || !OverAvatar(host, p)) return;
        dragged = active;
        dragHost = host;
        lastDragX = p.X;
    }

    private static void Rotate(object __instance, Vector2 p)
    {
        if (dragHost == null || !ReferenceEquals(dragHost, Screens.GetValue(__instance))) return;
        dragged.yaw = MathF.IEEERemainder(dragged.yaw - (p.X - lastDragX) * MathF.Tau / dragged.width, MathF.Tau);
        lastDragX = p.X;
    }

    private static void EndDrag(MouseButton button)
    {
        if (button == MouseButton.Left) dragHost = null;
    }

    private static void Zoom(MyGuiScreenHost __instance, Vector2 p, float steps)
    {
        if (!OverAvatar(__instance, p)) return;
        active.zoom = Math.Clamp(active.zoom * MathF.Pow(.87f, steps), .9f, 2f);
    }

    private static void Click(MyGuiEvent e)
    {
        active = e.Screen == "loot" ? other : own;
        if (e.Screen is ("inventory" or "loot") && e.Action is ("nue-rotate:left" or "nue-rotate:right"))
        {
            float step = MathF.PI / 12;
            active.yaw = MathF.IEEERemainder(active.yaw + (e.Action == "nue-rotate:left" ? -step : step), MathF.Tau);
            return;
        }
        if (e.Screen is ("inventory" or "loot") && e.Action == "nue-toggle-accessories")
        {
            active.showAccessories = !active.showAccessories;
            return;
        }
        if (e.Screen is ("inventory" or "loot") && e.Action == ToggleVitals)
        {
            active.showHealthOverride = !AvatarShowsHealth(active);
            return;
        }
        if (e.Screen is ("loot" or "loot-bag") && e.Widget == "ArrangeButton" && ui != null &&
            Owner.Invoke(GetInventory.Invoke(ui,null), ["loot"]) is CharacterSnapshot { IsPlayer:true } member)
        {
            if (AccessTools.Property(Player, "Session").GetValue(ui) is not Meitou.Game.Host.WorldSession session) return;
            AccessTools.Method(Player,"Say").Invoke(ui,[new ArrangeInventory(member.Id,e.Screen=="loot-bag") {Tick=session.World.Tick}]);
            return;
        }
        if(e.Screen is ("inventory" or "loot") && e.Action is "nue-rack:back" or "nue-rack:hip")
        {
            var section=e.Action[9..];
            active.openRack=active.openRack==section ? null : section;
            return;
        }
        if(e.Screen is ("inventory" or "loot") && e.Action.StartsWith("nue-background:") && int.TryParse(e.Action[15..],out int bg))
        {
            active.expanded = false;
            if(bg == -1) active.backgroundsOpen = !active.backgroundsOpen;
            else if ((uint)bg < Backgrounds.Length) { active.background = bg; active.backgroundsOpen = false; }
            return;
        }
        if(e.Screen is not ("inventory" or "loot") || !e.Action.StartsWith("nue-avatar:") || !int.TryParse(e.Action[11..],out int index)) return;
        active.backgroundsOpen = false;
        if(index==-1) active.expanded=!active.expanded;
        else if((uint)index<Labels.Length) { active.choice=index; active.expanded=false; active.Clock.Restart(); }
    }

#if NUE_UNIFIED
    private static bool InspectorAction(MyGuiEvent e)
    {
        const string prefix = Nue.Unified.CharacterInspector.ActionPrefix;
        if (e.Screen is not ("inventory" or "loot") || !e.Action.StartsWith(prefix, StringComparison.Ordinal))
            return true;
        var view = (e.Screen == "loot" ? other : own).Inspector;
        view.Act(e.Action[prefix.Length..]);
        return false;
    }
#endif

    private static void Prepare(object __instance, CharacterDrawList list)
    {
        var host = CharacterFeedHost?.GetValue(__instance) ?? __instance;
        ui=PlayerField.GetValue(host);
        var nextRenderer = GetRenderer.Invoke(host,null);
        if (!ReferenceEquals(renderer,nextRenderer))
        {
            own.publishedPainter = other.publishedPainter = null;
            own.request = other.request = null;
        }
        renderer = nextRenderer;
        if(renderer==null || ui==null) return;
        active = other;
        PrepareSubject(host,list);
        if (Equals(Stage.GetValue(renderer),other.request)) Stage.SetValue(renderer,null);
        active = own;
        PrepareSubject(host,list);
    }

    private static void PrepareSubject(object __instance, CharacterDrawList list)
    {
        if(Stage.GetValue(renderer) is EditorStageRequest prior && prior==active.request) Stage.SetValue(renderer,null);
        active.request=null;
        var screens=(MyGuiScreenHost)Screens.GetValue(ui)!;
        if(!screens.IsOpen("inventory") || screens.IsOpen("editor") || Stage.GetValue(renderer)!=null ||
           Subject(ui!) is not CharacterSnapshot { Animal: false, Appearance: {} look } c)
        {
            active.publishedPainter=null;
            ClearPrimaryStack(active);
            if (dragged == active) dragHost=null; active.subject=CharacterId.None; active.openRack=null; active.expanded=active.backgroundsOpen=false; active.choice=0; return;
        }
        if(active.subject!=c.Id) { active.publishedPainter=null; active.framePoints=null; active.idleRig=null; active.idleStances=[]; active.idleBreathing=false; active.idleFootHeight=null; active.subject=c.Id; active.openRack=null; ClearPrimaryStack(active); active.yaw=.12f; active.zoom=1f; dragHost=null; active.choice=0; active.expanded=active.backgroundsOpen=false; active.Clock.Restart(); }
        float t=(float)active.Clock.Elapsed.TotalSeconds;
        var bar = Bar.Invoke(Editor.GetValue(__instance), null);
        CharacterPose StandingPose(string name) =>
            new(name, (float)ClipTime.Invoke(bar, [name, t])!, 1);
        IReadOnlyList<CharacterPose> poses = active.choice switch {
            0 => IdlePoses(__instance, bar, look.Body?.IdleStance, t),
            2 => [new("sitting idle",t*.55f,1)],
            3 => [new("sleeponfloor",t*.1f,1)],
            _ => [StandingPose(look.Body?.IdleStance ?? "idle_stand_relax")] };
        bool drawn = false, backDrawn = false;
        var library = Library.GetValue(__instance) as AnimationLibrary;
        if (active.choice == 1 && library is {} lib)
        {
            var preferred = c.BackDrawn ? WeaponShown.BackDrawn : WeaponShown.Drawn;
            var weapon = look.Parts.FirstOrDefault(p => p.Shown == preferred)
                ?? look.Parts.FirstOrDefault(p => p.Shown is WeaponShown.Drawn or WeaponShown.BackDrawn);
            var weaponData = weapon is null ? null : WeaponData.From(weapon.Record);
            var hand = weaponData is null ? HandHold.Empty : HandHold.OfCategory(weaponData.AnimationCategory);
            bool breatheInGuard = (WeaponCategory?)weaponData?.SkillCategory is WeaponCategory.Katanas or WeaponCategory.Polearms ||
                (WeaponCategory?)weaponData?.AnimationCategory is WeaponCategory.Katanas or WeaponCategory.Polearms;
            var layers = CombatLayers(lib, hand);
            if (layers.Count > 0)
            {
                var combat = new CharacterPose[layers.Count];
                for (int i = 0; i < combat.Length; i++)
                {
                    var (index, weight) = layers[i];
                    var clip = lib.Definitions[index];
                    // A movement-driven layer holds its standing phase at zero speed.
                    float time = clip.MoveSpeed == 0 ? (float)ClipTime.Invoke(bar, [clip.Name, t])! :
                        clip.Synchs ? (clip.SynchOffset - MathF.Floor(clip.SynchOffset)) * ClipLength(__instance, clip.Clip) : 0;
                    combat[i] = new CharacterPose(clip.Name, time, weight);
                }
                poses = breatheInGuard ? WithAvatarBreathing(__instance, combat, t) : combat;
                drawn = weapon != null;
                backDrawn = weapon?.Shown == WeaponShown.BackDrawn;
            }
        }
        long key=long.MinValue+((long)(uint)c.Id.Slot<<32)+(uint)c.Id.Generation;
        list.Items.Add(new CharacterInstance(key,look,c.Position,0,poses) { Hidden=true, FullRateAnimation=true,
            Scale=c.Scale,Build=c.Build,WeaponDrawn=drawn,BackDrawn=backDrawn,UnitMovement=active.choice==3 });
        float distance=active.choice==3 ? 78 : 54*Math.Max(1,c.Scale);
        active.request=new(key,active.width,active.height,active.yaw,active.choice==3?.87f:.09f,distance*active.zoom,false,.66f,0);
        Stage.SetValue(renderer,active.request);
    }

    private static readonly FieldInfo Lengths = AccessTools.Field(Host, "AnimationLengths");

    private static float ClipLength(object host, string clip) =>
        (Lengths.GetValue(host) as AnimationLengths)?.Of(clip) ?? 1;

    private static IReadOnlyList<CharacterPose> IdlePoses(object host, object? bar, string? preferred, float seconds)
    {
        const float hold = 17.5f, blend = 1.15f;
        var stances = active.idleStances;
        string fallback = string.IsNullOrWhiteSpace(preferred) ||
            preferred.Contains("timid", StringComparison.OrdinalIgnoreCase) ||
            preferred.Contains("stiff", StringComparison.OrdinalIgnoreCase)
            ? "idle_stand_relax" : preferred;
        var layers = new List<CharacterPose>(3);
        if (stances.Length == 0)
        {
            layers.Add(new(fallback, (float)ClipTime.Invoke(bar, [fallback, seconds])!, 1));
        }
        else
        {
            // Keep stance samples fixed and the blend order stable across the cycle boundary.
            float cycle = Math.Max(0, seconds - blend / 2);
            int start = Math.Max(0, Array.IndexOf(stances, fallback));
            int current = ((int)(cycle / hold) + start) % stances.Length;
            int next = (current + 1) % stances.Length;
            float mix = stances.Length > 1 ? Math.Clamp((cycle % hold - (hold - blend)) / blend, 0, 1) : 0;
            mix = mix * mix * (3 - 2 * mix);
            for (int i = 0; i < stances.Length; i++)
            {
                float weight = i == current ? 1 - mix : i == next ? mix : 0;
                if (weight > 0) layers.Add(new(stances[i], 0, weight));
            }
        }
        const string breath = "breathing noarms";
        if (active.idleBreathing && (Lengths.GetValue(host) as AnimationLengths)?.Of(breath) is float duration && duration > 0)
        {
            // Ease through the ends of the breathing clip without jumping from the last sample to the first.
            float phase = (seconds * .12f) % 1;
            float sample = (.5f - .5f * MathF.Cos(phase * MathF.Tau)) * duration;
            layers.Add(new(breath, Math.Min(sample, MathF.BitDecrement(duration)), .22f));
        }
        return layers;
    }

    private static IReadOnlyList<CharacterPose> WithAvatarBreathing(object host,
        IReadOnlyList<CharacterPose> poses, float seconds)
    {
        // This is a skeleton clip, so it need not have an animation-library entry.
        const string clip = "breathing noarms";
        if (Lengths.GetValue(host) is not AnimationLengths lengths || !lengths.Has(clip)) return poses;
        float duration = lengths.Of(clip);
        if (duration <= 0) return poses;
        return [.. poses, new CharacterPose(clip, seconds * .4f % duration, .5f)];
    }

    private static List<(int Index, float Weight)> CombatLayers(AnimationLibrary library, HandHold hand)
    {
        var stance = new AnimationStance { Combat = true, Right = hand };
        List<(int Index, float Weight)> layers = [];
        int guard = library.CombatGuard(stance, 0);
        if (guard < 0) return layers;
        if (library.Definitions[guard].Area != AnimationArea.All)
            library.Movement(AnimationArea.Lower, 0, stance, layers);
        layers.Add((guard, 1));
        return layers;
    }

    private static void Paint(object __instance)
    {
        active = own;
        PaintSubject(__instance);
        if (other.request == null || !ReferenceEquals(renderer,__instance) || Stage.GetValue(renderer)!=null) return;
        active = other;
        SwapTargets(__instance);
        try { Stage.SetValue(renderer,other.request); PaintSubject(__instance); }
        finally { SwapTargets(__instance); active = own; }
    }

    private static void PaintSubject(object __instance)
    {
        if(active.request==null || !ReferenceEquals(renderer,__instance) || !Equals(Stage.GetValue(renderer),active.request)) return;
        float clearColour = PreviewStudio.Background;
        try {
            PreviewStudio.Background = -1;
            Draw.Invoke(renderer,null);
            Resolve.Invoke(renderer,null);
            active.publishedPainter = null;
            if (StageView.GetValue(renderer) != null && Picture.GetValue(renderer) is ValueTuple<GpuTexture,SampledTexture> image &&
                Painter.GetValue(ui) is UiPainter painter)
            {
                painter.SetTexture(TextureName,image.Item1,image.Item2);
                active.publishedSubject = active.subject;
                active.publishedPainter = painter;
            }
        } finally { PreviewStudio.Background = clearColour; Stage.SetValue(renderer,null); active.request=null; }
    }
}
