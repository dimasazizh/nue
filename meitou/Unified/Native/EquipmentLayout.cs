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
    internal const float WindowWidth=1096, WindowHeight=756;
    internal const float InfoX=WindowWidth-358, InfoHeight=WindowHeight-264;
    private const int AccessoryX=600, MainTop=420;
    private const int HatTop=MainTop+46, EyesTop=HatTop+60, PairTop=EyesTop+60, BeltTop=PairTop+84;
    internal const float PreviewHeight=WindowHeight-361;

    private static readonly Type Geometry = NativeHud.Ui("InventoryGeometry");
    private static readonly Type Node = AccessTools.Inner(Geometry,"Node");
    private static readonly FieldInfo Named = AccessTools.Field(Geometry,"_named");
    private static readonly PropertyInfo Root = AccessTools.Property(Geometry,"Root");
    private static readonly FieldInfo Bounds = AccessTools.Field(Node,"Bounds");
    private static readonly FieldInfo Children = AccessTools.Field(Node,"Children");
    private static readonly MethodInfo Resize = AccessTools.Method(Node,"Resize");
    private static readonly Type Windows = NativeHud.Ui("InventoryWindows");
    internal static readonly MethodInfo ToggleBag = AccessTools.Method(Windows,"ToggleBag");
    private static readonly MethodInfo HasLimbs = AccessTools.Method(Windows,"HasLimbWindow");

    internal static void Install(ModContext context)
    {
        // Preserve NUE section IDs, attachment types and capacities for existing saves.
        void Slot(string section, string label, int attach, int columns, int rows, int x, int y, bool secondary = false, int limit = 1)
        {
            context.AddEquipmentSlot(new ModSlot(section,attach,columns,rows,x,y)
            {
                Label = label, MaxItems = limit, Secondary = secondary, RollFromClothing = !secondary
            });
        }
        Slot("eyes_eyes","Eyes",4,3,1,AccessoryX+18,EyesTop);
        Slot("eyes_hats","Extra Hat",3,3,1,AccessoryX+18,HatTop,true);
        Slot("eyes_belts","Extra Belt",14,3,1,AccessoryX+18,BeltTop,true);
        Slot("gloves","Hands",10,2,2,AccessoryX+4,PairTop,limit:4);
        Slot("neck","Neck",11,2,2,AccessoryX+58,PairTop);

        context.Harmony.Patch(AccessTools.Method(Geometry,"FitCharacter"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(Arrange)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("ScreenRouter"),"AddFaithfulContent"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(Dock)));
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
    private static void KeepBagOpen(CharacterId id, HashSet<CharacterId> ____bagClosed, ref bool __result)
    {
        if (!____bagClosed.Contains(id)) __result=true;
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
        float height = Math.Max(WindowHeight, MainTop+86+grid.Height/s);
        Resize.Invoke(root,[WindowWidth*s,height*s]);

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
        Bounds.SetValue(content,client with { Width = (WindowWidth-14)*s, Height = (height-54)*s });
        void Place(string key, float x, float y, float w, float h)
        {
            if (named[key] is {} node) Bounds.SetValue(node,new UiRect(x*s,y*s,w*s,h*s));
        }
        void Tile(string key, string label, int x, int y)
        {
            var (cols,rows)=DisplaySize(key);
            Place(key,x,y,cols*25,rows*25);
            Place(label,x-4,y-20,cols*25+8,19);
        }

        // Coordinates are local to the client, below the native title bar.
        Tile("back","lbWeapon1",423,68);
        Tile("hip","lbWeapon2",423,141);
        Tile("backpack_attach","lbBackpack",603,80);
        // Meitou restores logical section dimensions during ArrangeEquipmentGrid.
        // Keep the area origins here, then fit the completed item controls in Dock.
        Tile("head","lbHead",423,195);
        Tile("shirt","lbShirt",513,195);
        Tile("armour","lbArmor",603,195);
        Tile("belt","lbBelt",423,301);
        Tile("legs","lbPants",513,301);
        Tile("boots","lbBoots",603,301);
        Place("OpenBagButton",0,0,0,0);
        Place("LimbsButton",AccessoryX+3,height-78,105,28);
        Place("InventoryMainTitle",390,MainTop-22,200,20);
        Place("main",390,MainTop,grid.Width/s,grid.Height/s);
        Place("ArrangeButton",433,height-78,112,28);
        if (named["datapanel"] is {} data && Parent(content,data) is {} card && card != content)
        {
            Bounds.SetValue(card,new UiRect((InfoX-5)*s,12*s,334*s,145*s));
            Place("datapanel",7,7,320,131);
        }
    }

    private static readonly FieldInfo Player = AccessTools.Field(NativeHud.Ui("ScreenRouter"),"<player>P");
    private static readonly Type Interface = Player.FieldType;
    private static readonly PropertyInfo Inventory = AccessTools.Property(Interface,"InventoryWindows");
    private static readonly MethodInfo Owner = AccessTools.Method(Windows,"WindowCharacter");
    private static readonly PropertyInfo Scale = AccessTools.Property(Interface,"UiScale");
    private static readonly FieldInfo Width = AccessTools.Field(Interface,"Width"), Height = AccessTools.Field(Interface,"Height");

    private static readonly PropertyInfo Production=AccessTools.Property(Interface,"Production"),
        Trade=AccessTools.Property(Interface,"TradeWindows");
    private static readonly MethodInfo Linked=AccessTools.Method(Production.PropertyType,"LinkedScreen");
    private static readonly FieldInfo Trading=AccessTools.Field(Trade.PropertyType,"_tradeLinked");

    private static readonly FieldInfo Screens=AccessTools.Field(Interface,"FaithfulScreens");
    private static readonly MethodInfo IsOpen=AccessTools.Method(Screens.FieldType,"IsOpen",[typeof(string)]);

    // Move every native item, caption, clip and hit rectangle together after item cells exist.
    private static void Dock(object __instance, string id, List<UiControl> controls)
    {
        if (id is not ("inventory" or "loot" or "bag" or "loot-bag" or "limbs" or "trader" or "storage" or "building" or "bench")
            && !id.StartsWith("machine",StringComparison.Ordinal)) return;
        if (controls.Find(c=>c.Type=="Window") is not {} window) return;
        var origin = window.Bounds;
        if (origin.Width<=0 || origin.Height<=0) return;
        var player = Player.GetValue(__instance)!;
        var windows = Inventory.GetValue(player);
        var loot = Owner.Invoke(windows,["loot"]) as CharacterSnapshot;
        bool right = id is "loot" or "loot-bag" || (id=="limbs" && loot!=null &&
            Owner.Invoke(windows,["limbs"]) is CharacterSnapshot limbOwner && limbOwner.Id==loot.Id);
        var owner = right ? loot : Owner.Invoke(windows,["inventory"]) as CharacterSnapshot;
        if (owner == null) return;
        float sw = Convert.ToSingle(Width.GetValue(player)), sh = Convert.ToSingle(Height.GetValue(player));
        string? linked=Linked.Invoke(Production.GetValue(player),null) as string;
        if (Trading.GetValue(Trade.GetValue(player)) is true) linked="trader";
        bool external=id==linked;
        if (!external && id is not ("inventory" or "loot" or "bag" or "loot-bag" or "limbs")) return;
        bool pair = loot != null || linked!=null;
        float second = loot?.Animal == true ? 774 : 940;
        float total = pair ? 956+second : WindowWidth;
        float scale = Math.Min(Convert.ToSingle(Scale.GetValue(player)),Math.Min((sw-12)/total,(sh-12)/WindowHeight));
        if (scale<=0) return;
        float unit = scale*(pair ? 940f/WindowWidth : 1);
        float x = (sw-total*scale)/2+(right ? 956*scale : 0);
        float y = (sh-WindowHeight*unit)/2;
        float factor = unit*WindowWidth/origin.Width;
        bool mirror = right && !owner.Animal && id=="loot";
        if (external)
        {
            factor=Math.Min(second*scale/origin.Width,WindowHeight*unit/origin.Height);
            x+=956*scale;
        }
        else if (owner.Animal)
        {
            float area=(right ? second : 940)*scale;
            bool storage=id is "bag" or "loot-bag";
            float available=storage ? area*.65f : area*.33f;
            factor=Math.Min(available/origin.Width,(WindowHeight-52)*unit/origin.Height);
            if (!storage) x+=area*.67f;
            y+=52*unit;
            NativeInventory.AnimalAreas[right ? "loot" : "inventory"]=new UiRect(
                (sw-total*scale)/2+(right ? 956*scale : 0),(sh-WindowHeight*unit)/2,area,WindowHeight*unit);
        }
        else if (id=="limbs")
        {
            // Keep the native screen ID for prosthetic drag/drop and disabled states.
            LimbColumn(controls,owner,x+(AccessoryX-(right ? 35 : 0))*unit,y+(MainTop+11)*unit,unit);
            return;
        }
        else if (id is "bag" or "loot-bag")
        {
            float w=340*unit, h=InfoHeight*unit;
            factor = Math.Min(w/origin.Width,h/origin.Height);
            x += (right ? 16 : InfoX)*unit+(w-origin.Width*factor)/2;
            y += 208*unit;
        }
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            var r=c.Bounds;
            float local=(r.X-origin.X)*factor/unit;
            float shift=mirror && r.Width*factor<410*unit && local>=380 ? (local>=InfoX-5 ? 16-InfoX : -35)*unit : 0;
            // A slot clip belongs to its column. The outer client clip spans all three.
            UiRect Map(UiRect b) => new(x+(b.X-origin.X)*factor+(b.Width*factor>410*unit ? 0 : shift),
                y+(b.Y-origin.Y)*factor,b.Width*factor,b.Height*factor);
            var props=c.Properties;
            if (props.TryGetValue("TileSize",out var tile))
            {
                var parts=tile.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length==2 && float.TryParse(parts[0],System.Globalization.CultureInfo.InvariantCulture,out float cw)
                    && float.TryParse(parts[1],System.Globalization.CultureInfo.InvariantCulture,out float ch))
                    props=new Dictionary<string,string>(props){["TileSize"]=FormattableString.Invariant($"{cw*factor} {ch*factor}")};
            }
            controls[i]=c with { Bounds=Map(r), Properties=props,
                Clip=c.Clip is {} clip ? Map(clip) : null };
        }
        if (!owner.Animal && id is ("inventory" or "loot"))
        {
            bool limbs=IsOpen.Invoke(Screens.GetValue(player),["limbs"]) is true &&
                Owner.Invoke(windows,["limbs"]) is CharacterSnapshot shown && shown.Id==owner.Id;
            EquipmentColumn(controls,owner,x+(AccessoryX-(right ? 35 : 0))*unit,y,unit,limbs);
        }
    }

    private static readonly string[] Accessories=["eyes_hats","eyes_eyes","gloves","neck","eyes_belts"];
    private static readonly string[] Limbs=["left_arm_replace","right_arm_replace","left_leg_replace","right_leg_replace"];

    private static void EquipmentColumn(List<UiControl> controls,CharacterSnapshot owner,float x,float y,float unit,bool limbs)
    {
        float cell=25*unit;
        int button=controls.FindIndex(c=>c.Name=="LimbsButton");
        if (button>=0)
            controls[button]=controls[button] with {Caption=limbs ? "Extras" : "Limbs"};
        if (limbs)
        {
            controls.RemoveAll(c=>Accessories.Any(section=>c.Name==section || c.Name==section+"Label"));
            if (owner.ItemGrid is {} grid)
                foreach (var item in grid.Items.Where(i=>Accessories.Contains(i.Section)))
                {
                    string name=$"inventory-item-{owner.Id}-{item.Index}";
                    controls.RemoveAll(c=>c.Name==name || c.Name.StartsWith(name+"-",StringComparison.Ordinal));
                }
        }
        else
        {
            for (int i=0;i<Accessories.Length;i++)
            {
                // Full-width accessories are 4x1. Hands and neck share a row of 2x2 tiles.
                bool small=i is 2 or 3;
                float top=i switch {0=>HatTop,1=>EyesTop,2 or 3=>PairTop,_=>BeltTop};
                var area=new UiRect(x+(i==3 ? 58 : small ? 4 : 6)*unit,y+top*unit,
                    (small ? 2 : 4)*cell,(small ? 2 : 1)*cell);
                Position(controls,Accessories[i],area,cell);
                int label=controls.FindIndex(c=>c.Name==Accessories[i]+"Label");
                if (label<0) continue;
                var caption=area with {Y=area.Y-21*unit,Height=19*unit};
                controls[label]=controls[label] with {Bounds=caption,Clip=caption};
            }
        }
        for (int i=0;i<controls.Count;i++)
        {
            var slot=controls[i];
            var (cols,rows)=DisplaySize(slot.Name);
            if (cols>0)
                Position(controls,slot.Name,slot.Bounds with {Width=cols*cell,Height=rows*cell},cell);
        }
        FitItems(controls,owner);
    }

    private static void LimbColumn(List<UiControl> controls,CharacterSnapshot owner,float x,float y,float unit)
    {
        var frame=new UiRect(x,y,112*unit,274*unit);
        controls.RemoveAll(c=>c.Type!="Window" && !Limbs.Contains(c.Name) &&
            !c.Name.StartsWith("inventory-item-",StringComparison.Ordinal));
        int root=controls.FindIndex(c=>c.Type=="Window");
        if (root>=0) controls[root]=controls[root] with {Bounds=frame,Clip=frame,Caption="Limbs"};
        for(int i=0;i<Limbs.Length;i++)
        {
            var area=new UiRect(x+(4+54*(i%2))*unit,y+(i<2 ? 40 : 145)*unit,
                50*unit,(i<2 ? 100 : 125)*unit);
            Position(controls,Limbs[i],area,25*unit);
        }
        FitItems(controls,owner);
    }

    private static void Position(List<UiControl> controls,string section,UiRect area,float cell)
    {
        int index=controls.FindIndex(c=>c.Name==section);
        if (index<0) return;
        var slot=controls[index];
        controls[index]=slot with {Bounds=area,Clip=area,
            Properties=new Dictionary<string,string>(slot.Properties)
            {
                ["TileSize"]=FormattableString.Invariant($"{cell} {cell}")
            }};
    }

    // Display dimensions only. The simulation retains the original section capacities.
    private static (int Columns,int Rows) DisplaySize(string section) => section switch
    {
        "back" => (6,2),
        "hip" => (6,1),
        "backpack_attach" or "head" or "shirt" or "armour" or "belt" or "legs" or "boots" => (3,3),
        _ => (0,0)
    };

    private static void FitItems(List<UiControl> controls,CharacterSnapshot owner)
    {
        if (owner.ItemGrid is not {} grid) return;
        foreach (var item in grid.Items)
        {
            if (DisplaySize(item.Section).Columns==0 &&
                !Accessories.Contains(item.Section) && !Limbs.Contains(item.Section)) continue;
            if (controls.Find(c=>c.Name==item.Section) is not {} slot) continue;
            string name=$"inventory-item-{owner.Id}-{item.Index}";
            var area=slot.Bounds;
            // Hands can hold four separate items. Preserve their grid coordinates.
            if (item.Section=="gloves")
            {
                float cell=area.Width/2;
                area=new UiRect(area.X+item.X*cell,area.Y+item.Y*cell,item.Width*cell,item.Height*cell);
            }
            // Shared weapon sections may contain more than one item. Keep each
            // item's own hit rectangle in that case instead of stacking them.
            if (item.Section is "back" or "hip" && grid.Items.Any(other=>other.Section==item.Section && other.Index!=item.Index))
            {
                var (columns,rows)=InventoryCommands.SectionSize(item.Section);
                float dx=area.Width/columns, dy=area.Height/rows;
                area=new UiRect(area.X+item.X*dx,area.Y+item.Y*dy,item.Width*dx,item.Height*dy);
            }
            // The hit area fills the allocated space. Only the artwork is letterboxed.
            float fit=Math.Min(area.Width/Math.Max(1,item.Width),area.Height/Math.Max(1,item.Height));
            float w=item.Width*fit, h=item.Height*fit;
            var icon=new UiRect(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
            string prefix=name+"-";
            if (controls.Find(c=>c.Name==name) is not {} hit) continue;
            var original=hit.Bounds;
            for (int i=0;i<controls.Count;i++)
            {
                var c=controls[i];
                if (c.Name!=name && !c.Name.StartsWith(prefix,StringComparison.Ordinal)) continue;
                var target=area;
                if (c.Name==name+"-icon") target=icon;
                else if (c.Name.StartsWith(prefix+"charge",StringComparison.Ordinal) &&
                         original.Width>0 && original.Height>0)
                {
                    float sx=area.Width/original.Width, sy=area.Height/original.Height;
                    var r=c.Bounds;
                    target=new UiRect(area.X+(r.X-original.X)*sx,area.Y+(r.Y-original.Y)*sy,
                        r.Width*sx,r.Height*sy);
                }
                controls[i]=c with {Bounds=target,Clip=area};
            }
        }
    }
}
