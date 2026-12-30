using Meitou.Localisation;
using System.Numerics;
using Meitou.Simulation.Items;
using Meitou.Simulation.Session;
using Meitou.Simulation;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    // Reserve 0..9 for Meitou, including hidden Clan, Market and Plots tabs.
    // These IDs are independent of the display order in Tabs().
    private const int SkillsTab = 10;
    private const int TradeTab = 11;
    private const int Tab = 12;
    private static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
    private static readonly FieldInfo Screens = AccessTools.Field(Player,"FaithfulScreens");
    private static readonly Type Host = Screens.FieldType;
    private static readonly MethodInfo Open = AccessTools.Method(Host,"Open",[typeof(string)]);
    private static readonly MethodInfo Close = AccessTools.Method(Host,"Close",[typeof(string)]);
    private static readonly MethodInfo SetTab = AccessTools.Method(Host,"SetTab");
    private static readonly MethodInfo GetTab = AccessTools.Method(Host,"GetTab");
    private static readonly FieldInfo Stack = AccessTools.Field(Host,"_open");
    private static readonly PropertyInfo Inventory = AccessTools.Property(Player,"InventoryWindows");
    private static readonly MethodInfo SendInventory=AccessTools.Method(Player,"Say",[typeof(SimCommand)]);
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
        return !Motion.Holds(player) && !BarterOpen(player) && !ReferenceEquals(player,lastPlayer) &&
            !((List<string>)Stack.GetValue(Screens.GetValue(player))!).Contains("overview");
    }

    private static readonly MethodInfo MenuPause=AccessTools.Method(Player,"UpdateMenuPause");
    private static SimulationClock? pausedClock;
    private static SimulationClock.SpeedState previousSpeeds;
    private static UiRect trash;
    internal static bool OpenOverview(object player) =>
        ((List<string>)Stack.GetValue(Screens.GetValue(player))!).Contains("overview");

    private static void PauseOverview(object __instance)
    {
        if (NativeSubject.Session(__instance) is not Meitou.Game.Host.WorldSession session) return;
        var clock=session.Simulation;
        if (ShouldPause(__instance))
        {
            // Capture once across tab changes, including zero speed and the resume speed.
            if (pausedClock!=clock)
            {
                previousSpeeds=clock.SaveSpeeds();
                pausedClock=clock;
            }
            session.MenuPauseRequested=true;
        }
        else if (pausedClock==clock)
        {
            // UpdateMenuPause has already accounted for any other open menus.
            clock.RestoreSpeeds(previousSpeeds);
            pausedClock=null;
        }
    }

    // The overlay pass restores Kit input after the underlying HUD has drawn.
    private static bool TradeOpen(object player) => BarterOpen(player) ||
        (TradingPage && ReferenceEquals(player,currentPlayer) && OpenOverview(player));
    private static bool ShouldPause(object player) => TradeOpen(player) || settings.PauseOverview && OpenOverview(player);

    private static void SyncPause(object player)
    {
        if (NativeSubject.Session(player) is Meitou.Game.Host.WorldSession session &&
            ShouldPause(player) != (pausedClock==session.Simulation))
            MenuPause.Invoke(player,null);
    }
    internal static bool LootOpen(object player)
    {
        var open=(List<string>)Stack.GetValue(Screens.GetValue(player))!;
        return open.Contains("loot") && open.Contains("inventory");
    }

    internal static bool NativeInteractions=>includeInventory && settings.NativeInteractions;
    internal static bool NativeWindows=>NativeInteractions && !shared;
    private static bool BarterOpen(object? player) => includeInventory && !NativeInteractions && player!=null &&
        (((List<string>)Stack.GetValue(Screens.GetValue(player))!).Contains("trader") || LootOpen(player) || EquipmentLayout.ContainerScreen(player)!=null);
    internal static bool CoversHud => Motion.Holds(currentPlayer) || BarterOpen(currentPlayer) || lastPlayer!=null && OpenOverview(lastPlayer);
    private static bool CaptureCamera=>CoversHud || currentPlayer!=null && OpenOverview(currentPlayer);
    private static bool AllowCameraLook(ref bool __result)
    {
        if (!CaptureCamera) return true;
        __result=false;
        return false;
    }
    private static bool AllowHudPortrait() => !CoversHud;

    private static void BlockHud(ref bool blockedByWindow)
    {
        if (CoversHud) blockedByWindow=true;
    }

    private static readonly PropertyInfo Composer=AccessTools.Property(Player,"HudComposer");
    private static readonly MethodInfo OverlayAt=AccessTools.Method(NativeHud.Ui("Hud.HudComposer"),"ContainsOverlay");
    private static void OnlyOverlay(object __instance,Vector2 p,ref bool __result)
    {
        if (__result && (BarterOpen(__instance) || Embedded(__instance) && OpenOverview(__instance)))
            __result=OverlayAt.Invoke(Composer.GetValue(__instance),[p]) is true;
    }

    private static bool CaptureWorld(object __instance,ref bool __result)
    {
        if (!Motion.Holds(__instance) && !BarterOpen(__instance) && !OpenOverview(__instance)) return true;
        __result=true;
        return false;
    }

    internal static void DrawTrash(object canvas,object player,UiRect? target=null)
    {
        if (fading || lastTab!=Tab || !Embedded(player)) return;
        var box=target??InventoryPage.TrashTarget;
        if (box.Width<=0) return;
        var art=NativeInventory.TrashFeedback(canvas,player,box);
        if (NativeArtwork.Icon(canvas,player,art,"nue_trash.png",1f))
        {
            trash=box;
            NativeInventory.IconHint(canvas,box,"Release here to drop the item on the ground");
        }
    }

    private static readonly MethodInfo SayHeld=AccessTools.Method(Inventory.PropertyType,"SayHeld");
    private static readonly FieldInfo Held=AccessTools.Field(Inventory.PropertyType,"Held");
    private static bool PlaceItem(object __instance,Vector2 p)
    {
        if (NativeInventory.BlockLockedSwap(__instance,p) || NativeInventory.DropOnAvatar(__instance,p)) return false;
        if (lastPlayer is not {} player || !OpenOverview(player) || !Embedded(player) ||
            Inventory.GetValue(player)!=__instance || lastTab!=Tab || trash.Width<=0 ||
            !trash.Contains(p.X,p.Y) || Held.GetValue(__instance)==null ||
            NativeSubject.Session(player) is not {} session) return true;
        SayHeld.Invoke(__instance,[new DropHeld {Tick=session.CommandTick}]);
        NativeInventory.TrashDropped();
        Held.SetValue(__instance,null);
        return false;
    }

    private static bool includeInventory;
    internal static void Install(ModContext context,UnifiedMod.Options options)
    {
        settings=options;
        includeInventory=options.Inventory;
        if (includeInventory) InventoryPage.Install(context);
        var bar = NativeHud.Ui("PortraitBar");
        if (AccessTools.DeclaredMethod(bar, "PortraitWanted", Type.EmptyTypes) is {} wanted)
            context.Harmony.Patch(wanted, postfix: new HarmonyMethod(typeof(OverviewInventory), nameof(OverviewMembers)));
        else if (AccessTools.DeclaredMethod(bar, "EnsureMemberCache", [typeof(bool)]) is {} cache)
            context.Harmony.Patch(cache, transpiler: new HarmonyMethod(typeof(OverviewInventory), nameof(IncludeSquadPortraits)));
        else
            context.Log("NUE could not locate the portrait cache. Using native portrait selection.");
        var overview=NativeHud.Ui("Hud.MeitouOverviewWindow");
        HarmonyMethod Hook(string method)=>new(typeof(OverviewInventory),method);
        if (includeInventory) context.Harmony.Patch(Owner,postfix:Hook(nameof(KeepVendorLead)));
        if (includeInventory) context.Harmony.Patch(SendInventory,prefix:Hook(nameof(IncludeVendorLead)));
        var tutorial=AccessTools.Property(Player,"TutorialWindow").PropertyType;
        foreach(string method in new[]{"AddTutorialPanel","AddTutorialHighlight"})
            context.Harmony.Patch(AccessTools.Method(tutorial,method),prefix:Hook(nameof(ShowTutorial)));
        context.Harmony.Patch(AccessTools.Method(overview,"ShownTabs"),postfix:Hook(nameof(Tabs)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"),"Plate"),
            prefix:Hook(nameof(SquareOverviewPlate)));
        context.Harmony.Patch(AccessTools.Method(overview,"DrawHeader"),prefix:Hook(nameof(Backdrop)));
        context.Harmony.Patch(AccessTools.Method(overview,"DrawTabStrip"),prefix:Hook(nameof(SelectTab)),postfix:Hook(nameof(SwitchTab)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("PortraitBar"),"PortraitMemberAt"),prefix:Hook(nameof(AllowHudPortrait)));
        context.Harmony.Patch(MenuPause,postfix:Hook(nameof(PauseOverview)));
        context.Harmony.Patch(AccessTools.Method(Player,"HudComposerTakesPointer"),postfix:Hook(nameof(OnlyOverlay)));
        context.Harmony.Patch(AccessTools.Method(Player,"ContainsUi"),prefix:Hook(nameof(CaptureWorld)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Kit.KitInput"),"BeginFrame"),prefix:Hook(nameof(BlockHud)));
        context.Harmony.Patch(AccessTools.Method(overview,"DrawActiveTab"),prefix:Hook(nameof(Content)));
        context.Harmony.Patch(AccessTools.Method(overview,"Draw"),prefix:Hook(nameof(StartOverview)),postfix:Hook(nameof(EndOverview)));
        context.Harmony.Patch(AccessTools.Method(Player,"ToggleWindow",[typeof(string)]),prefix:Hook(nameof(ToggleOverviewWindow)));
        context.Harmony.Patch(AccessTools.Method(typeof(Meitou.Game.Host.Input.InputBindings),"Resolve"),
            postfix:Hook(nameof(BlockShopActions)));
        // HostInput polls Ctrl directly for mouse capture before Resolve runs.
        var hostInput=Player.Assembly.GetType("Meitou.Game.Host.Input.HostInput");
        if (hostInput!=null)
            foreach(string method in new[]{"OrbitHeld","MouseLook"})
                if (AccessTools.Method(hostInput,method,Type.EmptyTypes) is {ReturnType:var result} target && result==typeof(bool))
                    context.Harmony.Patch(target,prefix:Hook(nameof(AllowCameraLook)));
        context.Harmony.Patch(AccessTools.PropertyGetter(Player,"UiCapturesPointer"),postfix:Hook(nameof(CaptureOverviewPointer)));
        foreach (string method in new[]{"UiScroll","UiKey"})
            context.Harmony.Patch(AccessTools.Method(Player,method),postfix:Hook(nameof(CaptureTradeInput)));
        foreach (var method in AccessTools.GetDeclaredMethods(Player).Where(m=>m.Name is "WorldRightDown" or "WindowHotkey"))
            context.Harmony.Patch(method,prefix:Hook(nameof(StopTradeWorldAction)));
        if (!includeInventory) return;
        var tooltip=NativeHud.Ui("TooltipRuntime");
        context.Harmony.Patch(AccessTools.Method(tooltip,"AddNativeTooltip"),prefix:Hook(nameof(AllowNativeTip)));
        context.Harmony.Patch(AccessTools.Method(tooltip,"AddControlTooltip"),prefix:Hook(nameof(AllowControlTip)));
        context.Harmony.Patch(AccessTools.Method(Host,"Arrange"),prefix:Hook(nameof(OrderChildren)));
        context.Harmony.Patch(AccessTools.Method(Inventory.PropertyType,"SyncLimbsScreen"),prefix:Hook(nameof(SyncTradeLimbs)));
        context.Harmony.Patch(AccessTools.Method(Inventory.PropertyType,"PlaceHeldAt"),prefix:Hook(nameof(PlaceItem)));
        context.Harmony.Patch(Register,prefix:Hook(nameof(AllowInventoryInput)));
    }

    private static void Tabs(List<(int Index,string Label)> __result)
    {
        int map=__result.FindIndex(t=>t.Index==0);
        if (map<0) return;
        __result.Insert(map,(SkillsTab,"Skills"));
        if (includeInventory)
        {
            __result.Insert(map,(TradeTab,"Barter"));
            __result.Insert(map,(Tab,"Inventory"));
        }
    }

    // Frame order is used both for painting and for reverse-order picking. Keep
    // the owner's children immediately above it even after a click raises it.
    private static void OrderChildren(List<string> ____open)
    {
        if (NativeWindows) return;
        void Above(string parent,string child)
        {
            int p=____open.IndexOf(parent), c=____open.IndexOf(child);
            if (p<0 || c<0 || c>p) return;
            ____open.RemoveAt(c);
            ____open.Insert(p,child);
        }
        foreach(var p in More)
        {
            Above("overview",p.Slot);
            Above(p.Slot,p.Bag);
            Above(p.Slot,"limbs");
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
                Above(TradeSlot,"limbs");
            }
            Above("inventory","bag");
            Above("inventory","limbs");
        }
    }

    private static bool Selected(object host) => (int)GetTab.Invoke(host,["overview","TabsMain"])! is Tab or TradeTab;
    private static void Choose(object host,int tab) => SetTab.Invoke(host,["overview","TabsMain",tab]);

    private static bool LinkedWindow(string id)=>id is "loot" or "trader" or "storage" or "building" or "bench" ||
        id.StartsWith("machine",StringComparison.Ordinal);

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
        bool linked=open.Any(LinkedWindow);
        if (More.Count>0 && !TradingPage && !BarterOpen(player)) ClearMore(player);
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
        // With native interactions enabled, only an explicit Overview tab or
        // inventory action should embed a character window.
        if (!NativeInteractions && !shared && inventory && !linked && (!overview || open.IndexOf("inventory")>open.IndexOf("overview")))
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

    internal static UiRect Viewport {get;private set;}

    // Only the outer plate, drawn before DrawHeader, touches all four edges.
    private static object? pendingOverviewCanvas;
    private static void SquareOverviewPlate(object __instance,UiRect __0,ref float __1,ref bool __4)
    {
        if (!ReferenceEquals(__instance,pendingOverviewCanvas) || !__0.Equals(Viewport)) return;
        pendingOverviewCanvas=null;
        Motion.Begin(__instance,currentPlayer!,false);
        __1=0f;    // radius
        __4=false; // drop shadow
    }

    // Keep the fullscreen plate and Sands outside the moving foreground.
    private static bool Backdrop(object canvas,object player,ref bool __result)
    {
        Motion.Sands(canvas,player,Viewport,Preferences.Current.Background);
        NativeArtwork.SetPlayer(player);
        NativeArtwork.OverviewDrawing=true;
        Motion.Foreground();
        __result=false;
        return false;
    }

    private static readonly PropertyInfo CanvasInput=AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"),"Input");
    private static readonly PropertyInfo HoverTip=AccessTools.Property(CanvasInput.PropertyType,"HoveredTooltip");
    private static bool AllowNativeTip(object top) =>
        !(shared || InventoryPage.Barter) || !CoversHud || top.ToString()!="Dock";

    private static bool AllowControlTip(UiControl hit)
    {
        if (!(shared || InventoryPage.Barter) || !CoversHud) return true;
        // Native hit testing can fall through empty space to a covered HUD control.
        var player=InventoryPage.Barter?currentPlayer:lastPlayer;
        foreach(var frame in (System.Collections.IEnumerable)LastFrame.GetValue(Screens.GetValue(player))!)
        {
            if (FrameId.GetValue(frame) is string id &&
                (id is "inventory" or "bag" or "limbs" or "loot" or "loot-bag" or "trader" or "storage" or "bench" or "building" || IsTradeSlot(id) || IsTradeBag(id)) &&
                Controls.GetValue(frame) is IReadOnlyList<UiControl> controls && controls.Contains(hit))
                return true;
        }
        return false;
    }

    private static void StartOverview(object canvas,object player,float viewportW,float viewportH,ref float ____openProgress)
    {
        if (!includeInventory) currentPlayer=player;
        // Our cached closing frame replaces the native fade, including when Off.
        ____openProgress=OpenOverview(player)?1f:0f;
        NativeInventory.ClearSkillsPreview();
        // Clear the underlying HUD's hint before Overview registers its own hints.
        if (shared && OpenOverview(player)) HoverTip.SetValue(CanvasInput.GetValue(canvas),null);
        trash=default;
        SyncPause(player);
        Viewport=new UiRect(0,0,viewportW,viewportH);
        pendingOverviewCanvas=canvas;
        splitOverlay=shared;
        var host=Screens.GetValue(player)!;
        fading=ReferenceEquals(lastPlayer,player) && (lastTab==Tab || lastTab==SkillsTab)
            && !((List<string>)Stack.GetValue(host)!).Contains("overview");
    }

    private static bool requestNativeInventory,requestClose;
    private static void EndOverview(object player,object canvas,bool __result)
    {
        Motion.Finish(player,canvas);
        NativeArtwork.OverviewDrawing=false;
        pendingOverviewCanvas=null;
        splitOverlay=false;
        fading=false;
        if (requestClose)
        {
            requestClose=false;
            Close.Invoke(Screens.GetValue(player),["overview"]);
        }
        if (requestNativeInventory)
        {
            requestNativeInventory=false;
            var hostScreens=Screens.GetValue(player)!;
            EndTrade(player);
            shared=waitingForOwner=false;
            lastPage.Clear();
            lastTab=-1;
            lastPlayer=null;
            Close.Invoke(hostScreens,["overview"]);
            CloseInventory.Invoke(Inventory.GetValue(player),null);
            AccessTools.Method(Player,"ToggleWindow",[typeof(string)]).Invoke(player,["inventory"]);
            SyncPause(player);
            return;
        }
        if (!__result)
        {
            lastPage.Clear();
            lastTab=-1;
            lastPlayer=null;
            if (!InventoryPage.Barter) NativeInventory.ResetRoster();
        }
        if (!shared) return;
        var host=Screens.GetValue(player)!;
        if (((List<string>)Stack.GetValue(host)!).Contains("overview")) return;
        EndTrade(player);
        shared=false;
        waitingForOwner=false;
        CloseInventory.Invoke(Inventory.GetValue(player),null);
    }

    private static UnifiedMod.Options settings=null!;
    internal static bool AnimateTips=>settings.TooltipAnimations && AnimationDuration>0;
    private static readonly MethodInfo VisibleTabs=AccessTools.Method(NativeHud.Ui("Hud.MeitouOverviewWindow"),"ShownTabs");
    private static int stripCount,stripTarget;
    private static float stripStart;
    private static long stripTime;

    private static bool SelectTab(object canvas,object player,ref int activeTab,ref UiRect barR,float s,ref int __result)
    {
        splitOverlay=false;
        if (fading) activeTab=lastTab;
        else if (SkillsSelected(player)) activeTab=SkillsTab;
        else if (shared) activeTab=TradingPage?TradeTab:Tab;
        // Meitou clamps the index to its native tabs before drawing the strip.
        // An explicit Inventory request reaches this frame before SwitchTab
        // has created the embedded inventory window.
        else if (NativeWindows && (int)GetTab.Invoke(Screens.GetValue(player),["overview","TabsMain"])! == Tab)
            activeTab=Tab;
        // Grow upward into the former header, keeping native content bounds intact.
        float height=barR.Y+barR.Height-8*s;
        barR=barR with {Y=8*s,Height=height};
        NativeArtwork.Skin(canvas)?.Metal(barR);
        // Leave the upper-right Feedback button clear and close after the tab draw.
        var closeBox=new UiRect(barR.X+barR.Width-40*s,barR.Y+height-32*s,40*s,30*s);
        if (!fading && NativeHud.Tab(canvas,0x4e55b609UL,closeBox,"X",false)) requestClose=true;
        NativeInventory.BackgroundIcon(canvas,player,barR with {Width=height},!fading);
        float inset=height+6*s;
        if (includeInventory && NativeInteractions && activeTab is Tab or TradeTab)
        {
            float size=height*.72f;
            var button=new UiRect(barR.X+inset,barR.Y+(height-size)/2,size,size);
            if (NativeInventory.WindowIcon(canvas,player,button,!fading)) requestNativeInventory=true;
            inset+=size+6*s;
        }
        barR=barR with {X=barR.X+inset,Width=barR.Width-2*inset};
        bool animate=settings.CenterTabs;
        var tabs=(List<(int Index,string Label)>)VisibleTabs.Invoke(null,[player])!;
        int selected=activeTab;
        int target=tabs.FindIndex(t=>t.Index==selected);
        int count=tabs.Count;
        if (count==0) return true;
        animate &= target>=0 && count>1;

        // Use the shortest path around the strip, even when a second click
        // changes the destination before the first transition has finished.
        float Wrap(float steps)=>steps-count*MathF.Floor(steps/count+.5f);
        long now=Environment.TickCount64;
        if (stripCount!=count || lastPlayer!=player)
        {
            stripCount=count;
            stripStart=stripTarget=target;
            stripTime=now;
        }
        float t=AnimationDuration==0?1:Math.Clamp((now-stripTime)/(280f*AnimationDuration),0,1);
        float center=stripStart+(stripTarget-stripStart)*t*t*(3-2*t);
        if ((stripTarget-target)%count!=0)
        {
            stripStart=center;
            stripTarget=(int)MathF.Round(center+Wrap(target-center));
            stripTime=now;
            if (AnimationDuration==0) center=stripTarget;
        }
        if (!animate) stripCount=0;
        float pitch=barR.Width/(animate?count+1:count);
        float bias=count%2==0?.5f:0f;
        __result=selected;
        for(int i=0;i<count;i++)
        {
            float distance=animate?Wrap(i-center-bias)+bias:i-(count-1)*.5f;
            float width=(pitch-5*s)*(animate?Math.Clamp(count-2*Math.Abs(distance-bias),0,1):1f);
            if (width<16*s) continue;
            var rect=barR with {X=barR.X+(barR.Width-width)/2+distance*pitch,Width=width};
            var tab=tabs[i];
            if (NativeInventory.OverviewTab(canvas,0x4e559000UL+(ulong)tab.Index,rect,Loc.Tr(tab.Label),tab.Index==selected,s)
                && tab.Index!=selected && !fading)
            {
                Choose(Screens.GetValue(player)!,tab.Index);
                __result=tab.Index;
            }
        }
        return false;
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
        SyncPause(player);
    }

    // Keep the native squad first so HUD cell assignments remain stable.
    // Since 0.49 the cache uses the squad window flag both to invalidate cells
    // and to allocate portraits. Extend that decision only inside this method.
    private static IEnumerable<CodeInstruction> IncludeSquadPortraits(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.operand is MethodInfo { Name: "get_SquadsShown" } getter &&
                getter.ReturnType == typeof(bool) && instruction.Calls(getter))
                yield return CodeInstruction.Call(typeof(OverviewInventory), nameof(WantSquadPortraits));
        }
    }

    private static bool WantSquadPortraits(bool shown) => shown || BarterOpen(currentPlayer) ||
        (lastTab is Tab or TradeTab or SkillsTab && lastPlayer != null && OpenOverview(lastPlayer));

    private static void OverviewMembers(List<CharacterSnapshot> __result)
    {
        var player=BarterOpen(currentPlayer)?currentPlayer:lastTab is Tab or TradeTab or SkillsTab?lastPlayer:null;
        if (player==null || NativeSubject.Session(player) is not {} session) return;
        var snapshot=session.CurrentSnapshot;
        var missing=snapshot.PlayerSquads.SelectMany(group=>group.Members).ToHashSet();
        missing.ExceptWith(__result.Select(c=>c.Id));
        if (missing.Count>0) __result.AddRange(snapshot.Characters.Where(c=>missing.Contains(c.Id)));
    }

    private static bool Content(object canvas,object player,int activeTab,UiRect contentR,float s,
        Meitou.Game.Rendering.Gpu.SampledTexture? portraitAtlas,int portraitAtlasW,int portraitAtlasH)
    {
        Motion.Tab(player,activeTab);
        if (activeTab is Tab or TradeTab or SkillsTab)
            NativeInventory.LoadPortraits(player,portraitAtlas,portraitAtlasW,portraitAtlasH);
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
        var owner=Owner.Invoke(Inventory.GetValue(player),null) as CharacterSnapshot;
        if (owner!=null)
        {
            if (NativeArtwork.Skin(canvas) is {} skin)
            {
                skin.Metal(body with {Height=44*unit});
                if (owner.Animal) skin.Monitor(AnimalLayout.Inventory(InventoryPage.Current,owner).View,4*unit);
                else skin.Inventory(InventoryPage.Current);
            }
            NativeInventory.Details(canvas,player,owner,body with {Height=44*unit},unit);
        }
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
        NativeInventory.PrepareItems(player,$"inventory/{owner?.Id}",lastPage);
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
