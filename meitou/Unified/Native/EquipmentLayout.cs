using System.Collections;
using System.Reflection;
using System.Numerics;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal static partial class EquipmentLayout
{
    internal const float WindowWidth=922, WindowHeight=788;
    internal static float BodyX(bool right) => right ? 408 : 0;
    internal static float StorageX(bool right) => right ? 0 : 514;
    internal static UiRect Preview(float x,float y,float s) => new(x+96*s,y+193*s,322*s,480*s);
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

    internal static bool ExtraSlots {get;private set;}
    private static readonly HashSet<int> ExtraAttachments = [];

    // Meitou keeps only the last armour record per attachment. Restore distinct
    // layers before that record so it retains its native draw order.
    private static void RestoreWornLayers(List<GameRecord> __0, List<GameRecord> __result)
    {
        if (__0.Count <= __result.Count) return;
        foreach (var item in __0)
        {
            if (item.Type != FcsRecordType.Armour) continue;
            int attachment = item.GetInt("slot", 5);
            if (!ExtraAttachments.Contains(attachment) || __result.Contains(item)) continue;
            int top = __result.FindLastIndex(worn => worn.GetInt("slot", 5) == attachment);
            if (top >= 0) __result.Insert(top, item);
        }
    }
    private static readonly string[] Extras=["eyes_hats","eyes_eyes","neck","gloves","eyes_belts"];

    internal static void Install(ModContext context,bool extraSlots)
    {
        // Preserve NUE section IDs, attachment types and capacities for existing saves.
        void Slot(string section, string label, int attach, int columns, int rows, bool secondary = false, int limit = 1)
        {
            var tile=Tiles.First(t=>t.Key==section);
            ExtraAttachments.Add(attach);
            context.AddEquipmentSlot(new ModSlot(section,attach,columns,rows,tile.X,tile.Y)
            {
                Label = label, MaxItems = limit, Secondary = secondary, RollFromClothing = !secondary
            });
        }
        ExtraSlots=extraSlots;
        // When NUE initializes first, leave attachment 11 free for Living Wasteland.
        LivingNeck=ModSlots.SectionOf(11)=="lw_neck" || context.Data.Files.Any(file =>
            Path.GetFileName(file.Replace('\\','/')).Equals("LivingWasteland.mod",StringComparison.OrdinalIgnoreCase));
        string neck=LivingNeck?"lw_neck":"neck";
        int index=Array.FindIndex(Tiles,t=>t.Title=="Neck");
        Tiles[index]=(neck,neck+"Label","Neck",431,278);
        Extras[2]=FullRight[3]=neck;
        if (ExtraSlots)
        {
            Slot("eyes_eyes","Eyes",4,3,1);
            Slot("eyes_hats","Extra Hat",3,3,1,true);
            Slot("eyes_belts","Extra Belt",14,3,1,true);
            Slot("gloves","Hands",10,2,2,limit:4);
            if (!LivingNeck) Slot("neck","Neck",11,2,2);
            context.Harmony.Patch(AccessTools.Method(typeof(CharacterAppearance),"WornArmour"),
                postfix:new HarmonyMethod(typeof(EquipmentLayout),nameof(RestoreWornLayers)));
            context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("InventoryLayout"),"AddModSlots"),
                postfix:new HarmonyMethod(typeof(EquipmentLayout),nameof(NativeExtras)));
        }

        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("InventoryLayout"),"ArrangeEquipmentGrid"),
            postfix:new HarmonyMethod(typeof(EquipmentLayout),nameof(AlignNativeGear)));
        context.Harmony.Patch(AccessTools.Method(Geometry,"FitCharacter"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(Arrange)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("ScreenRouter"),"AddFaithfulContent"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(Dock)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("InventoryLayout"),"AddInventorySummary"),
            prefix:new HarmonyMethod(typeof(EquipmentLayout),nameof(StockSummary)));
        context.Harmony.Patch(AccessTools.Method(Windows,"SectionsOf"),
            postfix:new HarmonyMethod(typeof(EquipmentLayout),nameof(PrimarySections)));
        context.Harmony.Patch(AccessTools.Method(Windows,"Spot"),
            prefix:new HarmonyMethod(typeof(EquipmentLayout),nameof(PrimaryDrop)));
        context.Harmony.Patch(HasLimbs,
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(ShowLimbs)));
        context.Harmony.Patch(AccessTools.Method(Windows,"BagWanted"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(KeepBagOpen)));
        context.Harmony.Patch(AccessTools.Method(Trade.PropertyType,"SyncLootBag"),
            prefix: new HarmonyMethod(typeof(EquipmentLayout),nameof(OpenLootBag)));
        context.Harmony.Patch(AccessTools.Method(Windows,"WantsBag"),
            postfix: new HarmonyMethod(typeof(EquipmentLayout),nameof(AnimalBag)));
    }

    private static readonly FieldInfo Held=AccessTools.Field(Windows,"Held");
    private static readonly FieldInfo WindowPlayer=AccessTools.Field(Windows,"<player>P");
    private static readonly PropertyInfo CellHeight=AccessTools.Property(WindowPlayer.FieldType,"InventoryCellHeight");

    // Both visible targets belong to the same two-row native equipment section.
    private static void PrimarySections(string screen,ref (string Widget,string Section)[] __result)
    {
        if (!OverviewInventory.NativeWindows && (screen is "inventory" or "loot" || OverviewInventory.IsTradeSlot(screen))) __result=[..__result,("back_2","back")];
    }

    private static void PrimaryDrop(object __instance,string section,ref UiControl slot,ref Vector2 topLeft)
    {
        if (section!="back" || !slot.Properties.TryGetValue("NuePrimaryRow",out var row)) return;
        var box=slot.Bounds;
        // Spot calculates a row from the grab offset. Pin it to the target instead,
        // shifting the virtual origin so the native preview stays inside that target.
        float offset=row=="1" ? Convert.ToSingle(CellHeight.GetValue(WindowPlayer.GetValue(__instance))) : 0;
        topLeft=new Vector2(box.X,box.Y);
        if (offset>0) slot=slot with {Bounds=box with {Y=box.Y-offset}};
    }

    private static bool StockSummary(CharacterSnapshot __1) => OverviewInventory.NativeWindows || __1.Animal;

    // Intact limbs are visible but remain disabled by the native limb grid.
    private static void ShowLimbs(CharacterSnapshot __0, ref bool __result)
    {
        if (!OverviewInventory.NativeWindows && __0 is { Animal: false, ItemGrid: not null }) __result = true;
    }

    // Meitou still checks whether this character actually has an equipped bag.
    private static void KeepBagOpen(CharacterId id, HashSet<CharacterId> ____bagClosed, ref bool __result)
    {
        if (!OverviewInventory.NativeWindows && !____bagClosed.Contains(id)) __result=true;
    }

    // The fullscreen layout has no separate open-bag button. Meitou still
    // checks that a loot window and a real backpack exist before opening it.
    private static void OpenLootBag(bool ____lootLinked,ref bool ___LootBagOpen)
    {
        if (!OverviewInventory.NativeInteractions && ____lootLinked) ___LootBagOpen=true;
    }

    private static void AnimalBag(object __instance,CharacterSnapshot? __0,ref bool __result)
    {
        if (OverviewInventory.NativeWindows || __0 is not {Animal:true,ItemGrid:{BagWidth:>0,BagHeight:>0}}) return;
        var player=WindowPlayer.GetValue(__instance)!;
        if (OverviewInventory.Embedded(player) || Trading.GetValue(Trade.GetValue(player)) is true || OverviewInventory.LootOpen(player) || ContainerScreen(player)!=null)
            __result=true;
    }

    // Meitou replaces template widths with cell dimensions in ArrangeEquipmentGrid.
    private static void AlignNativeGear(List<UiControl> controls)
    {
        if (!OverviewInventory.NativeWindows || controls.Find(c=>c.Name=="head") is not {} head ||
            !controls.Exists(c=>c.Name=="back")) return;
        float edge=head.Bounds.X+head.Bounds.Width;
        Align("belt","lbBelt");
        Align("armour","lbArmor");
        Align("backpack_attach","lbBackpack");

        void Align(string name,string caption)
        {
            int i=controls.FindIndex(c=>c.Name==name);
            if (i<0) return;
            var slot=controls[i];
            var rect=slot.Bounds;
            if (name=="backpack_attach" && edge>rect.X && edge<rect.X+rect.Width)
            {
                float width=edge-rect.X;
                var (columns,rows)=InventoryCommands.SectionSize(name);
                slot=slot with {Properties=new Dictionary<string,string>(slot.Properties)
                    {["TileSize"]=FormattableString.Invariant($"{width/columns} {rect.Height/rows}")}};
                rect=rect with {Width=width};
            }
            rect=rect with {X=edge-rect.Width};
            controls[i]=slot with {Bounds=rect};
            int j=controls.FindIndex(c=>c.Name==caption);
            if (j>=0) controls[j]=controls[j] with {Bounds=controls[j].Bounds with {X=rect.X,Width=rect.Width}};
        }
    }

    // Place the registered slots before the native item painter creates its hit targets.
    private static void NativeExtras(List<UiControl> controls)
    {
        if (!OverviewInventory.NativeWindows || controls.Find(c=>c.Name=="main") is not {} main ||
            controls.Find(c=>c.Name=="eyes_eyes") is not {} eyes || !controls.Exists(c=>c.Name=="back")) return;
        float cell=eyes.Bounds.Height;
        float top=(controls.Find(c=>c.Name=="InventoryMainTitle")?.Bounds.Y ?? main.Bounds.Y-cell)-3.3f*cell;
        float gap=Math.Max(0,(main.Bounds.Width-7*cell)/2);
        float x=main.Bounds.X;
        PlaceExtra("eyes_hats",x,top,3*cell,false);
        PlaceExtra("eyes_eyes",x,top+cell,3*cell,true);
        PlaceExtra("eyes_belts",x,top+2*cell,3*cell,false);
        PlaceExtra("gloves",x+3*cell+gap,top,2*cell,true);
        PlaceExtra(Extras[2],x+5*cell+2*gap,top,2*cell,true);

        void PlaceExtra(string name,float left,float y,float width,bool caption)
        {
            int index=controls.FindIndex(c=>c.Name==name);
            if (index<0) return;
            var slot=controls[index];
            controls[index]=slot with {Bounds=slot.Bounds with {X=left+(width-slot.Bounds.Width)/2,Y=y}};
            int label=controls.FindIndex(c=>c.Name==name+"Label");
            if (label<0) return;
            if (!caption) { controls.RemoveAt(label); return; }
            var text=controls[label];
            controls[label]=text with {Bounds=text.Bounds with {X=left,Y=top-text.Bounds.Height-2,Width=width}};
        }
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
        if (OverviewInventory.NativeWindows)
        {
            var personal=Read(main);
            var panel=Parent(root,main);
            if (panel==null) return;
            float inset=Read(panel).X;
            // Allow for the native client clip inside the right frame.
            float width=personal.X+personal.Width+2*inset+Read(named["back"]!).X+12*s;
            const float gridTop=315; // Stock client coordinates at 1080p.
            float delta=ExtraSlots ? Math.Max(0,gridTop*s-personal.Y) : 0;
            // Resize the chrome but preserve the native equipment coordinates.
            var before=Children.GetValue(panel) is IEnumerable nodes
                ? nodes.Cast<object>().ToDictionary(node=>node,Read) : new Dictionary<object,UiRect>();
            Resize.Invoke(root,[width,original.Height+delta]);
            foreach(var (node,box) in before) Bounds.SetValue(node,box);
            Bounds.SetValue(main,personal with {Y=personal.Y+delta});
            foreach(string key in new[]{"InventoryMainTitle","ArrangeButton"})
            {
                if (named[key] is not {} node) continue;
                var box=Read(node);
                float w=key=="InventoryMainTitle"?personal.Width:box.Width;
                Bounds.SetValue(node,box with {X=personal.X+(personal.Width-w)/2,Y=box.Y+delta,Width=w});
            }
            if (named["datapanel"] is {} info && Parent(panel,info) is {} holder)
            {
                var weight=holder==panel?info:holder;
                var box=Read(weight);
                Resize.Invoke(weight,[personal.Width,box.Height]);
                Bounds.SetValue(weight,box with {X=personal.X,Width=personal.Width});
            }
            return;
        }
        var grid=Read(main);
        float height=WindowHeight;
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
        // Reserve separate body and storage columns. Final equipment positions
        // are applied after the native item controls have been generated.
        foreach (var tile in Tiles)
        {
            if (!ExtraSlots && Extras.Contains(tile.Key) && tile.Key!="lw_neck") continue;
            Place(tile.Key,tile.X,tile.Y,80,60);
            Place(tile.Label,tile.X,tile.Y-19,80,18);
        }
        Place("OpenBagButton",0,0,0,0);
        Place("LimbsButton",304,704,125,28);
        Place("InventoryMainTitle",526,47,228,28);
        Place("main",611,81,grid.Width/s,grid.Height/s);
        Place("ArrangeButton",780,47,108,28);
        if (named["datapanel"] is {} data && Parent(content,data) is {} card && card != content)
        {
            Bounds.SetValue(card,new UiRect(0,0,0,0));
            Place("datapanel",0,0,0,0);
        }
    }

    private static readonly (string Key,string Label,string Title,int X,int Y)[] Tiles=[
        ("eyes_hats","eyes_hatsLabel","Extra hat",127,108),("head","lbHead","Head",217,108),
        ("eyes_eyes","eyes_eyesLabel","Eyes",307,108),
        ("back","lbWeapon1","Primary I",3,192),("hip","lbWeapon2","Secondary",3,364),
        ("shirt","lbShirt","Shirt",3,450),("gloves","glovesLabel","Hands",3,536),
        ("belt","lbBelt","Belt",3,622),
        ("backpack_attach","lbBackpack","Backpack",431,192),("neck","neckLabel","Neck",431,278),
        ("armour","lbArmor","Body armour",431,364),("eyes_belts","eyes_beltsLabel","Extra belt",431,450),
        ("legs","lbPants","Pants",431,536),("boots","lbBoots","Boots",431,622)
    ];

    private static readonly HashSet<string> EquipmentLabels=[..Tiles.Select(tile=>tile.Label),"lbWeapon1_2","lw_neckLabel"];
    internal static bool EquipmentCaption(string name)=>EquipmentLabels.Contains(name);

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

    private static readonly Dictionary<string, UiRect> dockedWindows = [];

    // Move every native item, caption, clip and hit rectangle together after item cells exist.
    private static void Dock(object __instance, string id, List<UiControl> controls)
    {
        if (OverviewInventory.NativeWindows) return;
        if (!OverviewInventory.NativeInteractions && id is ("inventory" or "bag" or "loot" or "loot-bag" or "trader" or "storage" or "bench" or "building") && BarterDock(Player.GetValue(__instance)!,id,controls)) return;
        if (OverviewInventory.ExtraIndex(id)>=0 && TradeDock(Player.GetValue(__instance)!,id,controls,true)) return;
        if (OverviewInventory.TradingPage && TradeDock(Player.GetValue(__instance)!,id,controls)) return;
        if (id is not ("inventory" or "loot" or "bag" or "loot-bag" or "limbs" or "trader" or "storage" or "building" or "bench")
            && !id.StartsWith("machine",StringComparison.Ordinal)) return;
        if (controls.Find(c=>c.Type=="Window") is not {} window) return;
        var origin = window.Bounds;
        if (origin.Width<=0 || origin.Height<=0) return;
        var player = Player.GetValue(__instance)!;
        var windows = Inventory.GetValue(player);
        if (id=="limbs" && OverviewInventory.TradeSurface(player) &&
            Owner.Invoke(windows,[id]) is CharacterSnapshot wearer)
        {
            var other=Owner.Invoke(windows,[OverviewInventory.TradeSlot??"loot"]) as CharacterSnapshot;
            var view=new TradeLayout(other?.Id==wearer.Id,OverviewInventory.More.FindIndex(p=>p.Member.Id==wearer.Id)).AvatarView;
            if (view.Height>0 && view.Width>0)
                LimbColumn(controls,wearer,view,Math.Min(view.Width/228,view.Height/340)*1.18f);
            return;
        }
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
        float second = loot?.Animal == true ? 774 : WindowWidth;
        float total = pair ? 938+second : WindowWidth;
        float scale = Math.Min(Convert.ToSingle(Scale.GetValue(player)),Math.Min((sw-12)/total,(sh-12)/WindowHeight));
        if (scale<=0) return;
        bool embedded=!pair && OverviewInventory.Embedded(player);
        var page=embedded ? InventoryPage.Resolve(sw,sh,Convert.ToSingle(Scale.GetValue(player))) : default;
        if (embedded)
        {
            scale=page.Scale;
            OverviewInventory.RecordBounds(page.Area);
            if (owner.Animal && id is "inventory" or "bag")
            {
                DockAnimal(player,id,controls,owner,AnimalLayout.Inventory(page,owner),id=="bag");
                return;
            }
        }
        float unit = scale;
        float x = origin.X;
        float y = origin.Y;
        float factor = unit*WindowWidth/origin.Width;
        bool character=!owner.Animal && id is ("inventory" or "loot");
        if (character)
        {
            if (embedded)
            {
                x=page.Body;
                y=page.Top;
                factor=1;
            }
            dockedWindows[id] = new UiRect(x, y, WindowWidth*unit, WindowHeight*unit);

        }
        else if (external)
        {
            factor=Math.Min(second*scale/origin.Width,WindowHeight*unit/origin.Height);
            x=(sw-total*scale)/2+938*scale;
            y=(sh-WindowHeight*unit)/2;
        }
        else if (owner.Animal)
        {
            x=(sw-total*scale)/2+(right ? 938*scale : 0);
            y=(sh-WindowHeight*unit)/2;
            float area=(right ? second : WindowWidth)*scale;
            bool animalBag=id is "bag" or "loot-bag";
            float available=animalBag ? area*.65f : area*.33f;
            factor=Math.Min(available/origin.Width,(WindowHeight-52)*unit/origin.Height);
            if (!animalBag) x+=area*.67f;
            y+=52*unit;
            NativeInventory.AnimalAreas[right ? "loot" : "inventory"]=new UiRect(
                (sw-total*scale)/2+(right ? 938*scale : 0),(sh-WindowHeight*unit)/2,area,WindowHeight*unit);

        }
        else if (id=="limbs")
        {
            // Keep the native screen ID for prosthetic drag/drop and disabled states.
            var inv = dockedWindows.TryGetValue(right ? "loot" : "inventory", out var b) ? b : new UiRect(x, y, WindowWidth*unit, WindowHeight*unit);
            LimbColumn(controls,owner,embedded ? page.View : Preview(inv.X+BodyX(right)*unit,inv.Y,unit),unit);
            return;
        }
        else if (id is "bag" or "loot-bag")
        {
            var inv = dockedWindows.TryGetValue(right ? "loot" : "inventory", out var b) ? b : new UiRect((sw-total*scale)/2+(right ? 938*scale : 0), (sh-WindowHeight*unit)/2, WindowWidth*unit, WindowHeight*unit);
            var view=embedded ? page.Bag : new UiRect(inv.X+(StorageX(right)+12)*unit,inv.Y+380*unit,384*unit,286*unit);
            var title=embedded ? page.BagTitle : view with {Height=28*unit};
            if (!embedded) view=view with {Y=view.Y+30*unit,Height=view.Height-30*unit};
            var frame=new UiRect(title.X,title.Y,title.Width,view.Y+view.Height-title.Y);
            var caption=controls.Find(c=>c.Properties.GetValueOrDefault("TemplatePart")=="Caption")?.Caption;
            controls.RemoveAll(c=>c.Type!="Window" && c.Name is not ("backpack_content" or "ArrangeButton") &&
                !c.Name.StartsWith("inventory-item-",StringComparison.Ordinal));
            for(int i=0;i<controls.Count;i++)
            {
                var c=controls[i];
                if (c.Type=="Window") controls[i]=c with {Bounds=frame,Clip=frame,Caption=string.IsNullOrWhiteSpace(caption)?c.Caption:caption};
                else if (c.Name=="ArrangeButton")
                {
                    var button=new UiRect(title.X+title.Width-112*unit,title.Y,112*unit,title.Height);
                    controls[i]=c with {Bounds=button,Clip=button};
                }
            }
            InventoryPage.Grid(player,id,controls,owner,view,unit);
            return;
        }
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            var r=c.Bounds;
            float shift=character && right && r.Width*factor<514*unit && r.X-origin.X>=514*unit/factor ? -514*unit : 0;
            UiRect Map(UiRect b) => new(x+(b.X-origin.X)*factor+(b.Width*factor>514*unit ? 0 : shift),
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
        if (!character) return;
        float body=x+BodyX(right)*unit;
        float storage=x+StorageX(right)*unit;
        if (embedded)
        {
            controls.RemoveAll(c=>c.Type!="Window" && (c.Properties.ContainsKey("TemplatePart") ||
                c.Name is "OpenBagButton" or "CloseButton" or "PinButton" or "datapanel") &&
                !c.Name.StartsWith("inventory-item-",StringComparison.Ordinal) && c.Name!="main" &&
                !Tiles.Any(t=>t.Key==c.Name || t.Label==c.Name) && c.Name is not ("ArrangeButton" or "LimbsButton" or "InventoryMainTitle"));
            int root=controls.FindIndex(c=>c.Type=="Window");
            controls[root]=controls[root] with {Bounds=page.Area,Clip=page.Area,Pickable=false};
            InventoryPage.Grid(player,id,controls,owner,page.Main,unit);
        }
        float pitch=embedded && !ExtraSlots ? Math.Max(80,(page.View.Height/unit-110)/(RightSlots.Length-1)) : 94;
        bool inspect=!embedded && NativeInventory.Inspecting(right,owner.Id);
        foreach (var tile in Tiles)
        {
            if (!ExtraSlots && Extras.Contains(tile.Key) && tile.Key!="lw_neck") continue;
            var area=new UiRect(body+tile.X*unit,y+tile.Y*unit,80*unit,60*unit);
            if (embedded)
            {
                int row=Array.IndexOf(RightSlots,tile.Key);
                bool onRight=row>=0;
                if (!onRight) row=Array.IndexOf(LeftSlots,tile.Key);
                bool pack=tile.Key=="backpack_attach";
                if (onRight && ExtraSlots) row=pack?0:row+1;
                float column=onRight?602:3;
                area=new UiRect(body+column*unit,y+(39+pitch*row)*unit,80*unit,60*unit);
            }
            Position(controls,tile.Key,area,area.Width,area.Height);
            float toggleTop=area.Y+2*unit;
            void PositionToggle(string prefix)
            {
                int eye=controls.FindIndex(c=>c.Name==prefix+tile.Key);
                if (eye<0) return;
                var eb=controls[eye].Bounds;
                float ew=eb.Width>0 ? eb.Width : 16*unit;
                float eh=eb.Height>0 ? eb.Height : 16*unit;
                var eyeRect=new UiRect(area.X+area.Width-2*unit-ew,toggleTop,ew,eh);
                controls[eye]=controls[eye] with {Bounds=eyeRect,Clip=eyeRect};
                toggleTop=eyeRect.Y+eh+2*unit;
            }
            PositionToggle("slot-vis-");
            PositionToggle("slot-vis-dye-");
            if (tile.Key=="head") PositionToggle("slot-vis-hair-");
            int veil=controls.FindIndex(c=>c.Name=="slot-hidden-veil-"+tile.Key);
            if (veil>=0) controls[veil]=controls[veil] with {Bounds=area,Clip=area};
            int label=controls.FindIndex(c=>c.Name==tile.Label);
            if (label<0) continue;
            var caption=new UiRect(area.X,area.Y-19*unit,area.Width,18*unit);
            controls[label]=controls[label] with {Bounds=caption,Clip=caption,Caption=tile.Title,
                Properties=new Dictionary<string,string>(controls[label].Properties){["TextAlign"]="HCenter VCenter"}};
        }
        bool twoTall=owner.ItemGrid?.Items.Any(i=>i.Section=="back" && i.Height>=2)==true;
        int backIdx=controls.FindIndex(c=>c.Name=="back");
        if (backIdx>=0)
        {
            var backCtrl=controls[backIdx];
            var held=Held.GetValue(windows) as HeldItemView;
            bool blocked=twoTall || (held!=null && (held.Rotated?held.Width:held.Height)>1);
            controls[backIdx]=backCtrl with {Properties=new Dictionary<string,string>(backCtrl.Properties)
                {["NuePrimaryRow"]="0"}};
            var secondProps=new Dictionary<string,string>(backCtrl.Properties)
            {
                ["NuePrimaryRow"]="1"
            };
            if (blocked) secondProps["State"]="disabled";
            var area2=new UiRect(body+3*unit,y+(embedded?39+pitch:278)*unit,80*unit,60*unit);
            controls.Insert(backIdx+1,backCtrl with
            {
                Name="back_2", Bounds=area2, Clip=area2, Enabled=backCtrl.Enabled && !blocked,
                Pickable=!blocked, Properties=secondProps
            });
        }
        int lblIdx=controls.FindIndex(c=>c.Name=="lbWeapon1");
        if (lblIdx>=0)
        {
            var cap2=new UiRect(body+3*unit,y+(embedded?20+pitch:259)*unit,80*unit,18*unit);
            controls.Insert(lblIdx+1,controls[lblIdx] with
            {
                Name="lbWeapon1_2", Bounds=cap2, Clip=cap2, Caption="Primary II", Enabled=!twoTall
            });
        }
        void Move(string key,UiRect rect,string caption)
        {
            int i=controls.FindIndex(c=>c.Name==key);
            if (i>=0) controls[i]=controls[i] with {Bounds=rect,Clip=rect,Caption=caption};
        }
        Move("LimbsButton",new(body+304*unit,y+704*unit,125*unit,28*unit),"Limbs");
        Move("InventoryMainTitle",new(storage+12*unit,y+85*unit,244*unit,28*unit),"PERSONAL INVENTORY");
        Move("ArrangeButton",new(storage+282*unit,y+85*unit,114*unit,28*unit),"Arrange");
        if (embedded)
        {
            Move("LimbsButton",page.LimbButton,"Limbs");
            Move("InventoryMainTitle",new(page.Storage.X,y+42*unit,page.Storage.Width-122*unit,30*unit),"PERSONAL INVENTORY");
            Move("ArrangeButton",new(page.Storage.X+page.Storage.Width-112*unit,y+42*unit,112*unit,30*unit),"Arrange");
        }
        if (!inspect && owner.ItemGrid is {} equipment)
        {
            // Mark the slot itself so the hint never participates in picking or drag/drop.
            var occupied=new HashSet<string>();
            foreach (var item in equipment.Items)
            {
                if (item.Section!="back") occupied.Add(item.Section);
                else
                {
                    if (item.Y==0) occupied.Add("back");
                    if (item.Y+item.Height>1) occupied.Add("back_2");
                }
            }
            for(int i=0;i<controls.Count;i++)
            {
                var c=controls[i];
                if (occupied.Contains(c.Name) ||
                    !(LeftSlots.Contains(c.Name) || RightSlots.Contains(c.Name))) continue;
                controls[i]=c with {Properties=new Dictionary<string,string>(c.Properties){["NueEmptyGear"]="1"}};
            }
        }
        FitItems(controls,owner);
        if (inspect)
        {
            controls.RemoveAll(c=>c.Name is "LimbsButton" or "back_2" or "lbWeapon1_2" ||
                c.Name.StartsWith("slot-vis-",StringComparison.Ordinal) ||
                c.Name.StartsWith("slot-hidden-veil-",StringComparison.Ordinal) ||
                Tiles.Any(t=>t.Key==c.Name || t.Label==c.Name));
            if (owner.ItemGrid is {} gear)
                foreach (var item in gear.Items.Where(i=>Tiles.Any(t=>t.Key==i.Section)))
                {
                    string key=$"inventory-item-{owner.Id}-{item.Index}";
                    controls.RemoveAll(c=>c.Name==key || c.Name.StartsWith(key+"-",StringComparison.Ordinal));
                }
        }
    }

    private static readonly string[] FullRight=["eyes_hats","head","eyes_eyes","neck","armour","legs","boots","backpack_attach"];
    private static readonly string[] FullLeft=["back","back_2","hip","shirt","gloves","belt","eyes_belts"];
    private static readonly string[] BasicRight=["backpack_attach","head","armour","legs","boots"];
    private static readonly string[] BasicLeft=["back","back_2","hip","shirt","belt"];
    internal static bool LivingNeck {get;private set;}
    private static readonly string[] BasicWithNeck=["backpack_attach","head","lw_neck","armour","legs","boots"];
    internal static string[] RightSlots=>ExtraSlots?FullRight:LivingNeck?BasicWithNeck:BasicRight;
    internal static string[] LeftSlots=>ExtraSlots?FullLeft:BasicLeft;
    internal static readonly string[] Limbs=["left_arm_replace","right_arm_replace","left_leg_replace","right_leg_replace"];

    private static void LimbColumn(List<UiControl> controls,CharacterSnapshot owner,UiRect view,float unit)
    {
        controls.RemoveAll(c=>c.Type!="Window" && !Limbs.Contains(c.Name) &&
            !c.Name.StartsWith("inventory-item-",StringComparison.Ordinal));
        int root=controls.FindIndex(c=>c.Type=="Window");
        if (root>=0) controls[root]=controls[root] with {Bounds=view,Clip=view};
        // Anatomical left appears on the viewer's right in the front-facing pose.
        for(int i=0;i<4;i++)
        {
            bool arm=i<2;
            var centre=NativeInventory.LimbCentre(owner.Id,i);
            float h=arm ? 76 : 95;
            var area=new UiRect(view.X+centre.X*view.Width/228-19*unit,view.Y+centre.Y*view.Height/340-h*unit/2,38*unit,h*unit);
            area=area with {Y=Math.Clamp(area.Y,view.Y,Math.Max(view.Y,view.Y+view.Height-area.Height))};
            Position(controls,Limbs[i],area,19*unit);
        }
        FitItems(controls,owner);
    }

    private static void Position(List<UiControl> controls,string section,UiRect area,float cell,float? cellHeight=null)
    {
        int index=controls.FindIndex(c=>c.Name==section);
        if (index<0) return;
        var slot=controls[index];
        controls[index]=slot with {Bounds=area,Clip=area,
            Properties=new Dictionary<string,string>(slot.Properties)
            {
                ["TileSize"]=FormattableString.Invariant($"{cell} {cellHeight??cell}")
            }};
    }

    private static void FitItems(List<UiControl> controls,CharacterSnapshot owner)
    {
        if (owner.ItemGrid is not {} grid) return;
        foreach (var item in grid.Items)
        {
            if (!Limbs.Contains(item.Section) && !Tiles.Any(t=>t.Key==item.Section)) continue;
            string slotKey = item.Section=="back" && item.Height==1 && item.Y>=1 ? "back_2" : item.Section;
            if (controls.Find(c=>c.Name==slotKey) is not {} slot) continue;
            string name=$"inventory-item-{owner.Id}-{item.Index}";
            var area=slot.Bounds;
            // Hands can hold four separate items. Preserve their grid coordinates.
            if (item.Section=="gloves")
            {
                float dx=area.Width/2,dy=area.Height/2;
                area=new UiRect(area.X+item.X*dx,area.Y+item.Y*dy,item.Width*dx,item.Height*dy);
            }
            // Shared weapon sections may contain more than one item. Keep each
            // item's own hit rectangle in that case instead of stacking them.
            if (item.Section=="hip" && grid.Items.Any(other=>other.Section==item.Section && other.Index!=item.Index))
            {
                var (columns,rows)=InventoryCommands.SectionSize(item.Section);
                float dx=area.Width/columns, dy=area.Height/rows;
                area=new UiRect(area.X+item.X*dx,area.Y+item.Y*dy,item.Width*dx,item.Height*dy);
            }
            var hitArea=area;
            if (slot.Properties.ContainsKey("NueTrade"))
            {
                float inset=Math.Min(16*TradeLayout.S,slot.Bounds.Height*.4f);
                float factor=(slot.Bounds.Height-inset)/slot.Bounds.Height;
                area=area with {Y=slot.Bounds.Y+inset+(area.Y-slot.Bounds.Y)*factor,Height=area.Height*factor};
                if (item.Section=="gloves") hitArea=area;
            }
            // The hit area fills the allocated space. Only the artwork is letterboxed.
            float fit=Math.Min(area.Width/Math.Max(1,item.Width),area.Height/Math.Max(1,item.Height));
            bool diagonal=item.Section is "back" or "hip";
            const float angle=-36.87f*MathF.PI/180;
            if (diagonal)
            {
                float cos=MathF.Cos(angle),sin=Math.Abs(MathF.Sin(angle));
                fit=Math.Min(area.Width/(item.Width*cos+item.Height*sin),
                    area.Height/(item.Width*sin+item.Height*cos));
            }
            float w=item.Width*fit, h=item.Height*fit;
            var icon=new UiRect(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h);
            string prefix=name+"-";
            if (controls.Find(c=>c.Name==name) is not {} hit) continue;
            var original=hit.Bounds;
            for (int i=0;i<controls.Count;i++)
            {
                var c=controls[i];
                if (c.Name!=name && !c.Name.StartsWith(prefix,StringComparison.Ordinal)) continue;
                var target=hitArea;
                if (c.Name==name+"-icon")
                {
                    target=icon;
                    if (diagonal) c=c with {Properties=new Dictionary<string,string>(c.Properties)
                        {["ImageAngle"]=angle.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
                }
                else if (c.Name.StartsWith(prefix+"charge",StringComparison.Ordinal) &&
                         original.Width>0 && original.Height>0)
                {
                    float sx=area.Width/original.Width, sy=area.Height/original.Height;
                    var r=c.Bounds;
                    target=new UiRect(area.X+(r.X-original.X)*sx,area.Y+(r.Y-original.Y)*sy,
                        r.Width*sx,r.Height*sy);
                }
                controls[i]=c with {Bounds=target,Clip=c.Name==name+"-icon"?area:hitArea};
            }
        }
    }
}
