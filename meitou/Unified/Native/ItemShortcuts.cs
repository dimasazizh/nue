using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Items;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    private static readonly MethodInfo ItemHit=AccessTools.Method(NativeHud.Ui("MyGuiScreenHost"),"HitTest",[typeof(Vector2)]);
    internal static (string,UiControl)? ItemAt(object player,Vector2 point)=>
        ((string,UiControl)?)ItemHit.Invoke(Screens.GetValue(player),[point]);
}

internal sealed partial class NativeInventory
{
    private static class ShortcutInput
    {
        private static readonly Type Windows=Inventory.PropertyType;
        internal static readonly FieldInfo Ctrl=AccessTools.Field(Windows,"PressCtrl"),Alt=AccessTools.Field(Windows,"PressAlt");
        internal static readonly MethodInfo Character=AccessTools.Method(Windows,"InventoryLift"),
            Stock=AccessTools.Method(Windows,"StockLift"),Machine=AccessTools.Method(Windows,"MachineLift");
        private static readonly Type Lift=AccessTools.Inner(Windows,"Lift");
        internal static readonly PropertyInfo View=AccessTools.Property(Lift,"View"),Token=AccessTools.Property(Lift,"Token");
        internal static readonly PropertyInfo Dialog=AccessTools.Property(PlayerType,"StackSplitDialog"),
            Trade=AccessTools.Property(PlayerType,"TradeWindows");
        internal static readonly MethodInfo Ask=AccessTools.Method(Dialog.PropertyType,"Ask"),
            Sell=AccessTools.Method(Trade.PropertyType,"Sell");
    }

    // The snapshot index changes whenever another item leaves the grid.
    private readonly record struct ItemKey(CharacterId Owner,LockItem Item);
    private static ItemKey KeyOf(CharacterId owner,InventoryItemView i)=>
        new(owner,LockItem.From(i));
    private static readonly HashSet<ItemKey> protectedItems=[];
    private static readonly List<UiControl> lockMarks=[];
    private static readonly Dictionary<CharacterId,InventoryView> lockGrids=[];
    private static bool IsProtected(CharacterId owner,InventoryItemView item)=>
        protectedItems.Count>0 && protectedItems.Contains(KeyOf(owner,item));

    private static void RefreshLocks(object player,IEnumerable<(string Id,IReadOnlyList<UiControl> Cells)> panels)
    {
        lockMarks.Clear();
        var session=NativeSubject.Session(player);
        if (session==null) return;
        LoadLocks(session);
        if (campaignLocks.Count==0) return;
        var windows=Inventory.GetValue(player);
        foreach(var (id,controls) in panels)
        {
            if (id is not ("inventory" or "bag" or "limbs") &&
                !OverviewInventory.IsTradeSlot(id) && !OverviewInventory.IsTradeBag(id)) continue;
            if (Owner.Invoke(windows,[id]) is not CharacterSnapshot {IsPlayer:true,ItemGrid:{} grid} member) continue;
            MatchLocks(member,grid,session.CurrentSnapshot);
            foreach(var item in grid.Items)
            {
                if (!IsProtected(member.Id,item)) continue;
                string name=$"inventory-item-{member.Id}-{item.Index}";
                if (controls.FirstOrDefault(c=>c.Name==name) is {} hit) lockMarks.Add(hit);
            }
        }
    }

    private static void DrawLocks(object canvas)
    {
        if (lockMarks.Count==0) return;
        var renderer=Renderer.GetValue(canvas);
        foreach(var hit in lockMarks)
        {
            var b=hit.Bounds;
            float u=Math.Min(1.6f,Math.Min(b.Width,b.Height)/15);
            if (u<=0) continue;
            if (hit.Clip is {} clip) PaintMethods.Clip.Invoke(renderer,[clip]);
            try
            {
                void Part(float x,float y,float w,float h,Vector4 color)=>
                    Meter.Invoke(renderer,[new UiRect(b.X+x*u,b.Y+y*u,w*u,h*u),color,u,null,0f,0f]);
                var dark=new Vector4(.08f,.06f,.04f,1);
                Part(0,0,14,15,dark);
                Part(4,2,6,7,Gold);
                Part(5.5f,3.5f,3,5,dark);
                Part(2,7,10,6,Gold);
                Part(6,9,2,3,dark);
            }
            finally { if (hit.Clip!=null) PaintMethods.Pop.Invoke(renderer,null); }
        }
    }

    private static bool AllowPickup(UiControl control,ref bool __result)
    {
        if (!itemScreen || !lockMarks.Any(c=>c.Name==control.Name)) return true;
        __result=true;
        return false;
    }

    internal static bool BlockLockedSwap(object windows,Vector2 p)
    {
        if (!itemScreen || lockMarks.Count==0 || LimbInput.Held.GetValue(windows)==null ||
            !lockMarks.Any(c=>c.Bounds.Contains(p.X,p.Y) && (c.Clip==null || c.Clip.Value.Contains(p.X,p.Y)))) return false;
        CancelHeld.Invoke(windows,null);
        return true;
    }

    private static bool ItemShortcut(Vector2 p,bool shift,ref bool __result)
    {
        if (!itemScreen || !InventoryPage.Active || itemPlayer is not {} player ||
            Inventory.GetValue(player) is not {} windows || LimbInput.Held.GetValue(windows)!=null ||
            NativeSubject.Session(player) is not {} session || OverviewInventory.Motion.Closing(player)) return true;
        bool toggle=ShortcutInput.Ctrl.GetValue(windows) is true;
        bool custom=shift && ShortcutInput.Alt.GetValue(windows) is true;
        bool external=InventoryPage.Barter && OverviewInventory.More.Count>0 &&
            (session.CurrentSnapshot.Trade!=null || OverviewInventory.LootOpen(player) ||
             EquipmentLayout.ContainerScreen(player)!=null);
        if (!external && !toggle && !custom && protectedItems.Count==0) return true;
        if (OverviewInventory.ItemAt(player,p) is not (var panel,var hit) || !hit.Enabled) return true;
        var props=hit.Properties;
        // Pinned squad windows normally quick-move to the first character.
        // Sales, loot and machine deposits must use the clicked panel's owner.
        bool outgoing=external && OverviewInventory.ExtraIndex(panel)>=0 && props.ContainsKey("InventoryItem");
        object? Resolve()
        {
            if (props.TryGetValue("InventoryItem",out var index))
                return ShortcutInput.Character.Invoke(windows,[panel,index]);
            if (props.TryGetValue("TradeItem",out var stock))
                return ShortcutInput.Stock.Invoke(windows,[stock]);
            if (props.TryGetValue("MachineItem",out var code))
                return ShortcutInput.Machine.Invoke(windows,[panel,code]);
            return null;
        }
        if (Resolve() is not {} lift)
        {
            if (!outgoing) return true;
            __result=true;
            return false;
        }
        __result=true;
        var token=(InventoryItemToken)ShortcutInput.Token.GetValue(lift)!;
        var view=(HeldItemView)ShortcutInput.View.GetValue(lift)!;
        if (view.From.Holder==ItemHolder.Character &&
            Owner.Invoke(windows,[panel]) is CharacterSnapshot {IsPlayer:true,ItemGrid:{} grid} member &&
            grid.Items.FirstOrDefault(i=>i.Index==token.Index) is {} item)
        {
            var key=KeyOf(member.Id,item);
            if (toggle)
            {
                ToggleLock(member,item,session.CurrentSnapshot);
                return false;
            }
            if (protectedItems.Contains(key)) return false;
        }
        if (toggle) return false;
        if (!outgoing && (!custom || view.Quantity<2)) return true;
        string customerPanel=outgoing?panel:"inventory";
        var customer=Owner.Invoke(windows,[customerPanel]) as CharacterSnapshot;
        if (customer==null) return false;
        if (outgoing && (!customer.IsPlayer || view.From!=ItemOwner.Of(customer.Id) ||
            customer.ItemGrid?.Items.FirstOrDefault(i=>i.Index==token.Index) is not {} sourceItem ||
            !InventoryCommands.IsMovableSection(sourceItem.Section))) return false;
        var partner=OverviewInventory.TradeSlot;
        var other=partner==null?null:Owner.Invoke(windows,[partner]) as CharacterSnapshot;
        var trader=session.CurrentSnapshot.Trade?.Trader;
        var site=EquipmentLayout.Container(player)?.Site;
        var loot=EquipmentLayout.LootTarget(player)?.Id;
        void Confirm(int count)
        {
            if (count<1 || count>view.Quantity || NativeSubject.Session(player)!=session ||
                LimbInput.Held.GetValue(windows)!=null || session.CurrentSnapshot.Trade?.Trader!=trader ||
                EquipmentLayout.Container(player)?.Site!=site || EquipmentLayout.LootTarget(player)?.Id!=loot ||
                Owner.Invoke(windows,[customerPanel]) is not CharacterSnapshot current || current.Id!=customer.Id ||
                partner!=OverviewInventory.TradeSlot || partner!=null &&
                    (Owner.Invoke(windows,[partner]) as CharacterSnapshot)?.Id!=other?.Id ||
                Resolve() is not {} latest || !token.Equals(ShortcutInput.Token.GetValue(latest)) ||
                ShortcutInput.View.GetValue(latest) is not HeldItemView updated || updated.From!=view.From) return;
            var snapshot=session.CurrentSnapshot;
            if (outgoing && snapshot.Trade==null && loot==null &&
                (site==null || EquipmentLayout.ContainerScreen(player)==null)) return;
            var tick=session.CommandTick;
            void Send(SimCommand command)=>SendQuickMove.Invoke(player,[command]);
            bool bag=current.ItemGrid is {BagWidth:>0};
            if (snapshot.Trade is {} trade)
            {
                if (view.From.Holder==ItemHolder.Stock)
                    Send(new BuyItem(token,count){Tick=tick,Equip=true,Into=current.Id,IntoBag=bag});
                else if (view.From==ItemOwner.Of(current.Id))
                    ShortcutInput.Sell.Invoke(ShortcutInput.Trade.GetValue(player),[trade,current.Id,token,count,null,0]);
                return;
            }
            if (loot!=null)
            {
                if (view.From==ItemOwner.Of(current.Id))
                    Send(new PutLootItem(current.Id,token){Tick=tick,Count=count,
                        BagFirst=EquipmentLayout.LootTarget(player)?.ItemGrid is {BagWidth:>0}});
                else Send(new TakeLootItem(token){Tick=tick,Count=count,BagFirst=bag,
                    Receiver=current.Id==snapshot.LootOpener?CharacterId.None:current.Id});
                return;
            }
            if (site!=null && EquipmentLayout.Container(player) is {} machine)
            {
                if (props.TryGetValue("MachineItem",out var raw) && int.TryParse(raw,out int code))
                    Send(new TakeFromMachine(current.Id,site,code>=1000?-1:code-10,Math.Max(0,code-1000),count)
                        {Tick=tick,BagFirst=bag});
                else
                {
                    int input=machine.Inputs.ToList().FindIndex(i=>i.Item==token.Record);
                    if (input>=0 || machine.HasStorage && machine.Inputs.Count==0)
                        Send(new PutInMachine(current.Id,token,site,input,-1,0,count){Tick=tick});
                }
                return;
            }
            if (view.From.Holder!=ItemHolder.Character) return;
            var source=view.From.Character;
            var target=other==null?null:source==current.Id?other:current;
            // QuickMoveItem has one/all semantics. Match each unit against the
            // expected remaining quantity so a refused move stops the sequence.
            bool all=count==token.Quantity;
            for(int i=0;i<(all?1:count);i++)
                Send(new QuickMoveItem(source,token with {Quantity=token.Quantity-i},all,target==null && bag)
                    {Tick=tick,Into=target?.Id??CharacterId.None,IntoBag=target?.ItemGrid is {BagWidth:>0}});
        }
        if (custom && view.Quantity>1)
            ShortcutInput.Ask.Invoke(ShortcutInput.Dialog.GetValue(player),[view,(Action<int>)Confirm]);
        else Confirm(shift?view.Quantity:1);
        return false;
    }
}
