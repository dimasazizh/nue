using System.Numerics;
using HarmonyLib;
using Meitou.Game.Host.Input;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Trading;

namespace Nue.Unified;

internal readonly record struct ShopHeader(UiRect Screen,float Scale)
{
    internal static ShopHeader Current;
    internal UiRect Title=>new(12*Scale,8*Scale,Screen.Width-24*Scale,74*Scale);
    internal UiRect Body=>new(Title.X,Title.Y+Title.Height+14*Scale,Title.Width,Screen.Height-106*Scale);
}

internal static partial class EquipmentLayout
{
    // Keep the native trader and customer screens open. Only replace their geometry
    // and painting, so hit tests, prices and item transactions stay with Meitou.
    private static bool BarterDock(object player,string id,List<UiControl> controls)
    {
        if (Trading.GetValue(Trade.GetValue(player)) is not true ||
            NativeSubject.Session(player)?.CurrentSnapshot.Trade is not {} trade ||
            Owner.Invoke(Inventory.GetValue(player),["inventory"]) is not CharacterSnapshot {ItemGrid:not null} customer ||
            !controls.Any(c=>c.Type=="Window")) return false;

        float width=Convert.ToSingle(Width.GetValue(player)), height=Convert.ToSingle(Height.GetValue(player));
        float headerScale=Convert.ToSingle(Scale.GetValue(player));
        var header=new ShopHeader(new(0,0,width,height),headerScale);
        var area=header.Body;
        float s=InventoryPage.HeaderScale(area,headerScale);
        if (s<=0) return false;
        ShopHeader.Current=header;
        TradeLayout.Area=area;
        TradeLayout.S=s;
        if (id=="trader") StockGrid(player,controls,customer,trade,s);
        else if (!TradeDock(player,id,controls,barter:true)) return false;

        int root=controls.FindIndex(c=>c.Type=="Window");
        var window=controls[root];
        controls[root]=window with {Properties=new Dictionary<string,string>(window.Properties)
            {["NueBarter"]=trade.Trader.ToString()}};
        return true;
    }

    private static void StockGrid(object player,List<UiControl> controls,CharacterSnapshot customer,TradeView trade,float s)
    {
        var side=new TradeLayout(true).Side;
        var grid=new UiRect(side.X+10*s,side.Y+82*s,side.Width-20*s,side.Height-92*s);
        controls.RemoveAll(c=>c.Type!="Window" && c.Name is not ("backpack_content" or "ArrangeButton") &&
            !c.Name.StartsWith("trade-item-",StringComparison.Ordinal));
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            if (c.Type=="Window")
                controls[i]=c with {Bounds=side,Clip=side,Pickable=false};
            else if (c.Name=="ArrangeButton")
            {
                var button=new UiRect(grid.X+grid.Width-112*s,side.Y,112*s,32*s);
                controls[i]=c with {Bounds=button,Clip=button};
            }
        }
        InventoryPage.Grid(player,"trader",controls,customer,grid,s,trade.Trader);
    }
}

internal static partial class OverviewInventory
{
    internal static void CloseBarter(object player)=>Close.Invoke(Screens.GetValue(player),["trader"]);

    // Kit has already processed UI events. Suppress the remaining world actions
    // and edge pan without clearing modifiers needed by native item transfers.
    private static void BlockShopActions(InputBindings __instance,ref ActionState __result)
    {
        if (currentPlayer is not {} player || !TradeOpen(player) ||
            NativeSubject.Session(player) is not {} session || session.Bindings!=__instance) return;
        session.Camera.Strategy.EdgePointer=null;
        __result=ActionState.None;
    }

    private static void CaptureTradeInput(object __instance,ref bool __result)
    {
        if (TradeOpen(__instance)) __result=true;
    }

    private static bool StopTradeWorldAction(object __instance,ref bool __result)
    {
        if (!TradeOpen(__instance)) return true;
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
    private const ulong ShopSearch=0x4e55b810UL;
    private static string shopQuery="";
    private static CharacterId? shopId;
    private static object? shopInput;

    private static void ResetShop()
    {
        if (shopInput!=null && Editing.GetValue(shopInput) is ulong active && active==ShopSearch)
            BlurSearch.Invoke(shopInput,null);
        shopInput=null;
        shopId=null;
        shopQuery="";
        ResetTradePicker();
    }

    private static bool ShopSelector(object canvas,object player,CharacterSnapshot customer,TradeView trade)
    {
        OverviewInventory.LoadShopPortraits(player);
        var snapshot=NativeSubject.Session(player)!.CurrentSnapshot;
        // GoodsOf contains the sellers in reach of this particular trader.
        var available=snapshot.Characters.Where(c=>trade.GoodsOf.ContainsKey(c.Id) &&
            !c.Animal && c.Body is not {Dead:true}).ToDictionary(c=>c.Id);
        available[customer.Id]=customer;
        var members=snapshot.PlayerSquads.SelectMany(g=>g.Members).Append(customer.Id)
            .Distinct().Where(available.ContainsKey).Select(id=>available[id]).ToArray();
        int current=Array.FindIndex(members,c=>c.Id==customer.Id);
        int change=TradeSelector(canvas,customer,customer.Name,current,members.Length);
        if (snapshot.Held!=null || trade.Held!=null || change!=0)
        {
            ResetTradePicker();
            if (snapshot.Held==null && trade.Held==null && members.Length>1)
                TradeSelect(player,members[(current+members.Length+change)%members.Length]);
            return false;
        }
        return TradePicker(canvas,members,c=>c.Name,customer,null,(_,member)=>
        {
            if (member.Id!=customer.Id) TradeSelect(player,member);
        });
    }

    private static void StockSearch(object canvas,object player,TradeView trade,IReadOnlyList<UiControl> controls,UiRect side,float s)
    {
        var box=new UiRect(side.X+10*s,side.Y+40*s,side.Width-52*s,32*s);
        shopInput=Input.GetValue(canvas);
        if (SearchField(canvas,ShopSearch,box,shopQuery,s) is string result) shopQuery=result.Trim();
        bool editing=Editing.GetValue(shopInput) is ulong active && active==ShopSearch;
        string term=editing?(string)Buffer.GetValue(shopInput)!:shopQuery;
        if (!editing && term.Length==0) Caption(canvas,"Search stock",box,13*s);
        if (InventoryButton(canvas,ShopSearch+1,box with {X=box.X+box.Width+2*s,Width=30*s},"X",false))
        {
            if (editing) BlurSearch.Invoke(shopInput,null);
            shopQuery="";
            return;
        }
        if (string.IsNullOrWhiteSpace(term)) return;
        var matches=new HashSet<string>();
        foreach(var item in trade.Stock)
        {
            string name=(string?)ItemName.Invoke(player,[item.Record,item.Name,item.ModTag])??item.Name;
            if (name.Contains(term,StringComparison.OrdinalIgnoreCase)) matches.Add($"trade-item-{item.Index}");
        }
        var renderer=Renderer.GetValue(canvas);
        foreach(var c in controls)
        {
            if (!c.Properties.ContainsKey("TradeItem") || c.Pickable!=true) continue;
            var visible=c.Clip is {} clip?c.Bounds.Intersect(clip):c.Bounds;
            if (visible.Width<=0 || visible.Height<=0) continue;
            if (matches.Contains(c.Name))
                Meter.Invoke(renderer,[visible,new Vector4(1,.72f,.2f,.16f),1f,new Vector4(1,.78f,.3f,1),2*s,0f]);
            else Meter.Invoke(renderer,[visible,new Vector4(0,0,0,.58f),0f,null,0f,0f]);
        }
    }

    private static bool DrawBarter(object canvas,object player)
    {
        if (!frames.TryGetValue("trader",out var stock) ||
            NativeSubject.Session(player)?.CurrentSnapshot.Trade is not {} trade ||
            stock.FirstOrDefault(c=>c.Type=="Window")?.Properties.GetValueOrDefault("NueBarter")!=trade.Trader.ToString() ||
            Owner.Invoke(Inventory.GetValue(player),["inventory"]) is not CharacterSnapshot customer) return false;

        InventoryPage.Barter=InventoryPage.Active=true;
        if (shopId!=trade.Trader)
        {
            ResetShop();
            ResetRoster();
            shopId=trade.Trader;
        }
        float s=TradeLayout.S;
        var area=TradeLayout.Area;
        var (screen,headerScale)=ShopHeader.Current;
        Meter.Invoke(Renderer.GetValue(canvas),[screen,new Vector4(.10f,.085f,.075f,1),0f,null,0f,0f]);
        if (Preferences.Current.Background) NativeArtwork.Sands(canvas,player,screen);

        var titleRow=ShopHeader.Current.Title;
        BackgroundIcon(canvas,player,titleRow with {Width=titleRow.Height},true);
        TabTitle(canvas,titleRow,"TRADE",headerScale);
        var close=new UiRect(area.X+area.Width-42*headerScale,titleRow.Y+18*headerScale,42*headerScale,38*headerScale);
        if (InventoryButton(canvas,0x4e55b801UL,close,"X",false))
            OverviewInventory.CloseBarter(player);
        SelectorPanel(canvas);
        var left=new TradeLayout(false).Side;
        var right=new TradeLayout(true).Side;
        bool wasSearching=quickSearch;
        bool expanded=ShopSelector(canvas,player,customer,trade);
        if (!wasSearching && !quickSearch)
        {
            Caption(canvas,$"MONEY   c.{trade.PlayerMoney:N0}",new(left.X+346*s,area.Y,left.Width-346*s,44*s),16*s);
            Caption(canvas,$"MONEY   c.{trade.ShopMoney:N0}",new(right.X,area.Y,right.Width*.5f,44*s),16*s);
            Caption(canvas,trade.TraderName,new(right.X+right.Width*.5f,area.Y,right.Width*.5f-8*s,44*s),18*s);
        }
        if (expanded) return true;

        string title=trade.RestockHours is float hours ? $"STOCK    Restock in {hours:0.#} h" : "STOCK";
        GridTitle(canvas,title,new(right.X+10*s,right.Y,right.Width-144*s,32*s),s);
        BeginTradeBorders();
        if (frames.TryGetValue("inventory",out var inventory))
            TradeCells(canvas,player,"inventory",inventory,s,customer.Id);
        if (frames.TryGetValue("bag",out var bag))
            TradeCells(canvas,player,"bag",bag,s,customer.Id);
        PaintCells(canvas,player,"trader",stock,s);
        StockSearch(canvas,player,trade,stock,right,s);
        TradePreview(canvas,customer,null);
        return true;
    }
}
