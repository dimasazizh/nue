using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    internal sealed record ExtraPin(string Slot,string Bag,CharacterSnapshot Member);
    internal static readonly List<ExtraPin> More=[];
    private static int? barterOverride;
    internal static int? ShopOverride;
    private static CharacterId vendorLead, vendorId;

    // Meitou automatically publishes the current customer's grid, but a sale
    // can move that privilege to a pinned seller. Keep the first grid requested
    // alongside the pins without modifying Meitou's cached pin array.
    private static void IncludeVendorLead(object __instance,ref SimCommand __0)
    {
        if (__0 is not ShowInventoryCommand show || More.Count==0 || NativeInteractions ||
            !ReferenceEquals(__instance,currentPlayer) || vendorId==CharacterId.None ||
            NativeSubject.Session(__instance)?.CurrentSnapshot.Trade?.Trader!=vendorId ||
            !More.Any(p=>show.Targets.Contains(p.Member.Id)) || show.Targets.Contains(vendorLead)) return;
        __0=show with {Targets=show.Targets.Append(vendorLead).ToArray()};
    }

    // A sale changes Meitou's customer. YieldToPinned would then close the
    // linked inventory (and trader) if that seller already has an extra panel.
    private static void KeepVendorLead(object __instance,ref CharacterSnapshot? __result)
    {
        if (More.Count==0 || NativeInteractions || __result is not {} owner ||
            currentPlayer is not {} player || !ReferenceEquals(Inventory.GetValue(player),__instance) ||
            NativeSubject.Session(player)?.CurrentSnapshot is not {} snapshot ||
            snapshot.Trade is not {} trade || trade.Trader!=vendorId || trade.Customer!=owner.Id ||
            !More.Any(pin=>pin.Member.Id==owner.Id) || More.Any(pin=>pin.Member.Id==vendorLead)) return;
        if (snapshot.Characters.FirstOrDefault(c=>c.Id==vendorLead && c.IsPlayer && c.Body is not {Dead:true}) is {} lead)
            __result=lead;
    }
    internal static int ExtraIndex(string id)=>More.FindIndex(p=>p.Slot==id || p.Bag==id);
    internal static bool IsTradeBag(string id)=>id==TradeBag || More.Any(p=>p.Bag==id);
    internal static bool IsTradeSlot(string id)=>id==TradeSlot || More.Any(p=>p.Slot==id);
    internal static void ClearMore(object player)
    {
        vendorLead=vendorId=CharacterId.None;
        while(More.Count>0) RemoveExtra(player,More.Count-1);
    }
    private static void RemoveExtra(object player,int index)
    {
        var p=More[index];
        More.RemoveAt(index);
        NativeInventory.HideExtra(index);
        var windows=Inventory.GetValue(player);
        var pins=(Dictionary<string,CharacterId>)Pins.Map.GetValue(windows)!;
        if (!pins.TryGetValue(p.Slot,out var id) || id!=p.Member.Id) return;
        var host=Screens.GetValue(player);
        if (LimbOwner.GetValue(windows) is CharacterId owner && owner==id) Close.Invoke(host,["limbs"]);
        pins.Remove(p.Slot);
        Pins.Set.Invoke(host,[p.Slot,false]);
        Close.Invoke(host,[p.Bag]);
        Close.Invoke(host,[p.Slot]);
    }
    internal static void SelectExtra(object player,int index,CharacterSnapshot next)
    {
        var pin=More[index];
        if(pin.Member.Id==next.Id) return;
        var windows=Inventory.GetValue(player);
        var pins=(Dictionary<string,CharacterId>)Pins.Map.GetValue(windows)!;
        if(LimbOwner.GetValue(windows) is CharacterId limb && limb==pin.Member.Id)
            Close.Invoke(Screens.GetValue(player),["limbs"]);
        pins[pin.Slot]=next.Id;
        More[index]=pin with {Member=next};
    }
    internal static void MultiHeader(object player,object canvas,CharacterSnapshot[] members,
        CharacterSnapshot left,CharacterSnapshot? right,bool shop,bool held,bool storage=false)
    {
        var windows=Inventory.GetValue(player);
        var host=Screens.GetValue(player)!;
        var pins=(Dictionary<string,CharacterId>)Pins.Map.GetValue(windows)!;
        int min=shop?1:2;
        var session=shop?NativeSubject.Session(player):null;
        var trader=session?.CurrentSnapshot.Trade?.Trader ?? CharacterId.None;
        bool changed=vendorLead!=left.Id || vendorId!=trader;
        vendorId=trader;
        vendorLead=left.Id;
        // Changing only the first member does not trigger native pin synchronisation.
        if (changed && session!=null && trader!=CharacterId.None && More.Count>0)
            SendInventory.Invoke(player,[new ShowInventoryCommand(pins.Values.ToArray()){Tick=session.CommandTick}]);
        var pool=members.Where(c=>c.Id!=left.Id && c.Id!=right?.Id).ToArray();
        for(int i=More.Count-1;i>=0;i--)
        {
            var p=More[i];
            var member=pool.FirstOrDefault(c=>c.Id==p.Member.Id);
            if(member==null || !pins.TryGetValue(p.Slot,out var bound) || bound!=member.Id ||
                !((List<string>)Stack.GetValue(host)!).Contains(p.Slot)) RemoveExtra(player,i);
            else More[i]=p with {Member=member};
        }
        int count=More.Count;
        int preferred=shop
            ? storage ? 0 : settings.TradeMembers switch {"2"=>1,"3"=>2,_=>0}
            : settings.BarterMembers switch {"3"=>1,"4"=>2,_=>0};
        int available=Math.Min(2,pool.Length);
        int wanted=Math.Min(available,(shop?ShopOverride:barterOverride)??preferred);
        if(NativeInventory.CountButton(canvas,min+count) && !held)
        {
            wanted=count<available?count+1:0;
            if(shop) ShopOverride=wanted;
            else barterOverride=wanted;
        }
        for(int i=0;i<count;i++)
        {
            var p=More[i];
            int step=NativeInventory.TradeSelector(canvas,p.Member,p.Member.Name,Array.FindIndex(members,m=>m.Id==p.Member.Id),members.Length,extra:i);
            if(step==0 || held) continue;
            int start=Array.FindIndex(pool,c=>c.Id==p.Member.Id);
            for(int k=1;k<pool.Length;k++)
            {
                var next=pool[(start+step*k+pool.Length)%pool.Length];
                int occupied=More.FindIndex(x=>x.Member.Id==next.Id);
                if(occupied>=0)
                {
                    if(pool.Length>count) continue;
                    var peer=More[occupied];
                    pins[peer.Slot]=p.Member.Id;
                    More[occupied]=peer with {Member=p.Member};
                }
                SelectExtra(player,i,next);
                break;
            }
        }
        if(held || wanted==count) return;
        NativeInventory.ResetTradePicker();
        while(More.Count>wanted) RemoveExtra(player,More.Count-1);
        while(More.Count<wanted)
        {
            var add=pool.First(c=>!More.Any(p=>p.Member.Id==c.Id));
            string slot=(string)Pins.Free.Invoke(windows,null)!;
            string bag=(string)Pins.Bag.Invoke(null,[slot])!;
            pins[slot]=add.Id;
            More.Add(new(slot,bag,add));
            Open.Invoke(host,[slot]);
            Pins.Set.Invoke(host,[slot,true]);
        }
    }
}

internal sealed partial class NativeInventory
{
    private static readonly NativeInventory[] extraViews=[new(),new()];
    private readonly object?[] extraTargets=new object?[3];
    internal static void HideExtra(int i)=>extraViews[i].subject=null;
    internal static bool CountButton(object canvas,int count)
    {
        var a=TradeLayout.Area;
        float s=TradeLayout.S;
        float x=a.X+6*s;
        var box=new UiRect(x,a.Y+6*s,36*s,32*s);
        IconHint(canvas,box,"Cycle the number of squad members");
        return InventoryButton(canvas,0x4e55a055UL,box,count.ToString(),false);
    }

}
