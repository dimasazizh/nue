using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Rendering.Characters;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private static readonly (string Section,string Caption)[] Tiles = [
        ("back","lbWeapon1"),("hip","lbWeapon2"),("backpack_attach","lbBackpack"),
        ("head","lbHead"),("shirt","lbShirt"),("armour","lbArmor"),
        ("belt","lbBelt"),("legs","lbPants"),("boots","lbBoots")
    ];
    private static readonly System.Reflection.MethodInfo CellSize=AccessTools.PropertyGetter(Player,"InventoryCellSize");

    private static void ArrangeAccessoryItems(List<UiControl> controls, CharacterSnapshot owner)
    {
        if (owner.ItemGrid is not {} inventory) return;
        foreach (var slot in Accessories)
        {
            if (controls.Find(c => c.Name == slot.Section) is not {} tile) continue;
            var bounds = tile.Bounds;
            float cellWidth = bounds.Width / slot.Columns;
            float cellHeight = bounds.Height / slot.Rows;
            foreach (var item in inventory.Items.Where(item => item.Section == slot.Section))
            {
                string name = $"inventory-item-{owner.Id}-{item.Index}";
                var parts = controls.Where(c => c.Name == name || c.Name.StartsWith(name + "-", StringComparison.Ordinal)).ToList();
                if (parts.Count == 0 || item.Width <= 0 || item.Height <= 0) continue;
                // Gloves can share the same section, so fit each icon inside its occupied cells.
                var target = slot.Limit == 1 ? bounds : new UiRect(
                    bounds.X + item.X * cellWidth, bounds.Y + item.Y * cellHeight,
                    item.Width * cellWidth, item.Height * cellHeight).Intersect(bounds);
                if (target.Width <= 0 || target.Height <= 0) continue;
                foreach (var part in parts) controls.Remove(part);
                PlaceItem(controls, parts, name, target, item);
            }
        }
    }

    private static void ArrangeEquipment(List<UiControl> controls,UiRect root,CharacterSnapshot owner,object player)
    {
        var previousStack = active.primaryStack;
        active.primaryStack = null;
        if(owner.ItemGrid is not {} inventory) return;
        var cell=(Vector2)CellSize.Invoke(player,null)!;
        var helmet = controls.Find(c => c.Name == "NueTile-head");
        var shirt = controls.Find(c => c.Name == "NueTile-shirt");
        UiRect? leftSlot = helmet is null ? null : SquareEquipmentTile(helmet.Bounds);
        UiRect? rightSlot = shirt is null ? null : SquareEquipmentTile(shirt.Bounds);
        foreach(var (section,caption) in Tiles)
        {
            int at=controls.FindIndex(c=>c.Name==section);
            if(at<0 || controls.Find(c=>c.Name=="NueTile-"+section) is not {} region) continue;
            var native=controls[at];
            var box=region.Bounds;
            bool weapon=section is "back" or "hip";
            var tile = weapon ? box : SquareEquipmentTile(box);
            int labelIndex = controls.FindIndex(c => c.Name == caption);
            if (weapon && leftSlot is { } left && rightSlot is { } right)
            {
                tile = tile with { X = left.X, Width = right.X + right.Width - left.X };
                if (labelIndex >= 0)
                {
                    var captionControl = controls[labelIndex];
                    controls[labelIndex] = captionControl with { Bounds = captionControl.Bounds with { X = tile.X, Width = tile.Width } };
                }
            }
            float label = labelIndex >= 0 ? controls[labelIndex].Bounds.Height : tile.Height * .2f;
            float rackButtonWidth = Math.Min(tile.Width / 4, label * 1.4f);
            float rackButtonHeight = Math.Min(tile.Height, label);
            var props=new Dictionary<string,string>(native.Properties){["TileSize"]=FormattableString.Invariant($"{tile.Width} {tile.Height}"),["NueEquipmentTile"]="1"};
            controls[at]=native with {Bounds=tile,Clip=root,Properties=props};
            var items=inventory.Items.Where(item=>item.Section==section).ToArray();
            var capacity=InventoryCommands.SectionSize(section);
            bool primary = section == "back";
            var rack=new UiRect(tile.X-capacity.Width*cell.X-6,tile.Y,capacity.Width*cell.X,capacity.Height*cell.Y);
            if (primary) rack = new(tile.X, Math.Max(0, tile.Y - tile.Height - 2), tile.Width, tile.Height);
            bool opened=weapon && active.openRack==section;
            if(opened) controls.Add(primary
                ? WithCells(native with { Bounds = rack, Clip = rack }, capacity.Width, capacity.Height)
                : native with { Bounds = rack, Clip = root });
            bool first=true;
            int additional = 0;
            float additionalWidth = rack.Width / Math.Max(1, items.Length - 1);
            foreach(var item in items)
            {
                string name=$"inventory-item-{owner.Id}-{item.Index}";
                var parts=controls.Where(c=>c.Name==name || c.Name.StartsWith(name+"-",StringComparison.Ordinal)).ToList();
                if(parts.Count==0) continue; // Already lifted.
                foreach(var part in parts) controls.Remove(part);
                if(first) PlaceItem(controls,parts,name,tile,item,section == "head", weapon ? rackButtonWidth : 0);
                if (first && section == "back" && (item.Quantity > 1 ||
                    (previousStack?.Name == name && active.pinnedPrimaryStack == name)) &&
                    parts.Find(c => c.Name == name && c.Properties.ContainsKey("InventoryItem")) is {} cellControl &&
                    controls.Find(c => c.Name == name + "-icon") is {} icon)
                    active.primaryStack = new(name, tile.Intersect(root), cellControl, icon, item.Quantity);
                if (opened && primary && !first)
                    PlaceItem(controls, parts, name, new(rack.X + additional++ * additionalWidth, rack.Y,
                        additionalWidth, rack.Height), item, rotateWeapon: true);
                else if (opened && !primary)
                    PlaceItem(controls, parts, name, new(rack.X + item.X * cell.X, rack.Y + item.Y * cell.Y,
                        item.Width * cell.X, item.Height * cell.Y), item);
                first=false;
            }
            if(weapon && (!primary || opened || items.Length > 1 || items.Any(item => item.Quantity > 1)))
                controls.Add(new("NueRack"+section,"Button",new(tile.X+tile.Width-rackButtonWidth,tile.Y,rackButtonWidth,rackButtonHeight),
                    opened?"−":items.Length>1?items.Length.ToString():"+","nue-rack:"+section,"Kenshi_Button1",true,
                    new Dictionary<string,string>(),default,Pickable:true,Clip:root));
        }
    }

    private static UiRect SquareEquipmentTile(UiRect box)
    {
        float side = Math.Min(box.Width, box.Height);
        return new UiRect(box.X + (box.Width - side) / 2, box.Y, side, side);
    }

    private static void PlaceItem(List<UiControl> output,List<UiControl> parts,string name,UiRect target,InventoryItemView item,
        bool centreHelmet=false, float weaponButtonWidth=0, bool rotateWeapon=false)
    {
        bool turn = (weaponButtonWidth > 0 || rotateWeapon) && item.Height > item.Width;
        float inset = weaponButtonWidth > 0 ? target.Height * .08f : 0;
        float width = target.Width - weaponButtonWidth - 2 * inset;
        float height = target.Height - 2 * inset;
        float scale = Math.Min(width / (turn ? item.Height : item.Width), height / (turn ? item.Width : item.Height));
        float w=item.Width*scale,h=item.Height*scale;
        var icon=new UiRect(target.X+inset+(width-w)/2,target.Y+inset+(height-h)/2,w,h);
        foreach(var part in parts)
        {
            var bounds=target;
            if(part.Name==name+"-icon")
            {
                bounds = icon;
                if (centreHelmet && part.Properties.TryGetValue("ImageTexture", out var texture))
                    bounds = icon with { Y = icon.Y + icon.Height * HelmetOffset(texture) };
            }
            else if(part.Name.StartsWith(name+"-charge",StringComparison.Ordinal))
            {
                var original=parts.First(c=>c.Name==name).Bounds;
                bounds=new(target.X,target.Y+target.Height-3,target.Width*part.Bounds.Width/original.Width,3);
            }
            var properties = turn && part.Name == name+"-icon"
                ? new Dictionary<string,string>(part.Properties) { ["ImageAngle"] = (-MathF.PI/2).ToString(System.Globalization.CultureInfo.InvariantCulture) }
                : part.Properties;
            output.Add(part with {Bounds=bounds,Clip=target,Properties=properties});
        }
    }

    // Inventory art includes transparent padding. Centre the visible rows inside the equipment tile.
    private static readonly Dictionary<string,(float Offset,long Retry)> HelmetOffsets = new();
    private static float HelmetOffset(string texture)
    {
        long now = Environment.TickCount64;
        if (HelmetOffsets.TryGetValue(texture, out var cached) && now < cached.Retry)
            return cached.Offset;
        string? path = null;
        if (texture.StartsWith("file:", StringComparison.Ordinal))
            path = texture[5..];
        else if (renderer != null && UiPainter.TryParseRenderedIcon(texture, out var record, out var material, out var colour) &&
            AccessTools.Property(Render, "IconSaveDirectory").GetValue(renderer) is string directory &&
            AccessTools.Field(Render, "_icons").GetValue(renderer) is System.Collections.IDictionary entries &&
            entries[new IconKey(record, material, colour)] is {} entry &&
            AccessTools.Field(entry.GetType(), "MaterialId").GetValue(entry) is string materialId && materialId.Length > 0)
            path = Path.Combine(directory, record + "." + materialId + (colour.Length > 0 ? "." + colour : "") + ".png");

        // A freshly rendered icon can reach the UI before the client's active.background PNG write completes.
        if (path != null && File.Exists(path))
        {
            try
            {
                var image = TextureLoader.LoadFile(path, false).Levels[0];
                int first = image.Height, last = -1;
                for (int y = 0; y < image.Height; y++)
                    for (int x = 0; x < image.Width; x++)
                        if (image.Pixels[(y * image.Width + x) * 4 + 3] >= 16)
                        {
                            first = Math.Min(first, y);
                            last = y;
                            break;
                        }
                float offset = last < 0 ? 0 : .5f - (first + last + 1f) / (2 * image.Height);
                HelmetOffsets[texture] = (offset, long.MaxValue);
                return offset;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        HelmetOffsets[texture] = (0, now + 2000);
        return 0;
    }

    private sealed class EquipmentDropPreview
    {
        public UiControl? Slot;
    }

    [ThreadStatic] private static EquipmentDropPreview? equipmentDropPreview;

    private static void InstallEquipmentDropPreview(ModContext context)
    {
        var windows = GameType("Ui.InventoryWindows");
        var patch = typeof(AvatarMod);
        context.Harmony.Patch(AccessTools.Method(windows, "AddInventoryDrag"),
            prefix: new HarmonyMethod(patch, nameof(BeginEquipmentDropPreview)),
            postfix: new HarmonyMethod(patch, nameof(FitEquipmentDropPreview)),
            finalizer: new HarmonyMethod(patch, nameof(EndEquipmentDropPreview)));
    }

    private static void BeginEquipmentDropPreview(out EquipmentDropPreview? __state)
    {
        __state = equipmentDropPreview;
        equipmentDropPreview = new();
    }

    private static void FitEquipmentDropPreview(List<UiControl> controls)
    {
        if (equipmentDropPreview?.Slot is not {} slot) return;
        int index = controls.FindLastIndex(control => control.Name == "held-target");
        if (index < 0) return;
        var bounds = slot.Bounds;
        controls[index] = controls[index] with { Bounds = bounds, Clip = bounds.Intersect(slot.Clip ?? bounds) };
    }

    private static void EndEquipmentDropPreview(EquipmentDropPreview? __state) => equipmentDropPreview = __state;

    // A drop on the compact weapon tile tries a free
    // rectangle first, then offers the displayed weapon's position for a native swap.
    private static void WeaponDrop(ItemOwner window,string section,ref UiControl slot,ref Vector2 topLeft,HeldItemView h,object __instance)
    {
        // Save the displayed rectangle before the drop logic adjusts its logical origin.
        if (equipmentDropPreview is {} preview)
            preview.Slot = slot.Properties.ContainsKey("NueEquipmentTile") || InventoryCommands.IsSingleSlot(section)
                ? slot : null;
        if ((section is ("main" or "backpack_content" or "back") || LimbSections.Contains(section)) &&
            slot.Properties.ContainsKey("NueFittedGrid"))
        {
            var cells = slot.Properties["TileSize"].Split(' ');
            var fitted = new Vector2(float.Parse(cells[0], System.Globalization.CultureInfo.InvariantCulture),
                float.Parse(cells[1], System.Globalization.CultureInfo.InvariantCulture));
            var native = (Vector2)CellSize.Invoke(InventoryPlayer.GetValue(__instance), null)!;
            topLeft += (Vector2)HeldGrab.GetValue(__instance)! * (native - fitted);
            return;
        }
        if(section is not ("back" or "hip") || !slot.Properties.ContainsKey("NueEquipmentTile")) return;
        var player=InventoryPlayer.GetValue(__instance)!;
        if (AccessTools.Property(Player, "Session").GetValue(player) is not Meitou.Game.Host.WorldSession session) return;
        if (session.CurrentSnapshot.Characters.FirstOrDefault(c=>c.Id==window.Character)?.ItemGrid is not {} grid) return;
        var items=grid.Items.Where(i=>i.Section==section).ToArray();
        var (cols,rows)=InventoryCommands.SectionSize(section);
        if(h.Rotated) h=h.Turned();
        var dest=new Vector2(items.FirstOrDefault()?.X??0,items.FirstOrDefault()?.Y??0);
        bool found=false;
        for(int y=0;y+h.Height<=rows && !found;y++)
            for(int x=0;x+h.Width<=cols;x++)
                if(!items.Any(i=>x<i.X+i.Width && x+h.Width>i.X && y<i.Y+i.Height && y+h.Height>i.Y))
                { dest=new(x,y); found=true; break; }
        var cell=(Vector2)CellSize.Invoke(player,null)!;
        var tile=slot.Bounds;
        slot=slot with {Bounds=tile with {X=tile.X-dest.X*cell.X,Y=tile.Y-dest.Y*cell.Y},Clip=tile};
        topLeft=new(tile.X,tile.Y);
    }
    private static readonly System.Reflection.FieldInfo HeldGrab=AccessTools.Field(GameType("Ui.InventoryWindows"),"_heldGrab");
    private static readonly System.Reflection.FieldInfo InventoryPlayer=GameType("Ui.InventoryWindows").GetFields(AccessTools.allDeclared).Single(f=>f.FieldType==Player);
}
