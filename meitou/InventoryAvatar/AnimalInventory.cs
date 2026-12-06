using System.Globalization;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private const string AnimalPanel = "NueAnimalPanel";
    private const string EmbeddedBag = "NueEmbeddedAnimalBag";

    private readonly record struct AnimalRegions(UiRect Grid, UiRect Summary, float Heading, float Pad);

    private static AnimalRegions AnimalInterior(UiRect panel, Vector2 cell, bool hasBag, float title)
    {
        float pad = Math.Max(4, cell.X * .48f), heading = Math.Max(12, cell.Y);
        // Reserve one input row immediately below the fixed-size window chrome.
        float top = panel.Y + title + heading + 2 * pad;
        float width = Math.Max(1, panel.Width - 2 * pad);
        float height = Math.Max(1, panel.Y + panel.Height - pad - top);
        var slot = InventoryCommands.SectionSize("backpack_attach");
        float summaryHeight = Math.Max(6.5f * heading, hasBag ? slot.Height * cell.Y + 2.25f * heading + pad : 0);
        var summary = new UiRect(panel.X + pad, top, width, summaryHeight);
        return new(new(summary.X, top + summaryHeight + pad, width, Math.Max(0, height - summaryHeight - pad)),
            summary, heading, pad);
    }

    private static bool DockAnimalTrade(string id, UiBindings bindings, UiRect root, object player,
        MyGuiScreenHost screens, CharacterSnapshot animal, int width, int height, float gap, float half, float panelHeight)
    {
        if (id == "bag") return true;
        if (id is not ("inventory" or "loot" or "loot-bag")) return false;
        return BindAnimalInventory(id, bindings, root, player, screens, animal, width, height, gap, half, panelHeight,
            trading: true);
    }

    private static CharacterSnapshot? StandaloneAnimal(object player, MyGuiScreenHost screens)
    {
        if (!screens.IsOpen("inventory") || screens.IsOpen("trader") ||
            (bool)Linked.Invoke(GetLayout.Invoke(player, null), null)!) return null;
        return Owner.Invoke(GetInventory.Invoke(player, null), ["inventory"]) is CharacterSnapshot { Animal: true } animal
            ? animal : null;
    }

    private static bool BindAnimalInventory(string id, UiBindings bindings, UiRect root, object player,
        MyGuiScreenHost screens, CharacterSnapshot animal, int width, int height, float gap, float half, float panelHeight,
        bool trading)
    {
        string panelId = trading ? "loot" : "inventory";
        string bagId = trading ? "loot-bag" : "bag";
        var cell = (Vector2)CellSize.Invoke(player, null)!;
        float animalWidth = AnimalPanelWidth(player, animal, cell, width, gap);
        float animalHeight = AnimalPanelHeight(animal, cell, width, height, panelHeight);
        float partnerWidth = Math.Min(half, Math.Max(1, width - animalWidth - 3 * gap));
        float top = Math.Max(0, (height - animalHeight) / 2);
        float start = Math.Max(gap, trading ? TradeStart(width, partnerWidth, gap, animalWidth) : (width - animalWidth) / 2);
        var origin = trading ? new Vector2(start + partnerWidth + gap, top)
            : new Vector2(start, top) + screens.GetOffset(panelId);
        if (trading && id == "inventory")
        {
            bindings.Positions["Root"] = root with { Width = partnerWidth, Height = panelHeight };
            bindings.WindowPosition = new Vector2(start, top) - screens.GetOffset(id);
            return true;
        }
        return BindAnimalPanel(id, panelId, bagId, bindings, root, screens, animal, cell, width, height, half,
            new(origin.X, origin.Y, animalWidth, animalHeight));
    }

    private static float AnimalPanelWidth(object player, CharacterSnapshot animal, Vector2 cell,
        int width, float gap)
    {
        var grid = animal.ItemGrid;
        int mainColumns = grid is { Width: > 0, Height: > 0 } && !animal.ClosedSlots.Contains("main") ? grid.Width : 0;
        int bagColumns = grid is { BagWidth: > 0, BagHeight: > 0 } ? grid.BagWidth : 0;
        float nativeWidth = NativeInventoryLayout(player, animal: true).Roots[0].Position.Width * width;
        var slot = InventoryCommands.SectionSize("backpack_attach");
        float summaryColumns = bagColumns > 0 ? Math.Max(slot.Width, 6) / .45f + 1 : 10;
        float contentWidth = Math.Max(Math.Max(mainColumns, bagColumns), summaryColumns) * cell.X + 3 * gap;
        return Math.Max(nativeWidth, contentWidth);
    }

    private static float AnimalTitleFraction(int width, int height)
    {
        var root = inspection.Roots[0];
        var character = root.Position.RelativeTo(new(0, 0, width, height), root.RealPosition);
        return 38 * height / (character.Height * 1080);
    }

    private static float AnimalPanelHeight(CharacterSnapshot animal, Vector2 cell, int width, int height, float minimum)
    {
        var grid = animal.ItemGrid;
        bool hasBag = grid is { BagWidth: > 0, BagHeight: > 0 };
        float main = grid is { Width: > 0, Height: > 0 } && !animal.ClosedSlots.Contains("main")
            ? Math.Max(12, cell.Y) + grid.Height * cell.Y + Math.Max(4, cell.X * .48f) : 0;
        float bag = hasBag ? grid!.BagHeight * Math.Min(cell.X, cell.Y) + Math.Max(12, cell.Y) + 2 * Math.Max(4, cell.X * .48f) : 0;
        var layout = AnimalInterior(default, cell, hasBag, 0);
        float content = layout.Heading + layout.Summary.Height + 4 * layout.Pad + main + bag;
        return Math.Max(minimum, content / (1 - AnimalTitleFraction(width, height)));
    }

    private static bool BindAnimalPanel(string id, string panelId, string bagId, UiBindings bindings, UiRect root,
        MyGuiScreenHost screens, CharacterSnapshot animal, Vector2 cell, int width, int height, float fittedCharacterWidth,
        UiRect animalPanel)
    {
        var grid = animal.ItemGrid;
        bool hasMain = grid is { Width: > 0, Height: > 0 } && !animal.ClosedSlots.Contains("main");
        bool hasBag = grid is { BagWidth: > 0, BagHeight: > 0 };
        bool bagOpen = hasBag && screens.IsOpen(bagId);
        var character = inspection.Roots[0].Position.RelativeTo(new(0, 0, width, height), inspection.Roots[0].RealPosition);
        float interfaceScale = bindings.TemplateScale * 1080 / height;
        float title = AnimalTitleFraction(width, height) * animalPanel.Height;

        if (id == panelId)
        {
            bindings.Positions["Root"] = root with { Width = animalPanel.Width, Height = animalPanel.Height };
            bindings.WindowPosition = new Vector2(animalPanel.X, animalPanel.Y) - screens.GetOffset(id);
            Mark(bindings, AnimalPanel, $"{(bagOpen ? 2 : hasBag ? 1 : 0)} {title.ToString(CultureInfo.InvariantCulture)}");
            MatchAnimalChrome(bindings, screens.Layout(id).Roots[0], root, animalPanel,
                character.Width * interfaceScale, fittedCharacterWidth, title);
        }
        else if (id == bagId && bagOpen)
        {
            var columns = AnimalInterior(animalPanel, cell, hasBag, title);
            float mainHeight = hasMain ? columns.Heading + grid!.Height * cell.Y + columns.Pad : 0;
            float bagTop = columns.Grid.Y + mainHeight;
            float buttonHeight = columns.Heading;
            float side = Math.Min(cell.X, cell.Y);
            if (side <= 0) return false;
            float bagWidth = grid!.BagWidth * side, bagHeight = grid.BagHeight * side;
            float embeddedWidth = Math.Min(columns.Grid.Width, Math.Max(bagWidth, 100 * bindings.TemplateScale));
            bindings.Positions["Root"] = root with { Width = embeddedWidth, Height = bagHeight + buttonHeight + 2 * columns.Pad };
            bindings.WindowPosition = new Vector2(columns.Grid.X + (columns.Grid.Width - embeddedWidth) / 2, bagTop) - screens.GetOffset(id);
            Mark(bindings, EmbeddedBag, FormattableString.Invariant($"{bagWidth} {bagHeight} {columns.Pad} {buttonHeight} {100 * bindings.TemplateScale}"));
            if (animal.IsPlayer)
            {
                bindings.Disabled.Remove("ArrangeButton");
                bindings.Actions["ArrangeButton"] = "ArrangeButton";
            }
        }
        return true;
    }

    private static void Mark(UiBindings bindings, string key, string value)
    {
        var previous = bindings.Properties.GetValueOrDefault("Root") ?? new Dictionary<string,string>();
        bindings.Properties["Root"] = new Dictionary<string,string>(previous) { [key] = value };
    }

    private static void MatchAnimalChrome(UiBindings bindings, MyGuiWidget root, UiRect old, UiRect panel,
        float characterWidth, float fittedCharacterWidth, float title)
    {
        var header = root.Children.FirstOrDefault(child => child.Skin == "Kenshi_GenericWindowHeaderSkin");
        if (header is null || old.Width <= 0 || panel.Width <= 0 || characterWidth <= 0 ||
            !bindings.RelativePositions.TryGetValue(header, out var headerPosition)) return;
        float height = title / panel.Height;
        bindings.RelativePositions[header] = headerPosition with { Height = height };
        var body = root.Children.FirstOrDefault(child => child.Skin == "Kenshi_GenericWindowSkin");
        if (body is not null && bindings.RelativePositions.TryGetValue(body, out var bodyPosition))
            bindings.RelativePositions[body] = bodyPosition with
            {
                Y = height, Height = Math.Max(0, bodyPosition.Y + bodyPosition.Height - height)
            };

        float widthRatio = old.Width * fittedCharacterWidth / (characterWidth * panel.Width);
        foreach (var child in header.Children)
        {
            if (!bindings.RelativePositions.TryGetValue(child, out var rect)) continue;
            if (child.Type == "Button")
            {
                bindings.RelativePositions[child] = rect with
                {
                    X = 1 - (1 - rect.X) * widthRatio, Width = rect.Width * widthRatio
                };
            }
            else if (child.Name == "Caption")
                bindings.RelativePositions[child] = rect with { Width = Math.Max(0, 1 - rect.X - (1 - rect.X - rect.Width) * widthRatio) };
        }
    }

    private static void FitAnimalGrid(List<UiControl> controls, InventoryView grid, object __instance)
    {
        if (controls.Find(c => c.Type == "Window" && c.Properties.ContainsKey(AnimalPanel)) is not {} window ||
            ReadDimensions(window.Properties[AnimalPanel], 2) is not {} sizing) return;
        var cell = (Vector2)CellSize.Invoke(LayoutPlayer.GetValue(__instance), null)!;
        bool hasBag = sizing[0] > 0;
        var (lane, summary, heading, pad) = AnimalInterior(window.Bounds, cell, hasBag, sizing[1]);
        controls.Add(new("NueAnimalSearchArea", "Widget",
            new(lane.X, window.Bounds.Y + sizing[1] + pad, Math.Min(lane.Width, 13 * cell.X), heading),
            "", "", "", true, new Dictionary<string,string>(), default, Pickable: false));
        int main = controls.FindIndex(c => c.Name == "main");
        if (main >= 0 && grid.Width > 0 && grid.Height > 0)
        {
            var native = controls[main];
            float gridTop = lane.Y;
            float w = grid.Width * cell.X, h = grid.Height * cell.Y;
            var fitted = new UiRect(lane.X + (lane.Width - w) / 2, gridTop + heading, w, h);
            controls[main] = WithCells(native with { Bounds = fitted, Clip = fitted.Intersect(window.Bounds) }, grid.Width, grid.Height);
            Move("MainSectionName", fitted with { Y = gridTop, Height = heading });
        }

        float weightWidth = Math.Min(hasBag ? (summary.Width - pad) * .55f : summary.Width, 12 * cell.X);
        var weight = new UiRect(hasBag ? summary.X + summary.Width - weightWidth : summary.X + (summary.Width - weightWidth) / 2,
            summary.Y, weightWidth, Math.Min(summary.Height, 6.5f * heading));
        Move("NueAnimalWeightFrame", weight);
        Move("datapanel", new(weight.X + pad / 2, weight.Y + pad,
            Math.Max(0, weight.Width - pad), Math.Max(0, weight.Height - 1.5f * pad)));
        if (!hasBag)
        {
            controls.RemoveAll(c => c.Name is "backpack_attach" or "lbBackpack" or "OpenBagButton" or "OpenBagButton.Client");
            return;
        }

        var slot = InventoryCommands.SectionSize("backpack_attach");
        float equipmentWidth = Math.Max(0, weight.X - summary.X - pad);
        float buttonHeight = Math.Min(1.25f * heading, summary.Height / 4);
        float headingHeight = Math.Min(heading, summary.Height / 4);
        float slotWidth = slot.Width * cell.X, slotHeight = slot.Height * cell.Y;
        float centre = summary.X + equipmentWidth / 2;
        Move("lbBackpack", new(summary.X, summary.Y, equipmentWidth, headingHeight));
        Move("backpack_attach", new(centre - slotWidth / 2, summary.Y + headingHeight, slotWidth, slotHeight));
        float buttonWidth = Math.Min(equipmentWidth, 6 * cell.X);
        Move("OpenBagButton", new(centre - buttonWidth / 2, summary.Y + headingHeight + slotHeight + pad, buttonWidth, buttonHeight));

        void Move(string name, UiRect rect)
        {
            int index = controls.FindIndex(c => c.Name == name);
            if (index >= 0) controls[index] = controls[index] with { Bounds = rect, Clip = rect.Intersect(window.Bounds) };
        }
    }

    private static bool FitEmbeddedAnimalBag(string id, List<UiControl> controls, InventoryView grid)
    {
        if (id is not ("bag" or "loot-bag") ||
            controls.Find(c => c.Type == "Window" && c.Properties.ContainsKey(EmbeddedBag)) is not {} window ||
            ReadDimensions(window.Properties[EmbeddedBag], 5) is not {} dimensions ||
            controls.Find(c => c.Name == "backpack_content") is not {} slot) return false;
        var bounds = window.Bounds;
        var (width, height, pad, buttonHeight, buttonWidth) = (dimensions[0], dimensions[1], dimensions[2], dimensions[3], dimensions[4]);
        var gridBounds = new UiRect(bounds.X + (bounds.Width - width) / 2, bounds.Y, width, height);
        var arrange = controls.Find(c => c.Name == "ArrangeButton");
        controls.Clear();
        controls.Add(window with { Caption = "", Skin = "", Background = default,
            Properties = new Dictionary<string,string>(window.Properties) { ["Movable"] = "false" } });
        controls.Add(WithCells(slot with { Bounds = gridBounds, Clip = gridBounds }, grid.BagWidth, grid.BagHeight));
        if (arrange is not null)
        {
            float fixedWidth = Math.Min(bounds.Width, buttonWidth);
            var button = new UiRect(bounds.X + (bounds.Width - fixedWidth) / 2, bounds.Y + height + pad, fixedWidth, buttonHeight);
            controls.Add(arrange with { Bounds = button, Clip = button });
        }
        return true;
    }

    private static float[]? ReadDimensions(string text, int count)
    {
        var parts = text.Split(' ');
        if (parts.Length != count) return null;
        var result = new float[count];
        for (int i = 0; i < count; i++)
            if (!float.TryParse(parts[i], CultureInfo.InvariantCulture, out result[i])) return null;
        return result;
    }

    private static bool KeepAnimalPanelHeight(List<UiControl> controls)
    {
        if (!controls.Any(c => c.Type == "Window" && c.Properties.ContainsKey(AnimalPanel))) return true;
        controls.RemoveAll(c => c.Name is "main" or "MainSectionName");
        return false;
    }

}
