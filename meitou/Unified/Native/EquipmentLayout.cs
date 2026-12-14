using System.Collections;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal static class EquipmentLayout
{
    private static readonly Type Geometry = NativeHud.Ui("InventoryGeometry");
    private static readonly Type Node = AccessTools.Inner(Geometry,"Node");
    private static readonly FieldInfo Named = AccessTools.Field(Geometry,"_named");
    private static readonly PropertyInfo Root = AccessTools.Property(Geometry,"Root");
    private static readonly FieldInfo Bounds = AccessTools.Field(Node,"Bounds");
    private static readonly FieldInfo Children = AccessTools.Field(Node,"Children");
    private static readonly MethodInfo Resize = AccessTools.Method(Node,"Resize");
    private static readonly Type Windows = NativeHud.Ui("InventoryWindows");
    private static readonly MethodInfo Toggle = AccessTools.Method(Windows,"ToggleLimbs");
    private static readonly MethodInfo HasLimbs = AccessTools.Method(Windows,"HasLimbWindow");

    internal static void Install(ModContext context)
    {
        // Preserve NUE section IDs, attachment types and capacities for existing saves.
        void Slot(string section, string label, int attach, int columns, int rows, int x, bool secondary = false, int limit = 1)
        {
            context.AddEquipmentSlot(new ModSlot(section,attach,columns,rows,x,540)
            {
                Label = label, MaxItems = limit, Secondary = secondary, RollFromClothing = !secondary
            });
        }
        Slot("eyes_eyes","Eyes",4,3,1,18);
        Slot("eyes_hats","Extra Hat",3,3,1,112,true);
        Slot("eyes_belts","Extra Belt",14,3,1,206,true);
        Slot("gloves","Hands",10,2,2,302,limit:4);
        Slot("neck","Neck",11,2,2,374);

        context.Harmony.Patch(AccessTools.Method(Geometry,"FitCharacter"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(Arrange)));
        context.Harmony.Patch(HasLimbs,
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(ShowLimbs)));
        context.Harmony.Patch(AccessTools.Method(Windows,"BagWanted"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(KeepBagOpen)));
    }

    // Intact limbs are visible but remain disabled by the native limb grid.
    private static void ShowLimbs(CharacterSnapshot __0, ref bool __result)
    {
        if (__0 is { Animal: false, ItemGrid: not null }) __result = true;
    }

    // Meitou still checks whether this character actually has an equipped bag.
    private static void KeepBagOpen(ref bool __result) => __result = true;

    internal static void OpenLimbs(object windows, CharacterSnapshot owner, bool visible)
    {
        if (!visible && HasLimbs.Invoke(null,[owner]) is true) Toggle.Invoke(windows,[owner]);
    }

    // FitCharacter runs only for humanoid inventory/loot windows, before Meitou binds
    // item bounds and input. Keep the simulation's real slot dimensions and grid.
    private static void Arrange(object __instance)
    {
        var named = (IDictionary)Named.GetValue(__instance)!;
        if (named["main"] is not {} main || named["back"] == null) return;
        var root = Root.GetValue(__instance)!;
        UiRect Read(object node) => (UiRect)Bounds.GetValue(node)!;
        var original = Read(root);
        // The stock character window is 0.572266 of a 1080-line reference viewport.
        float s = original.Height / (1080*.572266f);
        if (!float.IsFinite(s) || s <= 0) return;
        var grid = Read(main);
        float rightWidth = Math.Max(200, grid.Width/s);
        float height = Math.Max(628, 310+grid.Height/s);
        Resize.Invoke(root,[(448+rightWidth)*s,height*s]);

        // Find the containing panel by its named children instead of assuming a
        // particular template index. All positions below are local to that panel.
        object? Parent(object node, object target)
        {
            foreach (var child in (IEnumerable)Children.GetValue(node)!)
            {
                if (ReferenceEquals(child,target)) return node;
                if (Parent(child,target) is {} result) return result;
            }
            return null;
        }
        var content = Parent(root,main);
        if (content == null) return;
        var client = Read(content);
        Bounds.SetValue(content,client with { Width = (430+rightWidth)*s, Height = (height-54)*s });
        void Place(string key, float x, float y, float w, float h)
        {
            if (named[key] is {} node) Bounds.SetValue(node,new UiRect(x*s,y*s,w*s,h*s));
        }
        void Tile(string key, string label, int x, int y, int cols, int rows)
        {
            Place(key,x,y,cols*25,rows*25);
            Place(label,x-4,y-20,cols*25+8,19);
        }

        Tile("back","lbWeapon1",12,25,10,2);
        Tile("hip","lbWeapon2",12,101,7,1);
        Tile("backpack_attach","lbBackpack",276,25,5,4);
        Tile("head","lbHead",14,158,4,3);
        Tile("shirt","lbShirt",152,158,4,2);
        Tile("armour","lbArmor",290,158,4,6);
        Tile("belt","lbBelt",39,336,2,2);
        Tile("legs","lbPants",152,336,4,5);
        Tile("boots","lbBoots",290,336,4,2);
        Place("OpenBagButton",0,0,0,0);
        Place("LimbsButton",0,0,0,0);
        Place("InventoryMainTitle",420,215,rightWidth,20);
        Place("main",420,236,grid.Width/s,grid.Height/s);
        Place("ArrangeButton",420+(rightWidth-112)/2,248+grid.Height/s,112,28);
        if (named["datapanel"] is {} data && Parent(content,data) is {} card && card != content)
        {
            Bounds.SetValue(card,new UiRect(420*s,10*s,rightWidth*s,185*s));
            Place("datapanel",7,8,rightWidth-14,169);
        }
    }
}
