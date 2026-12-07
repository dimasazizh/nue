using Meitou.Game.Ui;
using HarmonyLib;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private static readonly System.Reflection.MethodInfo BindVendorGeometry =
        AccessTools.Method(GameType("Ui.TradeWindows"), "BindTraderGeometry");
    private static readonly System.Reflection.MethodInfo GetProduction = AccessTools.PropertyGetter(Player, "Production"),
        GetLinkedMachine = AccessTools.Method(GameType("Ui.ProductionWindows"), "LinkedScreen");
    private static readonly System.Reflection.FieldInfo TradePlayer =
        AccessTools.Field(GameType("Ui.TradeWindows"), "<player>P");
    private static readonly System.Reflection.MethodInfo SelectedForLoot =
        AccessTools.Method(GameType("PlayerInterface"), "Selected");
    private const string StockScroll = "scrollview_backpack_content";
    private const string TradeArrangeSize = "NueTradeArrangeSize";
    private const string StockGrid = "backpack_content";
    private sealed record VendorViewport(float HeaderHeight);
    private static readonly ConditionalWeakTable<UiBindings, VendorViewport> VendorViewports = new();
    private static readonly System.Reflection.MethodInfo BindFaithfulScreen =
        AccessTools.Method(GameType("Ui.ScreenRouter"), "BindFaithfulScreen");
    [ThreadStatic] private static bool measuringLinkedStorage;

    private static bool IsStockWindow(string id) => id is "trader" or "storage" or "storage-own";

    private static void BindTradeChrome(string id, object __instance, UiBindings __result)
    {
        if (id == "inventory")
        {
            if (!measuringLinkedStorage) DockLinkedStorageInventory(__instance, __result);
            return;
        }
        var player = RouterPlayer.GetValue(__instance)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        bool linked = id is "storage" or "building" or "bench" && screens.IsOpen("inventory") &&
            LinkedStockScreen(player) == id;
        if ((!IsStockWindow(id) && !linked) || !__result.Positions.TryGetValue("Root", out var stock) ||
            stock.Width <= 0 || stock.Height <= 0) return;
        if (linked || id is "storage" or "storage-own")
            __result.FitWindowToViewport = true;
        if (!screens.IsRegistered("inventory")) return;
        var layout = screens.Layout(id);
        var reference = (UiBindings)BindFaithfulScreen.Invoke(__instance, ["inventory"])!;
        if (!reference.Positions.TryGetValue("Root", out var inventoryRoot) ||
            inventoryRoot.Width <= 0 || inventoryRoot.Height <= 0) return;

        if (linked)
        {
            var (width, height, gap, _, _) = TradeDimensions(player);
            stock = stock with { Width = Math.Min(stock.Width, LinkedStorageWidth(width, gap, inventoryRoot.Width)) };
            __result.Positions["Root"] = stock;
            float top = StorageTradeTop(height, stock, inventoryRoot);
            float inventoryWidth = LinkedInventoryWidth(width, gap, stock.Width, inventoryRoot.Width);
            float left = StorageTradeLeft(width, gap, inventoryWidth, stock.Width);
            __result.WindowPosition = new Vector2(left + inventoryWidth + gap, top) - screens.GetOffset(id);
        }

        var header = layout.Roots[0].Children.FirstOrDefault(w => w.Skin == "Kenshi_GenericWindowHeaderSkin");
        var inventory = screens.Layout("inventory");
        var inventoryHeader = inventory.Roots[0].Children.FirstOrDefault(w => w.Skin == "Kenshi_GenericWindowHeaderSkin");
        if (header is null || inventoryHeader is null) return;
        var referenceHeader = BoundWithin(reference, inventoryHeader, inventoryRoot);
        if (referenceHeader.Height <= 0 || referenceHeader.Width <= 0) return;
        float titleHeight = referenceHeader.Height / stock.Height;
        var stockHeader = new UiRect(0, 0, stock.Width, referenceHeader.Height);
        __result.RelativePositions[header] = new(0, 0, 1, titleHeight);
        var body = layout.Roots[0].Children.FirstOrDefault(w => w.Skin == "Kenshi_GenericWindowSkin");
        if (body is not null && !(id == "trader" && body.Name == "Content"))
            __result.RelativePositions[body] = new(0, titleHeight, 1, Math.Max(0, 1 - titleHeight));
        if (VendorViewports.TryGetValue(__result, out var viewport))
            VendorViewports.AddOrUpdate(__result, viewport with { HeaderHeight = referenceHeader.Height });

        float captionRight = 1;
        foreach (var button in header.Children.Where(w => w.Type == "Button"))
        {
            var inventoryButton = inventoryHeader.Children.FirstOrDefault(w => w.Type == "Button" && w.Skin == button.Skin);
            if (inventoryButton is null) continue;
            var rect = BoundWithin(reference, inventoryButton, referenceHeader);
            float right = referenceHeader.X + referenceHeader.Width - rect.X;
            captionRight = Math.Min(captionRight, Math.Max(0, 1 - (right + 2) / stockHeader.Width));
            __result.RelativePositions[button] = new(1 - right / stockHeader.Width,
                (rect.Y - referenceHeader.Y) / stockHeader.Height, rect.Width / stockHeader.Width, rect.Height / stockHeader.Height);
        }
        var caption = header.Children.FirstOrDefault(w => w.Name == "Caption");
        var inventoryCaption = inventoryHeader.Children.FirstOrDefault(w => w.Name == "Caption");
        if (caption is not null && inventoryCaption is not null)
        {
            var rect = BoundWithin(reference, inventoryCaption, referenceHeader);
            float x = (rect.X - referenceHeader.X) / stockHeader.Width;
            __result.RelativePositions[caption] = new(x, (rect.Y - referenceHeader.Y) / stockHeader.Height,
                Math.Max(0, captionRight - x), rect.Height / stockHeader.Height);
        }

        if (layout.Find("ArrangeButton") is not null && inventory.Find("ArrangeButton") is {} inventoryArrange)
        {
            var rect = BoundWithin(reference, inventoryArrange, inventoryRoot);
            var properties = __result.Properties.GetValueOrDefault("ArrangeButton") ?? new Dictionary<string, string>();
            __result.Properties["ArrangeButton"] = new Dictionary<string, string>(properties)
                { [TradeArrangeSize] = FormattableString.Invariant($"{rect.Width} {rect.Height}") };
        }
    }

    private static void DockLinkedStorageInventory(object router, UiBindings inventory)
    {
        if (!inventory.Positions.TryGetValue("Root", out var root)) return;
        var player = RouterPlayer.GetValue(router)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        if (LinkedStockScreen(player) is not { } id || !screens.IsOpen(id)) return;

        UiBindings storage;
        measuringLinkedStorage = true;
        try
        {
            storage = (UiBindings)BindFaithfulScreen.Invoke(router, [id])!;
        }
        finally
        {
            measuringLinkedStorage = false;
        }
        if (!storage.Positions.TryGetValue("Root", out var stock) || stock.Width <= 0 || stock.Height <= 0) return;

        var (width, height, gap, _, _) = TradeDimensions(player);
        root = root with { Width = LinkedInventoryWidth(width, gap, stock.Width, root.Width) };
        inventory.Positions["Root"] = root;
        float x = StorageTradeLeft(width, gap, root.Width, stock.Width);
        inventory.WindowPosition = new Vector2(x, StorageTradeTop(height, stock, root)) - screens.GetOffset("inventory");
    }

    private static float LinkedStorageWidth(float width, float gap, float inventoryWidth) =>
        Math.Max(1, Math.Min(width - 24, width - gap - Math.Min(inventoryWidth, width / 2)));

    private static float LinkedInventoryWidth(float width, float gap, float storageWidth, float inventoryWidth) =>
        Math.Min(inventoryWidth, Math.Max(1, width - storageWidth - gap));

    private static float StorageTradeLeft(float width, float gap, float inventoryWidth, float storageWidth) =>
        Math.Max(0, (width - inventoryWidth - gap - storageWidth) / 2);

    private static float StorageTradeTop(float height, UiRect storage, UiRect inventory) =>
        Math.Max(0, (height - Math.Max(Math.Min(storage.Height, height - 24), inventory.Height)) / 2);

    private static UiRect BoundWithin(UiBindings bindings, MyGuiWidget widget, UiRect parent)
    {
        if (bindings.RelativePositions.TryGetValue(widget, out var relative))
            return relative.RelativeTo(parent, true);
        if (widget.RealPosition)
            return widget.Position.RelativeTo(parent, true);
        float scale = bindings.TemplateScale;
        var rect = widget.Position;
        return new(parent.X + rect.X * scale, parent.Y + rect.Y * scale, rect.Width * scale, rect.Height * scale);
    }

    private static void FitTradeArrangeButton(string id, List<UiControl> controls)
    {
        if (!IsStockWindow(id) || controls.Find(c => c.Type == "Window") is not {} window) return;
        int index = controls.FindIndex(c => c.Name == "ArrangeButton");
        if (index < 0) return;
        var button = controls[index];
        if (!button.Properties.TryGetValue(TradeArrangeSize, out string? size) ||
            ReadDimensions(size, 2) is not {} dimensions) return;
        float width = Math.Min(dimensions[0], window.Bounds.Width);
        var bounds = button.Bounds with
        {
            X = Math.Clamp(button.Bounds.X + (button.Bounds.Width - width) / 2,
                window.Bounds.X, window.Bounds.X + window.Bounds.Width - width),
            Y = button.Bounds.Y + button.Bounds.Height - dimensions[1],
            Width = width, Height = dimensions[1]
        };
        if (id == "trader" && controls.Find(c => c.Name == StockScroll) is {} stock)
        {
            float footerTop = stock.Bounds.Y + stock.Bounds.Height;
            float footerHeight = window.Bounds.Y + window.Bounds.Height - footerTop;
            bounds = bounds with
            {
                X = stock.Bounds.X + (stock.Bounds.Width - width) / 2,
                Y = footerTop + Math.Max(0, (footerHeight - bounds.Height) / 2)
            };
        }
        controls[index] = button with { Bounds = bounds, Clip = bounds.Intersect(window.Bounds) };
    }
    internal static string? LinkedStockScreen(object player) =>
        GetLinkedMachine.Invoke(GetProduction.Invoke(player, null), null) is string id &&
        id is "storage" or "building" or "bench" ? id : null;

    private static void EndTradeOnPartnerSelection(object __instance, ref bool ____lootLinked)
    {
        var player = TradePlayer.GetValue(__instance)!;
        if (Screens.GetValue(player) is not MyGuiScreenHost screens || !screens.IsOpen("loot")) return;
        if (Owner.Invoke(GetInventory.Invoke(player, null), ["loot"]) is not CharacterSnapshot { IsPlayer: true } partner ||
            SelectedForLoot.Invoke(player, null) is not IReadOnlyList<CharacterSnapshot> selected ||
            selected.FirstOrDefault()?.Id != partner.Id) return;

        // Let native loot synchronization close the simulated container without closing the active inventory.
        ____lootLinked = false;
        if (screens.IsOpen("loot-bag")) screens.Close("loot-bag");
        screens.Close("loot");
        screens.SetOffset("inventory", Vector2.Zero);
    }

    private static bool DockTrade(string id, UiBindings bindings, object layout, UiRect root)
    {
        if (id is not ("inventory" or "loot" or "trader" or "bag" or "loot-bag")) return false;
        var player = LayoutPlayer.GetValue(layout)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        if (!screens.IsOpen("inventory")) return false;
        bool merchant = screens.IsOpen("trader");
        var target = screens.IsOpen("loot")
            ? Owner.Invoke(GetInventory.Invoke(player, null), ["loot"]) as CharacterSnapshot
            : null;
        if (!merchant && target == null) return false;

        var (width, height, gap, half, panelHeight) = TradeDimensions(player);
        if (merchant)
            return DockVendorTrade(id, bindings, player, screens, width, height, gap, half, panelHeight);
        if (target is { Animal: true })
            return DockAnimalTrade(id, bindings, root, player, screens, target, width, height, gap, half, panelHeight);

        bool partner = id is "loot" or "loot-bag";
        bool bag = id is "bag" or "loot-bag";
        bindings.Positions["Root"] = root with {Width = half, Height = panelHeight};
        bindings.WindowPosition = new Vector2(partner ? half + 2 * gap : gap, (height-panelHeight)/2) - screens.GetOffset(id);
        if (bag) bindings.Positions["Root"] = root; // DockInventory fits the native bag into its owner's bag area.
        return true;
    }

    private static bool DockVendorTrade(string id, UiBindings bindings, object player, MyGuiScreenHost screens,
        int width, int height, float gap, float playerWidth, float playerHeight)
    {
        if (id is not ("inventory" or "trader" or "bag")) return false;
        var animal = Owner.Invoke(GetInventory.Invoke(player, null), ["inventory"]) is CharacterSnapshot { Animal: true } pet
            ? pet : null;
        if (id == "bag" && animal is null) return true; // DockInventory fits the humanoid bag.

        var vendor = bindings;
        if (id != "trader")
        {
            // Both panels need the same native vendor dimensions, regardless of binding order.
            vendor = new UiBindings();
            var trade = AccessTools.PropertyGetter(Player, "TradeWindows").Invoke(player, null);
            BindVendorGeometry.Invoke(trade, [vendor]);
        }

        var layout = screens.Layout("trader");
        if (!vendor.Positions.TryGetValue("Root", out var native) || native.Width <= 0 || native.Height <= 0 ||
            layout.Find("Content") is null || layout.Find(StockScroll) is null) return false;

        var cell = animal is null ? default : new Vector2(CharacterInventoryCell(player));
        float inventoryWidth = animal is null ? playerWidth : AnimalPanelWidth(player, animal, cell, width, gap);
        float vendorWidth = Math.Min(native.Width, Math.Max(Math.Min(native.Width, width * .25f), width - inventoryWidth - 3 * gap));
        float start = Math.Max(gap, TradeStart(width, inventoryWidth, gap, vendorWidth));
        float top = Math.Max(0, (height - playerHeight) / 2);

        if (animal is not null && id is ("inventory" or "bag"))
            return BindAnimalPanel(id, "inventory", "bag", bindings, bindings.Positions["Root"], screens,
                animal, cell, width, height, playerWidth, new(start, top, inventoryWidth, playerHeight));

        if (id == "inventory")
        {
            bindings.Positions["Root"] = bindings.Positions["Root"] with { Width = playerWidth, Height = playerHeight };
            bindings.WindowPosition = new Vector2(start, top) - screens.GetOffset(id);
            return true;
        }

        bindings.Positions["Root"] = native with { Width = vendorWidth, Height = playerHeight };
        bindings.WindowPosition = new Vector2(start + inventoryWidth + gap, top) - screens.GetOffset(id);
        VendorViewports.AddOrUpdate(bindings, new(38 * bindings.TemplateScale));
        return true;
    }

    private static void PlaceVendorViewport(UiBindings b)
    {
        if (!VendorViewports.TryGetValue(b, out var metrics) || !b.Positions.TryGetValue("Root", out var root)) return;
        float scale = b.TemplateScale;
        float bodyHeight = root.Height - metrics.HeaderHeight;
        if (bodyHeight <= 0 || root.Width <= 0) return;
        float inset = Math.Min(10 * scale, root.Width * .05f);
        float moneyHeight = Math.Min(28 * scale, bodyHeight * .12f);
        float footer = Math.Min(56 * scale, bodyHeight * .20f);
        float viewTop = moneyHeight + 2 * inset;
        // Named, absolute positions take precedence over the template's own client geometry.
        var content = new UiRect(root.X, root.Y + metrics.HeaderHeight, root.Width, bodyHeight);
        b.Positions["Content"] = content;
        var viewport = new UiRect(content.X + inset, content.Y + viewTop, content.Width - 2 * inset,
            Math.Max(1, content.Height - viewTop - footer));
        b.Positions[StockScroll] = viewport;
        // The stock slot is visited before the scroll view. Size its backing panel before
        // native arrangement uses its clip to build the scrollable stock canvas.
        b.Positions[StockGrid] = viewport;
    }

    private static void PrepareVendorScrollView(UiBindings b, MyGuiWidget w, ref UiRect childClip)
    {
        if (w.Name != StockScroll || !VendorViewports.TryGetValue(b, out _) ||
            !b.Positions.TryGetValue(StockScroll, out var bounds) ||
            !b.Positions.TryGetValue("Root", out var root) || bounds.Width <= 0 || bounds.Height <= 0) return;
        childClip = bounds.Intersect(root);
        var client = ScrollPart(w, "Client");
        if (client is null) return;
        var vertical = ScrollPart(w, "VScroll");
        var horizontal = ScrollPart(w, "HScroll");
        float scale = b.TemplateScale;
        float barWidth = (vertical?.Position.Width ?? 0) * scale;
        float barHeight = (horizontal?.Position.Height ?? 0) * scale;
        float x = Math.Min(client.Position.X * scale, bounds.Width / 4);
        float y = Math.Min(client.Position.Y * scale, bounds.Height / 4);
        float width = Math.Max(1, bounds.Width - 2 * x - barWidth);
        float height = Math.Max(1, bounds.Height - 2 * y - barHeight);

        // The renderer computes the canvas clip and scroll range from the Client control.
        SetPart(client, x, y, width, height);
        if (vertical is not null) SetPart(vertical, x + width, y, barWidth, height);
        if (horizontal is not null) SetPart(horizontal, x, y + height, width, barHeight);

        void SetPart(MyGuiWidget widget, float left, float top, float partWidth, float partHeight) =>
            b.Positions[widget.Name] = new(bounds.X + left, bounds.Y + top, partWidth, partHeight);
    }

    private static MyGuiWidget? ScrollPart(MyGuiWidget view, string part)
    {
        MyGuiWidget? Find(MyGuiWidget widget)
        {
            if (widget.Properties.GetValueOrDefault("TemplateOwner") == view.Name &&
                widget.Properties.GetValueOrDefault("TemplatePart") == part) return widget;
            foreach (var child in widget.Children)
                if (Find(child) is {} found) return found;
            return null;
        }
        return Find(view);
    }

    private static void FinishVendorLayout(object __instance, List<UiControl> controls)
    {
        var player = TradePlayer.GetValue(__instance)!;
        var screens = (MyGuiScreenHost)Screens.GetValue(player)!;
        int viewIndex = controls.FindIndex(c => c.Name == StockScroll);
        if (!screens.IsOpen("inventory") || viewIndex < 0 ||
            controls.Find(c => c.Name == "Content") is not {} content) return;

        var view = controls[viewIndex];
        var viewport = view.Bounds.Intersect(content.Bounds);
        // The host's wheel handler tests both Bounds and Clip on the scroll control.
        controls[viewIndex] = view with { Clip = viewport };
        int gridIndex = controls.FindIndex(c => c.Name == StockGrid);
        int clientIndex = controls.FindIndex(c => c.Properties.GetValueOrDefault("TemplateOwner") == StockScroll &&
            c.Properties.GetValueOrDefault("TemplatePart") == "Client");
        var gridViewport = viewport;
        if (clientIndex >= 0)
        {
            var client = controls[clientIndex];
            gridViewport = viewport.Intersect(client.Bounds);
            controls[clientIndex] = client with { Clip = gridViewport };
        }
        if (gridIndex >= 0)
        {
            var grid = controls[gridIndex];
            controls[gridIndex] = grid with { Clip = grid.Bounds.Intersect(gridViewport) };
        }

        if (screens.Layout("trader").Find("Content") is not {} template ||
            template.Children.FirstOrDefault(w => w.Children.Any(child => child.Name == "datapanel")) is not {} box) return;

        float inset = view.Bounds.X - content.Bounds.X;
        float top = content.Bounds.Y + inset;
        float height = view.Bounds.Y - top - inset;
        if (height <= 0 || inset < 0) return;
        var area = new UiRect(view.Bounds.X, top, view.Bounds.Width * .40f, height);
        for (int i = 0; i < controls.Count; i++)
        {
            var control = controls[i];
            if (control.Name == box.Name && control.Skin == box.Skin || control.Name == "datapanel")
                controls[i] = control with { Bounds = area, Clip = area, Skin = "", Background = default };
            else if (control.Name is "datapanel-label-0" or "datapanel-value-0")
                controls[i] = control with { Skin = "", Background = default };
        }
    }

    private static float TradeStart(float width, float playerWidth, float gap, float stockWidth) =>
        (width - playerWidth - gap - stockWidth) / 2;

    private static (int Width, int Height, float Gap, float Half, float PanelHeight) TradeDimensions(object player)
    {
        int width = (int)Width.GetValue(player)!, height = (int)Height.GetValue(player)!;
        float gap = Math.Max(4, width * .005f);
        float half = (width - 3 * gap) / 2;
        var template = inspection.Roots[0].Position;
        float panelHeight = Math.Min(height * .84f, half * template.Height * height / (template.Width * width));
        return (width, height, gap, half, panelHeight);
    }

    private static MyGuiLayout? mirrored;
    private static MyGuiLayout MirroredInspection()
    {
        if (mirrored != null) return mirrored;
        var root = inspection.Roots[0];
        var panel = root.Children.Single(c => c.Children.Any(w => w.Name == "NuePreviewArea"));
        var preview = panel.Children.Single(w => w.Name == "NuePreviewArea").Position;
        var bag = panel.Children.Single(w => w.Name == "NueBagArea").Position;
        float previewEnd = preview.X + preview.Width;
        // Keep the order and gaps within each column while swapping the side columns.
        float Offset(float x) => x < previewEnd ? bag.X + bag.Width - previewEnd
            : x < bag.X ? bag.Width - preview.Width
            : preview.X - bag.X;
        var items = panel.Children.Select(w => w with {
            Name = w.Name == "NueSearch.inventory" ? "NueSearch.loot" : w.Name,
            Position = w.Position with { X = w.Position.X + Offset(w.Position.X) }
        }).ToArray();
        return mirrored = inspection with {Roots = [root with { Children = root.Children.Select(c =>
            ReferenceEquals(c,panel) ? panel with {Children = items} : c).ToArray() }]};
    }

    private static readonly System.Reflection.FieldInfo[] TargetFields =
        new[]{"_stageColour","_stageDepth","_stageSampled"}.Select(n => HarmonyLib.AccessTools.Field(Render,n)).ToArray();
    private static readonly object?[] PartnerTargets = new object?[3];
    private static object? targetOwner;

    private static void SwapTargets(object renderer)
    {
        targetOwner = renderer;
        for (int i=0; i<TargetFields.Length;i++)
        {
            var original = TargetFields[i].GetValue(renderer);
            TargetFields[i].SetValue(renderer,PartnerTargets[i]);
            PartnerTargets[i] = original;
        }
    }

    private static void ReleasePartnerTargets(object __instance)
    {
        if (!ReferenceEquals(targetOwner,__instance)) return;
        for (int i=0;i<2;i++) (PartnerTargets[i] as IDisposable)?.Dispose();
        Array.Clear(PartnerTargets);
        targetOwner = null;
    }

    private static void IncludePartnerPose(HashSet<long> ____portraitKeys)
    {
        if (other.request is {} stage) ____portraitKeys.Add(stage.Key);
    }
}
