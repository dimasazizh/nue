using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host.Input;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Trading;
using Meitou.Simulation.Production;

namespace Nue.Unified;

internal readonly record struct ShopHeader(UiRect Screen,float Scale)
{
    private static readonly MethodInfo BaseScale=AccessTools.Method(NativeHud.Ui("Hud.HudComposer"),"ComputeBaseScale");
    private static readonly MethodInfo OverviewScale=AccessTools.Method(NativeHud.Ui("Hud.MeitouOverviewWindow"),"ResolveScale");
    private static readonly MethodInfo Rule=AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"),"Rule");
    private static readonly PropertyInfo UserScale=AccessTools.Property(typeof(Meitou.Modding.IMod).Assembly
        .GetType("Meitou.Game.PlayerInterface",true)!,"InterfaceScale");

    internal static ShopHeader Create(object player,float width,float height)
    {
        var scale=BaseScale.Invoke(null,[(int)width,(int)height,UserScale.GetValue(player)]);
        return new(new(0,0,width,height),(float)OverviewScale.Invoke(null,[width,height,scale])!);
    }

    internal void DrawSeparator(object canvas) =>
        Rule.Invoke(canvas,[Title.X,Title.Y+Title.Height+6*Scale,Title.Width,false]);

    internal static ShopHeader Current;
    internal UiRect Title=>new(12*Scale,8*Scale,Screen.Width-24*Scale,74*Scale);
    internal UiRect Body=>new(Title.X,Title.Y+Title.Height+14*Scale,Title.Width,Screen.Height-106*Scale);
}

internal static partial class EquipmentLayout
{
    private static readonly FieldInfo ShownSite=AccessTools.Field(NativeHud.Ui("ProductionWindows"),"ShownMachine");
    private static readonly MethodInfo MachineCaption=AccessTools.Method(NativeHud.Ui("ProductionWindows"),"MachineCaption");

    // Only the production screen paired with the player's inventory is modal.
    internal static string? ContainerScreen(object player)
    {
        if (Production.GetValue(player) is not {} production ||
            ShownSite.GetValue(production)==null) return null;
        return Linked.Invoke(production,null) as string;
    }

    internal static MachineSnapshot? Container(object player)
    {
        var site=ShownSite.GetValue(Production.GetValue(player)) as string;
        return NativeSubject.Session(player)?.CurrentSnapshot.Machines.FirstOrDefault(m=>m.Site==site);
    }

    internal static string ContainerName(object player,string id,MachineSnapshot machine)=>
        (string)MachineCaption.Invoke(Production.GetValue(player),[id,machine])!;

    // Production panels can have several independent inputs, fuel, output and
    // queue widgets. Transform them as a group so native actions stay attached.
    private static void MachinePanel(List<UiControl> controls,float s)
    {
        var side=new TradeLayout(true).Side;
        var source=controls.First(c=>c.Type=="Window").Bounds;
        if (source.Width<=0 || source.Height<=0) return;
        float fit=Math.Min(1,Math.Min((side.Width-20*s)/source.Width,(side.Height-20*s)/source.Height));
        float x=side.X+(side.Width-source.Width*fit)/2;
        UiRect Move(UiRect r)=>new(x+(r.X-source.X)*fit,side.Y+10*s+(r.Y-source.Y)*fit,r.Width*fit,r.Height*fit);
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            controls[i]=c with {Bounds=Move(c.Bounds),Clip=c.Clip is {} clip?Move(clip):null};
        }
    }

    // Use the native loot owner for both layout and painting. It stays fixed
    // when the player changes the selected squad member.
    internal static CharacterSnapshot? LootTarget(object player) =>
        OverviewInventory.LootOpen(player)
            ? Owner.Invoke(Inventory.GetValue(player),["loot"]) as CharacterSnapshot : null;

    // Keep native screens and transactions alive while replacing their layout.
    private static bool BarterDock(object player,string id,List<UiControl> controls)
    {
        var trade=Trading.GetValue(Trade.GetValue(player)) is true
            ? NativeSubject.Session(player)?.CurrentSnapshot.Trade : null;
        var loot=trade==null?LootTarget(player):null;
        var target=trade!=null?"trader":loot!=null?"loot":ContainerScreen(player);
        if (target==null || (id!=target && id is not ("inventory" or "bag") && (loot==null || id!="loot-bag")) ||
            Owner.Invoke(Inventory.GetValue(player),["inventory"]) is not CharacterSnapshot customer ||
            (trade==null && customer.ItemGrid==null) ||
            !controls.Any(c=>c.Type=="Window")) return false;

        float width=Convert.ToSingle(Width.GetValue(player)), height=Convert.ToSingle(Height.GetValue(player));
        var header=ShopHeader.Create(player,width,height);
        var area=header.Body;
        float s=InventoryPage.HeaderScale(area,header.Scale);
        if (s<=0) return false;
        ShopHeader.Current=header;
        TradeLayout.Area=area;
        TradeLayout.S=s;
        var machine=trade==null && loot==null?Container(player):null;
        if (trade==null && loot==null && machine==null) return false;
        if (id=="building") MachinePanel(controls,s);
        else if (id==target && loot==null) StockGrid(player,controls,customer,trade,s,id,machine);
        else if (!TradeDock(player,id,controls,barter:true)) return false;

        int root=controls.FindIndex(c=>c.Type=="Window");
        var window=controls[root];
        controls[root]=window with {Properties=new Dictionary<string,string>(window.Properties)
            {["NueBarter"]=trade?.Trader.ToString()??loot?.Id.ToString()??machine!.Site}};
        return true;
    }

    private static void StockGrid(object player,List<UiControl> controls,CharacterSnapshot customer,TradeView? trade,float s,string id,MachineSnapshot? machine)
    {
        var side=new TradeLayout(true).Side;
        var grid=new UiRect(side.X+10*s,side.Y+82*s,side.Width-20*s,side.Height-92*s);
        controls.RemoveAll(c=>c.Type!="Window" && c.Name is not ("backpack_content" or "ArrangeButton" or "ResearchButton") &&
            !c.Name.StartsWith(machine==null?"trade-item-":"machine-item-",StringComparison.Ordinal));
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            if (c.Type=="Window")
                controls[i]=c with {Bounds=side,Clip=side,Pickable=false};
            else if (c.Name is "ArrangeButton" or "ResearchButton")
            {
                var button=new UiRect(grid.X+grid.Width-(c.Name=="ResearchButton"?232:112)*s,side.Y,112*s,32*s);
                controls[i]=c with {Bounds=button,Clip=button};
            }
        }
        InventoryPage.Grid(player,id,controls,customer,grid,s,trade?.Trader,machine?.Site);
    }
}

internal static partial class OverviewInventory
{
    internal static void CloseBarter(object player,string id)=>Close.Invoke(Screens.GetValue(player),[id]);

    private static readonly MethodInfo? SetCameraAction=AccessTools.Method(typeof(ActionState),"Set",
        [typeof(InputAction),typeof(bool),typeof(bool),typeof(bool)]);

    // Keep map navigation and shortcuts active while suppressing camera orbit.
    private static void BlockShopActions(InputBindings __instance,ref ActionState __result)
    {
        if (currentPlayer is not {} player || !CaptureCamera ||
            NativeSubject.Session(player) is not {} session || session.Bindings!=__instance) return;
        session.Camera.Strategy.EdgePointer=null;
        if (TradeOpen(player) || Motion.Closing(player)) __result=ActionState.None;
        else if (__result.Held(InputAction.Orbit) || __result.Pressed(InputAction.Orbit) || __result.Released(InputAction.Orbit))
            SetCameraAction?.Invoke(__result,[InputAction.Orbit,false,false,false]);
    }

    private static void CaptureTradeInput(object __instance,ref bool __result)
    {
        if (TradeOpen(__instance) || Motion.Closing(__instance)) __result=true;
    }

    private static void CaptureOverviewPointer(object __instance,ref bool __result)
    {
        if (OpenOverview(__instance) || TradeOpen(__instance) || Motion.Closing(__instance)) __result=true;
    }

    private static readonly PropertyInfo Hotkeys=AccessTools.Property(typeof(Meitou.Modding.IMod).Assembly
        .GetType("Meitou.Game.PlayerInterface",true)!,"GameHotkeys");
    private static readonly MethodInfo HotkeyBound=AccessTools.Method(Hotkeys.PropertyType,"Bound",
        [typeof(InputAction),typeof(Binding),typeof(KeyModifiers)]);

    private static bool StopTradeWorldAction(object __instance,MethodBase __originalMethod,object[] __args,ref bool __result)
    {
        if (!TradeOpen(__instance))
        {
            if (!Motion.Closing(__instance)) return true;
            // Let window keys reverse the close. The Key overload delegates
            // to the Binding overload, which also dispatches a squad order.
            if (__originalMethod.Name=="WindowHotkey" &&
                (__args.Length==1 || HotkeyBound.Invoke(Hotkeys.GetValue(__instance),
                    [InputAction.ChangeSquad,__args[0],__args[1]]) is not true))
                return true;
        }
        __result=true;
        return false;
    }

    private static readonly System.Reflection.FieldInfo ShopAtlas=AccessTools.Field(NativeHud.Ui("Hud.HudComposer"),"_portraitAtlas"),
        ShopAtlasWidth=AccessTools.Field(NativeHud.Ui("Hud.HudComposer"),"_portraitAtlasW"),
        ShopAtlasHeight=AccessTools.Field(NativeHud.Ui("Hud.HudComposer"),"_portraitAtlasH");

    internal static void LoadShopPortraits(object player)
    {
        if (Composer.GetValue(player) is not {} hud) return;
        NativeInventory.LoadPortraits(player,ShopAtlas.GetValue(hud),
            (int)ShopAtlasWidth.GetValue(hud)!,(int)ShopAtlasHeight.GetValue(hud)!);
    }
}

internal sealed partial class NativeInventory
{
    private static readonly MethodInfo MachineDraw=AccessTools.Method(NativeHud.Ui("Hud.MeitouInventoryWindows"),"DrawScreen");
    private static void DrawMachine(object canvas,object player,IReadOnlyList<UiControl> stock,float s)
    {
        var ptr=(Vector2)Pointer.GetValue(Input.GetValue(canvas))!;
        var hovered=stock.LastOrDefault(c=>c.Properties.ContainsKey("tooltip_item") &&
            c.Bounds.Contains(ptr.X,ptr.Y) && (c.Clip==null || c.Clip.Value.Contains(ptr.X,ptr.Y)))?.Properties["tooltip_item"];
        // Replay the original painter above the fullscreen backdrop.
        var panel=new List<UiControl>(stock.Count);
        foreach(var control in stock)
        {
            if (control.Name.EndsWith("-icon",StringComparison.Ordinal) && flights.ContainsKey(control.Name[..^5])) continue;
            if (control.Properties.ContainsKey("tooltip_item") && stackPulse.ContainsKey(control.Name)) continue;
            panel.Add(control);
        }
        int i=panel.FindIndex(c=>c.Type=="Window");
        var props=new Dictionary<string,string>(panel[i].Properties);
        props.Remove("NueBarter");
        panel[i]=panel[i] with {Properties=props};
        MachineDraw.Invoke(null,[canvas,player,"building",panel,ptr,s,pageDark,pageQuality,HoverFx?null:hovered]);
        foreach(var control in stock)
            if (control.Properties.ContainsKey("tooltip_item"))
            {
                ItemGlow(canvas,player,control,hovered,s,false);
                if (stackPulse.ContainsKey(control.Name))
                    PaintMethods.Text.Invoke(null,[canvas,control,false,QuantityScale(control,s)]);
            }
    }

    private const ulong ShopSearch=0x4e55b810UL;
    private static string shopQuery="";
    private static string? shopId;
    private static object? shopInput;

    private static void ResetShop()
    {
        if (shopInput!=null && Editing.GetValue(shopInput) is ulong active && active==ShopSearch)
            BlurSearch.Invoke(shopInput,null);
        shopInput=null;
        shopId=null;
        OverviewInventory.ShopOverride=null;
        shopQuery="";
        ResetTradePicker();
    }

    private static bool ShopSelector(object canvas,object player,CharacterSnapshot customer,TradeView? trade,CharacterSnapshot? loot)
    {
        OverviewInventory.LoadShopPortraits(player);
        var snapshot=NativeSubject.Session(player)!.CurrentSnapshot;
        // GoodsOf contains the sellers in reach of this particular trader.
        var available=snapshot.Characters.Where(c=>c.Id!=loot?.Id && (trade==null?c.IsPlayer:trade.GoodsOf.ContainsKey(c.Id)) &&
            c.Body is not {Dead:true}).ToDictionary(c=>c.Id);
        available[customer.Id]=customer;
        var members=snapshot.PlayerSquads.SelectMany(g=>g.Members).Append(customer.Id)
            .Distinct().Where(available.ContainsKey).Select(id=>available[id]).ToArray();
        int current=Array.FindIndex(members,c=>c.Id==customer.Id);
        int change=TradeSelector(canvas,customer,customer.Name,current,members.Length);
        OverviewInventory.MultiHeader(player,canvas,members,customer,loot,true,snapshot.Held!=null || trade?.Held!=null,
            storage:trade==null && loot==null);
        var roster=members;
        members=members.Where(m=>!OverviewInventory.More.Any(p=>p.Member.Id==m.Id)).ToArray();
        current=Array.FindIndex(members,c=>c.Id==customer.Id);
        if (snapshot.Held!=null || trade?.Held!=null || change!=0)
        {
            ResetTradePicker();
            if (snapshot.Held==null && trade?.Held==null && members.Length>1)
                TradeSelect(player,members[(current+members.Length+change)%members.Length]);
            return false;
        }
        return TradePicker(canvas,player,roster,c=>c.Name,customer,null,(_,member)=>
        {
            if (member.Id!=customer.Id) TradeSelect(player,member);
        });
    }

    private static void StockSearch(object canvas,object player,TradeView? trade,MachineSnapshot? machine,IReadOnlyList<UiControl> controls,UiRect side,float s)
    {
        var box=new UiRect(side.X+10*s,side.Y+40*s,side.Width-52*s,32*s);
        shopInput=Input.GetValue(canvas);
        if (SearchField(canvas,ShopSearch,box,shopQuery,s) is string result) shopQuery=result.Trim();
        bool editing=Editing.GetValue(shopInput) is ulong active && active==ShopSearch;
        string term=editing?(string)Buffer.GetValue(shopInput)!:shopQuery;
        if (!editing && term.Length==0) Caption(canvas,machine==null?"Search stock":"Search items",box,13*s);
        if (InventoryButton(canvas,ShopSearch+1,box with {X=box.X+box.Width+2*s,Width=30*s},"X",false))
        {
            if (editing) BlurSearch.Invoke(shopInput,null);
            shopQuery=term="";
        }
        if (string.IsNullOrWhiteSpace(term))
        {
            IlluminateMatches(canvas,controls,null,s);
            return;
        }
        var matches=new HashSet<string>();
        if (machine?.Storage is {} storage)
        {
            foreach(var item in storage.Items)
            {
                string name=(string?)ItemName.Invoke(player,[item.Record,item.Name,item.ModTag])??item.Name;
                if (name.Contains(term,StringComparison.OrdinalIgnoreCase)) matches.Add($"machine-item-{item.Index}");
            }
        }
        else if (trade!=null)
        {
            foreach(var item in trade.Stock)
            {
                string name=(string?)ItemName.Invoke(player,[item.Record,item.Name,item.ModTag])??item.Name;
                if (name.Contains(term,StringComparison.OrdinalIgnoreCase)) matches.Add($"trade-item-{item.Index}");
            }
        }
        IlluminateMatches(canvas,controls,matches,s);
    }

    private static bool DrawBarter(object canvas,object player)
    {
        var trade=frames.ContainsKey("trader")?NativeSubject.Session(player)?.CurrentSnapshot.Trade:null;
        var loot=trade==null?EquipmentLayout.LootTarget(player):null;
        var id=trade!=null?"trader":loot!=null?"loot":EquipmentLayout.ContainerScreen(player);
        if (id==null || !frames.TryGetValue(id,out var stock)) return false;
        var machine=trade==null && loot==null?EquipmentLayout.Container(player):null;
        string? key=trade?.Trader.ToString()??loot?.Id.ToString()??machine?.Site;
        if (key==null || stock.FirstOrDefault(c=>c.Type=="Window")?.Properties.GetValueOrDefault("NueBarter")!=key ||
            Owner.Invoke(Inventory.GetValue(player),["inventory"]) is not CharacterSnapshot customer) return false;

        InventoryPage.Barter=InventoryPage.Active=true;
        if (shopId!=key)
        {
            ResetShop();
            ResetRoster();
            shopId=key;
        }
        float s=TradeLayout.S;
        var area=TradeLayout.Area;
        var (screen,headerScale)=ShopHeader.Current;
        OverviewInventory.Motion.Begin(canvas,player,true);
        Meter.Invoke(Renderer.GetValue(canvas),[screen,new Vector4(.10f,.085f,.075f,1),0f,null,0f,0f]);
        OverviewInventory.Motion.Sands(canvas,player,screen,Preferences.Current.Background);
        NativeArtwork.OverviewDrawing=true;
        OverviewInventory.Motion.Foreground();

        var titleRow=ShopHeader.Current.Title;
        NativeArtwork.SetPlayer(player);
        NativeArtwork.Skin(canvas)?.Metal(titleRow);
        BackgroundIcon(canvas,player,titleRow with {Width=titleRow.Height},true);
        TabTitle(canvas,titleRow,id switch {"loot"=>"LOOT","trader"=>"TRADE","bench"=>"RESEARCH BENCH","storage"=>"STORAGE",_=>"PRODUCTION"},headerScale);
        ShopHeader.Current.DrawSeparator(canvas);
        var close=new UiRect(area.X+area.Width-42*headerScale,titleRow.Y+18*headerScale,42*headerScale,38*headerScale);
        if (InventoryButton(canvas,0x4e55b801UL,close,"X",false))
            OverviewInventory.CloseBarter(player,id);
        SelectorPanel(canvas);
        var left=new TradeLayout(false).Side;
        var right=new TradeLayout(true).Side;
        bool wasSearching=quickSearch;
        bool expanded=ShopSelector(canvas,player,customer,trade,loot);
        if (!wasSearching && !quickSearch && trade!=null)
        {
            Caption(canvas,$"MONEY   c.{trade.PlayerMoney:N0}",TradeLayout.Count>2?titleRow with {X=titleRow.X+titleRow.Width*.15f,Width=titleRow.Width*.23f}:new(left.X+386*s,area.Y,left.Width-386*s,44*s),16*s);
            Caption(canvas,$"MONEY   c.{trade.ShopMoney:N0}",new(right.X,area.Y,right.Width*.5f,44*s),16*s);
            Caption(canvas,trade.TraderName,new(right.X+right.Width*.5f,area.Y,right.Width*.5f-8*s,44*s),18*s);
        }
        if (expanded) return true;
        if (loot!=null && !wasSearching && !quickSearch)
            Caption(canvas,loot.Name,new(right.X,area.Y,right.Width,44*s),18*s);
        if (machine!=null && !wasSearching && !quickSearch)
            Caption(canvas,EquipmentLayout.ContainerName(player,id,machine),new(right.X,area.Y,right.Width,44*s),18*s);

        TradePanels(canvas,player,customer,loot,frames.Select(pair=>(pair.Key,pair.Value)),s,id,key);
        if (id=="building") DrawMachine(canvas,player,stock,s);
        else if (loot==null)
        {
            string title=trade?.RestockHours is float hours ? $"STOCK    Restock in {hours:0.#} h" : "STOCK";
            if (machine!=null) title=machine.StorageLimitName is {Length:>0} limit?limit:"CONTENTS";
            if (machine is {StorageCapacity:>0})
            {
                title+=$"    Max capacity {machine.StorageCapacity:N0}";
                if (machine.Storage?.Items.FirstOrDefault()?.Quantity>=machine.StorageCapacity) title+=" (Full)";
            }
            GridTitle(canvas,title,new(right.X+10*s,right.Y,right.Width-(id=="bench"?264:144)*s,32*s),s);
            PaintCells(canvas,player,id,stock,s);
            StockSearch(canvas,player,trade,machine,stock,right,s);
        }
        TradePreview(canvas,customer,loot);
        TradeShortcuts(canvas,player,id,customer,loot);
        return true;
    }
}
