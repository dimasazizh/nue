using Meitou.Localisation;
using Meitou.Simulation;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    // Keep the native tab numbers stable for hotkeys, mods and optional multiplayer tabs.
    private const int Tab = 9;
    private static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
    private static readonly FieldInfo Screens = AccessTools.Field(Player,"FaithfulScreens");
    private static readonly Type Host = Screens.FieldType;
    private static readonly MethodInfo Open = AccessTools.Method(Host,"Open",[typeof(string)]);
    private static readonly MethodInfo Close = AccessTools.Method(Host,"Close",[typeof(string)]);
    private static readonly MethodInfo SetTab = AccessTools.Method(Host,"SetTab");
    private static readonly MethodInfo GetTab = AccessTools.Method(Host,"GetTab");
    private static readonly FieldInfo Stack = AccessTools.Field(Host,"_open");
    private static readonly PropertyInfo Inventory = AccessTools.Property(Player,"InventoryWindows");
    private static readonly MethodInfo CloseInventory = AccessTools.Method(Inventory.PropertyType,"CloseCharacterWindow");
    private static readonly MethodInfo Owner = AccessTools.Method(Inventory.PropertyType,"InventoryOwner");
    private static readonly PropertyInfo LastFrame=AccessTools.Property(Host,"LastFrame");
    private static readonly Type Frame=LastFrame.PropertyType.GetGenericArguments()[0];
    private static readonly PropertyInfo FrameId=AccessTools.Property(Frame,"Id"), Controls=AccessTools.Property(Frame,"Controls");
    private static readonly MethodInfo Register = AccessTools.Method(NativeHud.Ui("Kit.KitInput"),"RegisterOverlayHitArea");
    private static bool shared, splitOverlay, waitingForOwner;
    private static UiRect inventoryBounds;
    private static object? currentPlayer;

    // Leave tutorial progression alone. Covered controls must not capture overview clicks.
    private static readonly FieldInfo TutorialOwner=AccessTools.Field(
        AccessTools.Property(Player,"TutorialWindow").PropertyType,"<player>P");
    private static bool ShowTutorial(object __instance)
    {
        var player=TutorialOwner.GetValue(__instance);
        // The overview can still be drawing its closing fade after leaving the stack.
        return !ReferenceEquals(player,lastPlayer) &&
            !((List<string>)Stack.GetValue(Screens.GetValue(player))!).Contains("overview");
    }

    private static bool includeInventory;
    internal static void Install(ModContext context,bool inventoryEnabled)
    {
        includeInventory=inventoryEnabled;
        if (includeInventory) InventoryPage.Install(context);
        var overview=NativeHud.Ui("Hud.MeitouOverviewWindow");
        HarmonyMethod Hook(string method)=>new(typeof(OverviewInventory),method);
        var tutorial=AccessTools.Property(Player,"TutorialWindow").PropertyType;
        foreach(string method in new[]{"AddTutorialPanel","AddTutorialHighlight"})
            context.Harmony.Patch(AccessTools.Method(tutorial,method),prefix:Hook(nameof(ShowTutorial)));
        context.Harmony.Patch(AccessTools.Method(overview,"ShownTabs"),postfix:Hook(nameof(Tabs)));
        context.Harmony.Patch(AccessTools.Method(overview,"DrawTabStrip"),prefix:Hook(nameof(SelectTab)),postfix:Hook(nameof(SwitchTab)));
        context.Harmony.Patch(AccessTools.Method(overview,"HeaderTitle"),prefix:Hook(nameof(Title)));
        context.Harmony.Patch(AccessTools.Method(overview,"DrawActiveTab"),prefix:Hook(nameof(Content)));
        context.Harmony.Patch(AccessTools.Method(overview,"Draw"),prefix:Hook(nameof(StartOverview)),postfix:Hook(nameof(EndOverview)));
        context.Harmony.Patch(AccessTools.Method(Player,"ToggleWindow",[typeof(string)]),prefix:Hook(nameof(ToggleSkills)));
        if (!includeInventory) return;
        context.Harmony.Patch(AccessTools.Method(Host,"Arrange"),prefix:Hook(nameof(OrderChildren)));
        context.Harmony.Patch(Register,prefix:Hook(nameof(AllowInventoryInput)));
    }

    private static void Tabs(List<(int Index,string Label)> __result)
    {
        int map=__result.FindIndex(t=>t.Index==0);
        if (map<0) return;
        __result.Insert(map,(SkillsTab,"Skills"));
        if (includeInventory)
        {
            __result.Insert(map,(TradeTab,"Trade"));
            __result.Insert(map,(Tab,"Inventory"));
        }
    }

    // Frame order is used both for painting and for reverse-order picking. Keep
    // the owner's children immediately above it even after a click raises it.
    private static void OrderChildren(List<string> ____open)
    {
        void Above(string parent,string child)
        {
            int p=____open.IndexOf(parent), c=____open.IndexOf(child);
            if (p<0 || c<0 || c>p) return;
            ____open.RemoveAt(c);
            ____open.Insert(p,child);
        }
        Above("inventory","bag");
        Above("loot","loot-bag");
        Above("inventory","limbs");
        Above("loot","limbs");
        if (shared)
        {
            Above("overview","inventory");
            if (TradeSlot!=null)
            {
                Above("overview",TradeSlot);
                Above(TradeSlot,TradeBag!);
            }
            Above("inventory","bag");
            Above("inventory","limbs");
        }
    }

    private static bool Selected(object host) => (int)GetTab.Invoke(host,["overview","TabsMain"])! is Tab or TradeTab;
    private static void Choose(object host,int tab) => SetTab.Invoke(host,["overview","TabsMain",tab]);

    internal static bool Begin(object player)
    {
        if (!ReferenceEquals(currentPlayer,player))
        {
            if (currentPlayer!=null) EndTrade(currentPlayer);
            currentPlayer=player;
            waitingForOwner=false;
            shared=false;
        }
        var host=Screens.GetValue(player)!;
        var open=(List<string>)Stack.GetValue(host)!;
        bool inventory=open.Contains("inventory"), overview=open.Contains("overview");
        bool linked=open.Any(id=>id is "loot" or "trader" or "storage" or "building" or "bench" || id.StartsWith("machine",StringComparison.Ordinal));
        if (!shared) inventoryBounds=default;
        if (shared && waitingForOwner && overview && Selected(host) && !linked)
        {
            if (Owner.Invoke(Inventory.GetValue(player),null)==null) return false;
            waitingForOwner=false;
            Open.Invoke(host,["inventory"]);
            return false;
        }
        if (shared && (!inventory || !overview || linked || !Selected(host)))
        {
            EndTrade(player);
            waitingForOwner=false;
            shared=false;
            if (overview && Selected(host)) Close.Invoke(host,["overview"]);
            if (inventory && !linked) CloseInventory.Invoke(Inventory.GetValue(player),null);
            return linked;
        }
        if (!shared && inventory && !linked && (!overview || open.IndexOf("inventory")>open.IndexOf("overview")))
        {
            if (!overview) Open.Invoke(host,["overview"]);
            Choose(host,Tab);
            shared=true;
        }
        return !shared;
    }

    internal static bool Embedded(object player) => shared && ReferenceEquals(player,currentPlayer);
    internal static void RecordBounds(UiRect bounds) => inventoryBounds=bounds;

    // Closing removes the native inventory frames immediately. Keep the last
    // display list only while the overview renderer applies its normal opacity.
    private static readonly List<(string Id,IReadOnlyList<UiControl> Controls)> lastPage=[];
    private static int lastTab=-1;
    private static object? lastPlayer;
    private static bool fading;
    internal static bool FadingInventory => fading && lastTab==Tab;

    internal static bool PendingFade(object player) =>
        lastTab==Tab && ReferenceEquals(lastPlayer,player) && lastPage.Count>0 &&
        !((List<string>)Stack.GetValue(Screens.GetValue(player))!).Contains("overview");

    private static void StartOverview(object player)
    {
        splitOverlay=shared;
        var host=Screens.GetValue(player)!;
        fading=ReferenceEquals(lastPlayer,player) && (lastTab==Tab || lastTab==SkillsTab)
            && !((List<string>)Stack.GetValue(host)!).Contains("overview");
    }

    private static void EndOverview(object player,bool __result)
    {
        splitOverlay=false;
        fading=false;
        if (!__result)
        {
            lastPage.Clear();
            lastTab=-1;
            lastPlayer=null;
            NativeInventory.ResetRoster();
        }
        if (!shared) return;
        var host=Screens.GetValue(player)!;
        if (((List<string>)Stack.GetValue(host)!).Contains("overview")) return;
        EndTrade(player);
        shared=false;
        waitingForOwner=false;
        CloseInventory.Invoke(Inventory.GetValue(player),null);
    }

    private static void SelectTab(object player,ref int activeTab)
    {
        splitOverlay=false;
        if (fading) activeTab=lastTab;
        else if (SkillsSelected(player)) activeTab=SkillsTab;
        else if (shared) activeTab=TradingPage?TradeTab:Tab;
    }

    private static void SwitchTab(object player,int __result)
    {
        if (fading) return;
        if (includeInventory && __result==Tab && (lastTab!=Tab || !ReferenceEquals(lastPlayer,player)))
            NativeInventory.ResetInspector();
        if (__result!=TradeTab && TradingPage) EndTrade(player);
        if (__result==TradeTab && lastTab!=TradeTab)
        {
            NativeInventory.ResetRoster();
            Close.Invoke(Screens.GetValue(player),["limbs"]);
        }
        lastPlayer=player;
        lastTab=__result;
        if (lastTab!=Tab) lastPage.Clear();
        var host=Screens.GetValue(player)!;
        if (__result is Tab or TradeTab && !shared)
        {
            shared=true;
            waitingForOwner=Owner.Invoke(Inventory.GetValue(player),null)==null;
            if (!waitingForOwner) Open.Invoke(host,["inventory"]);
        }
        else if (__result is not (Tab or TradeTab) && shared)
        {
            waitingForOwner=false;
            shared=false;
            CloseInventory.Invoke(Inventory.GetValue(player),null);
        }
    }

    private static bool Title(object player,ref string __result)
    {
        if (fading ? lastTab==SkillsTab : SkillsSelected(player))
        {
            __result=SkillsTitle(player);
            return false;
        }
        if (!shared && !FadingInventory) return true;
        __result="Inventory";
        return false;
    }

    private static bool Content(object canvas,object player,int activeTab,UiRect contentR,float s)
    {
        if (includeInventory && activeTab==TradeTab)
        {
            DrawTrade(canvas,player,contentR,s);
            return false;
        }
        if (activeTab!=SkillsTab && (activeTab!=Tab || !includeInventory))
        {
            NativeInventory.ResetRoster();
            return true;
        }
        float unit=InventoryPage.HeaderScale(contentR,s);
        if (unit<=0) return false;
        if (activeTab==Tab) InventoryPage.SetContent(contentR,s);
        var selected=(IReadOnlyList<CharacterSnapshot>)Skills.Selected.Invoke(player,null)!;
        if (NativeInventory.Roster(canvas,player,selected,contentR,unit,activeTab,fading,
            member=>(string?)Skills.Name.Invoke(player,[member,ShownPlace.Panel]) ?? member.Name)) return false;
        var body=contentR with {Y=contentR.Y+48*unit,Height=contentR.Height-48*unit};
        if (activeTab==SkillsTab)
        {
            DrawSkills(canvas,player,body,s);
            return false;
        }
        if (waitingForOwner)
        {
            NativeHud.Tab(canvas,0x4e55454d,body with {Height=36*unit},"Select a character to view inventory",false);
            return false;
        }
        if (Owner.Invoke(Inventory.GetValue(player),null) is CharacterSnapshot owner)
            NativeInventory.Details(canvas,player,owner,body with {Height=44*unit},unit);
        if (!fading)
        {
            lastPage.Clear();
            foreach(var frame in (System.Collections.IEnumerable)LastFrame.GetValue(Screens.GetValue(player))!)
            {
                if (FrameId.GetValue(frame) is string id && id is "inventory" or "bag" or "limbs" &&
                    Controls.GetValue(frame) is IReadOnlyList<UiControl> controls)
                    lastPage.Add((id,controls));
            }
        }
        foreach(var frame in lastPage)
            NativeInventory.PageControls(canvas,player,frame.Id,frame.Controls);
        NativeInventory.FinishPage(canvas,player);
        return false;
    }

    // A fullscreen Kit overlay otherwise consumes clicks before native inventory
    // picking. Keep the surrounding area covered, with the item grid exposed.
    private static bool AllowInventoryInput(object __instance,UiRect __0)
    {
        if (FadingInventory) return false;
        if (!splitOverlay || __0.X!=0 || __0.Y!=0 || inventoryBounds.Width<=0) return true;
        splitOverlay=false;
        var r=inventoryBounds;
        void Cover(float x,float y,float w,float h)
        {
            if (w>0 && h>0) Register.Invoke(__instance,[new UiRect(x,y,w,h)]);
        }
        Cover(0,0,__0.Width,r.Y);
        Cover(0,r.Y,r.X,r.Height);
        Cover(r.X+r.Width,r.Y,__0.Width-r.X-r.Width,r.Height);
        Cover(0,r.Y+r.Height,__0.Width,__0.Height-r.Y-r.Height);
        return false;
    }
}
