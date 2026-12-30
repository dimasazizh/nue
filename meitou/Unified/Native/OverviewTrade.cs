using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Localisation;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    internal static bool TradingPage=>shared && lastTab==TradeTab;
    internal static string? TradeSlot,TradeBag;
    private static CharacterId? partnerId;
    internal static bool TradeSurface(object player)=>TradingPage || BarterOpen(player);
    private static FieldInfo LimbOwner=>Pins.LimbOwner;

    // Native sync only recognises the primary inventory and the loot target.
    private static bool SyncTradeLimbs(object __instance)
    {
        if (More.Count>0 && LimbOwner.GetValue(__instance) is CharacterId extra && More.Any(p=>p.Member.Id==extra)) return false;
        if (!HasTradePair || TradeSlot==null || currentPlayer==null ||
            LimbOwner.GetValue(__instance) is not CharacterId id || id!=partnerId) return true;
        var open=(List<string>)Stack.GetValue(Screens.GetValue(currentPlayer))!;
        return !open.Contains(TradeSlot) || !open.Contains("overview") || !open.Contains("limbs");
    }
    internal static bool HasTradePair=>TradingPage && partnerId!=null;
    private static class Pins
    {
        internal static readonly MethodInfo Free=AccessTools.Method(Inventory.PropertyType,"FreePinnedSlot"),
            Bag=AccessTools.Method(Inventory.PropertyType,"BagOf",[typeof(string)]),
            Set=AccessTools.Method(Host,"SetPinned",[typeof(string),typeof(bool)]);
        internal static readonly FieldInfo LimbOwner=AccessTools.Field(Inventory.PropertyType,"LimbsOwner");
        internal static readonly FieldInfo Map=AccessTools.Field(Inventory.PropertyType,"PinnedInventories");
    }

    private static void EndTrade(object player,bool keepExtras=false)
    {
        if (!keepExtras)
        {
            barterOverride=null;
            ClearMore(player);
        }
        if (TradeSlot!=null)
        {
            var host=Screens.GetValue(player)!;
            if (LimbOwner.GetValue(Inventory.GetValue(player)) is CharacterId idOwner && idOwner==partnerId)
                Close.Invoke(host,["limbs"]);
            var pins=(Dictionary<string,CharacterId>)Pins.Map.GetValue(Inventory.GetValue(player))!;
            if (pins.TryGetValue(TradeSlot,out var id) && id==partnerId)
            {
                pins.Remove(TradeSlot);
                Pins.Set.Invoke(host,[TradeSlot,false]);
                Close.Invoke(host,[TradeBag]);
                Close.Invoke(host,[TradeSlot]);
            }
        }
        TradeSlot=TradeBag=null;
        partnerId=null;
        NativeInventory.ResetTradePicker();
        NativeInventory.ClearTrade();
    }

    private static void BindPartner(object player,CharacterSnapshot member)
    {
        var host=Screens.GetValue(player)!;
        var windows=Inventory.GetValue(player)!;
        var pins=(Dictionary<string,CharacterId>)Pins.Map.GetValue(windows)!;
        if (TradeSlot!=null && pins.TryGetValue(TradeSlot,out var bound) && bound==member.Id &&
            ((List<string>)Stack.GetValue(host)!).Contains(TradeSlot)) return;
        EndTrade(player,true);
        TradeSlot=(string)Pins.Free.Invoke(windows,null)!;
        TradeBag=(string)Pins.Bag.Invoke(null,[TradeSlot])!;
        pins[TradeSlot]=member.Id;
        partnerId=member.Id;
        Open.Invoke(host,[TradeSlot]);
        Pins.Set.Invoke(host,[TradeSlot,true]);
    }

    private static void DrawTrade(object canvas,object player,UiRect area,float scale)
    {
        if (NativeSubject.Session(player) is not {} session) return;
        var snapshot=session.CurrentSnapshot;
        var ids=snapshot.PlayerSquads.SelectMany(group=>group.Members).Distinct().ToArray();
        var valid=ids.ToHashSet();
        var available=snapshot.Characters.Where(c=>valid.Contains(c.Id))
            .ToDictionary(c=>c.Id);
        var members=ids.Where(available.ContainsKey).Select(id=>available[id]).ToArray();
        float s=InventoryPage.HeaderScale(area,scale);
        if (s<=0) return;
        TradeLayout.Area=area;
        TradeLayout.S=s;
        RecordBounds(area);
        InventoryPage.SetContent(area,scale);
        InventoryPage.Resolve(area.Width+24*scale,area.Y+area.Height+10*scale,scale);
        var left=Owner.Invoke(Inventory.GetValue(player),null) as CharacterSnapshot;
        var right=members.FirstOrDefault(c=>c.Id==partnerId && c.Id!=left?.Id)
            ?? members.FirstOrDefault(c=>c.Id!=left?.Id);
        string Name(CharacterSnapshot c)=>(string?)Skills.Name.Invoke(player,[c,ShownPlace.Panel])??c.Name;
        if (left==null || !available.ContainsKey(left.Id) || right==null)
        {
            EndTrade(player);
            NativeInventory.TradePrompt(canvas,player,area,s,members);
            return;
        }
        BindPartner(player,right);
        int a=Array.FindIndex(members,c=>c.Id==left.Id), b=Array.IndexOf(members,right);
        int Next(int index,int skip,int step)
        {
            do index=(index+step+members.Length)%members.Length; while(index==skip || More.Any(p=>p.Member.Id==members[index].Id));
            return index;
        }
        var change=NativeInventory.TradeHeader(canvas,left,right,Name(left),Name(right),a,b,members.Length);
        MultiHeader(player,canvas,members,left,right,false,snapshot.Held!=null);
        if (change!=0 && snapshot.Held==null)
        {
            NativeInventory.ResetTradePicker();
            if (members.Length==2+More.Count)
            {
                EndTrade(player,true);
                NativeInventory.TradeSelect(player,right);
            }
            else if (Math.Abs(change)==1) NativeInventory.TradeSelect(player,members[Next(a,b,change)]);
            else BindPartner(player,members[Next(b,a,Math.Sign(change))]);
            return;
        }
        if (NativeInventory.TradePicker(canvas,player,members,Name,left,right,(other,chosen)=>
        {
            if (other) BindPartner(player,chosen);
            else NativeInventory.TradeSelect(player,chosen);
        })) return;
        NativeInventory.TradePanels(canvas,player,left,right,ItemFrames(player),s);
        NativeInventory.TradePreview(canvas,left,right);
        NativeInventory.TradeShortcuts(canvas,player,"barter",left,right);
    }
}

internal sealed partial class NativeInventory
{
    internal static void ClearTrade()=>partner.subject=null;
    internal static void TradeSelect(object player,CharacterSnapshot member)=>
        SelectMember.Invoke(player,[new CharacterId[]{member.Id},false,false]);

    internal static void TradePrompt(object canvas,object player,UiRect area,float s,CharacterSnapshot[] members)
    {
        var box=new UiRect(area.X+area.Width/2-200*s,area.Y+60*s,400*s,36*s);
        if (members.Length<2) Caption(canvas,"Trade requires two squad members",box,16*s);
        else if (InventoryButton(canvas,0x4e55a001,box,"Select "+members[0].Name,false))
            TradeSelect(player,members[0]);
    }

    private static void SelectorPanel(object canvas) =>
        NativeHud.Panel(canvas,TradeLayout.Area with {Height=44*TradeLayout.S});

    private static int tradePickerSide;
    private static UiRect tradeField;
    internal static void ResetTradePicker()
    {
        if (tradePickerSide!=0) ResetRoster();
    }

    internal static int TradeSelector(object canvas,CharacterSnapshot member,string name,int index,int count,bool other=false,int extra=-1)
    {
        float s=TradeLayout.S;
        var area=TradeLayout.Area;
        float x=other?area.X+area.Width-340*s:area.X+48*s;
        if(TradeLayout.Count>2)
        {
            var box=new TradeLayout(other,extra).Side;
            float inset=!other && extra<0 && TradeLayout.Count==4?44*s:0;
            s=Math.Min(s,(box.Width-inset)/334);
            x=box.X+inset+(box.Width-inset-332*s)/2;
        }
        int side=extra>=0?3+extra:other?2:1;
        if(quickSearch && tradePickerSide!=side) return 0;
        ulong key=0x4e55a000UL+(ulong)side*16;
        UiRect Rect(float dx,float w)=>new(x+dx*s,area.Y+6*s,w*s,32*s);
        if (InventoryButton(canvas,key,Rect(0,34),"<",false)) return -1;
        var field=Rect(40,180);
        var input=Input.GetValue(canvas)!;
        var pointer=(Vector2)Pointer.GetValue(input)!;
        bool over=field.Contains(pointer.X,pointer.Y);
        if (over && RosterRight.GetValue(input) is true)
        {
            bool expand=tradePickerSide!=side || !rosterOpen;
            ResetRoster();
            if (expand)
            {
                tradePickerSide=side;
                rosterOpen=true;
            }
        }
        if (tradePickerSide==side) tradeField=field;
        if (tradePickerSide!=side || !quickSearch)
        {
            if (MemberButton(canvas,key+1,field,member,name,true,selector:true))
            {
                ResetRoster();
                tradePickerSide=side;
                tradeField=field;
                quickSearch=true;
                rosterInput=input;
                FocusSearch.Invoke(input,[RosterSearch,"",field]);
            }
            else if (over) SelectorHint.Invoke(input,[field,SelectorHelp]);
        }
        if (InventoryButton(canvas,key+2,Rect(226,34),">",false)) return 1;
        Caption(canvas,$"{index+1} / {count}",Rect(262,70),13*s);
        return 0;
    }

    internal static int TradeHeader(object canvas,CharacterSnapshot left,CharacterSnapshot right,
        string first,string second,int a,int b,int count)
    {
        float s=TradeLayout.S;
        var area=TradeLayout.Area;
        SelectorPanel(canvas);
        var delta=left.Position-right.Position;
        float distance=MathF.Sqrt(delta.X*delta.X+delta.Z*delta.Z);
        string status=distance<=60?"Close enough to trade":distance>1000?"Out of trading range":"Trade range depends on location and custody";
        int l=TradeSelector(canvas,left,first,a,count),r=TradeSelector(canvas,right,second,b,count,true);
        if (!quickSearch && TradeLayout.Count==2) Caption(canvas,status,new(area.X+386*s,area.Y,area.Width-730*s,44*s),15*s);
        return l!=0?l:r*2;
    }

    internal static bool TradePicker(object canvas,object player,CharacterSnapshot[] members,Func<CharacterSnapshot,string> name,
        CharacterSnapshot left,CharacterSnapshot? right,Action<bool,CharacterSnapshot> pick)
    {
        if (tradePickerSide==0) return false;
        int extra=tradePickerSide-3;
        if(extra>=0)
        {
            var pins=OverviewInventory.More;
            if(extra>=pins.Count) { ResetRoster(); return false; }
            var active=pins[extra].Member;
            var choices=members.Where(m=>m.Id!=left.Id && m.Id!=right?.Id &&
                (m.Id==active.Id || !pins.Any(p=>p.Member.Id==m.Id))).ToArray();
            return RosterChoices(canvas,TradeLayout.Area,TradeLayout.S,tradeField,choices,
                [active],name,member=>OverviewInventory.SelectExtra(player,extra,member),false,true);
        }
        bool other=tradePickerSide==2 && right!=null;
        var excluded=other?left:right;
        var eligible=members.Where(m=>m.Id!=excluded?.Id && !OverviewInventory.More.Any(p=>p.Member.Id==m.Id)).ToArray();
        return RosterChoices(canvas,TradeLayout.Area,TradeLayout.S,tradeField,eligible,
            [other?right!:left],name,member=>pick(other,member),false,true);
    }

    private static readonly List<(UiRect Bounds,Vector4 Color)> tradeBorders=[];
    // Snapshot both sides before painting either one. Native window stacking can
    // change on click, so identify the transaction by its participants.
    internal static void TradePanels(object canvas,object player,CharacterSnapshot left,CharacterSnapshot? right,
        IEnumerable<(string Id,IReadOnlyList<UiControl> Cells)> source,float s,string? stockId=null,string? site=null)
    {
        tradeBorders.Clear();
        if (NativeArtwork.Skin(canvas) is {} skin)
        {
            void Panel(TradeLayout layout,CharacterSnapshot member)
            {
                if (member.Animal) skin.Monitor(AnimalLayout.Trade(layout,member).View,4*s);
                else skin.Trade(layout,s);
            }
            Panel(new TradeLayout(false),left);
            for(int i=0;i<OverviewInventory.More.Count;i++)
                Panel(new TradeLayout(false,i),OverviewInventory.More[i].Member);
            if (right!=null) Panel(new TradeLayout(true),right);
            else skin.Monitor(new TradeLayout(true).Side,4*s);
        }
        var panels=new List<(string Id,IReadOnlyList<UiControl> Cells)>();
        foreach(var (id,controls) in source)
        {
            var root=controls.FirstOrDefault(c=>c.Type=="Window");
            if (id=="limbs" && root!=null)
            {
                frames[id]=controls;
                panels.Add((id,controls));
                continue;
            }
            int extra=OverviewInventory.ExtraIndex(id);
            if(extra>=0)
            {
                if(root?.Properties.GetValueOrDefault("NueTradeOwner")==OverviewInventory.More[extra].Member.Id.ToString())
                    panels.Add((id,controls));
                continue;
            }
            if (root==null || root.Properties.GetValueOrDefault("NueBarter")!=site) continue;
            if (id==stockId && right==null)
            {
                panels.Add((id,controls));
                continue;
            }
            bool primarySide=id is "inventory" or "bag";
            bool otherSide=stockId=="loot" ? id is "loot" or "loot-bag" :
                stockId==null && (id==OverviewInventory.TradeSlot || id==OverviewInventory.TradeBag);
            var member=primarySide?left:otherSide?right:null;
            if (member!=null && root.Properties.GetValueOrDefault("NueTradeOwner")==member.Id.ToString())
                panels.Add((id,controls));
        }
        PrepareItems(player,$"{stockId??"barter"}/{left.Id}/{right?.Id}/{site}",panels);
        foreach(var (id,controls) in panels)
            if (id!="limbs" && (id!=stockId || right!=null)) TradeCells(canvas,player,id,controls,s);
    }
    private static class TradeQuality
    {
        internal static readonly PropertyInfo Tips=AccessTools.Property(PlayerType,"TooltipRuntime");
        internal static readonly MethodInfo Grade=AccessTools.Method(Tips.PropertyType,"ItemGrade",[typeof(string)]);
        internal static readonly MethodInfo Color=AccessTools.Method(NativeHud.Ui("Hud.MeitouInventoryWindows"),"ItemQualityColour");
    }

    private static void TradeCells(object canvas,object player,string id,IReadOnlyList<UiControl> controls,float s)
    {
        NativeArtwork.SetPlayer(player);
        InventoryPage.Active=true;
        PaintCells(canvas,player,id,controls,s);
        if (!pageQuality || id is "bag" or "loot-bag" || id==OverviewInventory.TradeBag) return;
        var tips=TradeQuality.Tips.GetValue(player);
        foreach(var c in controls)
        {
            const string suffix="-background";
            if (!c.Name.EndsWith(suffix,StringComparison.Ordinal) ||
                !controls.Any(slot=>slot.Properties.ContainsKey("NueTrade") && slot.Bounds.Equals(c.Bounds))) continue;
            if (TradeQuality.Grade.Invoke(tips,[c.Name[..^suffix.Length]]) is int grade)
                tradeBorders.Add((c.Bounds,(Vector4)TradeQuality.Color.Invoke(null,[grade])!));
        }
    }

    internal static void TradePreview(object canvas,CharacterSnapshot left,CharacterSnapshot? right)
    {
        for(int i=0;i<OverviewInventory.More.Count;i++)
            extraViews[i].TradeSide(canvas,OverviewInventory.More[i].Member,false,i);
        primary.TradeSide(canvas,left,false);
        if (right!=null) partner.TradeSide(canvas,right,true);
        else ClearTrade();
        // Finish the slot outlines after both the item art and the inset labels.
        var renderer=Renderer.GetValue(canvas);
        foreach(var (bounds,color) in tradeBorders)
            Meter.Invoke(renderer,[bounds,Vector4.Zero,0f,color,Math.Max(1f,TradeLayout.S),0f]);
        if (itemPlayer!=null) PaintFlights(canvas,itemPlayer,TradeLayout.S);
    }

    private void TradeSide(object canvas,CharacterSnapshot member,bool right,int extra=-1)
    {
        var layout=new TradeLayout(right,extra);
        float s=TradeLayout.S;
        var side=layout.Side;
        if (member.ItemGrid is not {} grid)
        {
            subject=null;
            Caption(canvas,"Loading inventory...",layout.Preview,14*s);
            return;
        }
        float load=grid.CarryCapacity>0?(grid.TotalWeight/grid.CarryCapacity??0):0;
        Caption(canvas,"WEIGHT",new(side.X+side.Width*.25f,side.Y,side.Width*.16f,36*s),14*s);
        Gauge(canvas,new(side.X+side.Width*.42f,side.Y+13*s,side.Width*.16f,10*s),load,
            load>1?new Vector4(.9f,.34f,.2f,1):new Vector4(.6f,.75f,.45f,1));
        Caption(canvas,$"{grid.TotalWeight:0} / {grid.CarryCapacity:0} kg",
            new(side.X+side.Width*.59f,side.Y,side.Width*.22f,36*s),14*s);
        if (member.Animal)
        {
            var animal=AnimalLayout.Trade(layout,member);
            AnimalLabels(canvas,animal,member);
            InteractiveAvatar(canvas,member,animal.View);
            return;
        }
        foreach(var (box,title) in EquipmentLayout.TradeLabels(layout))
            Caption(canvas,title,box with {Y=box.Y+2*s,Height=14*s},12*s);
        foreach(bool bag in new[]{false,true})
        {
            if (bag && !layout.HasBag) continue;
            var r=layout.Grid(bag);
            GridTitle(canvas,bag?"BACKPACK":"PERSONAL",new(r.X,r.Y-33*s,r.Width-84*s,27*s),s);
        }
        var player=itemPlayer!;
        var windowsHost=Inventory.GetValue(player);
        bool overlay=frames.TryGetValue("limbs",out var cells) &&
            Owner.Invoke(windowsHost,["limbs"]) is CharacterSnapshot current && current.Id==member.Id;
        InteractiveAvatar(canvas,member,layout.AvatarView,overlay);
        if (overlay) DrawLimbs(canvas,player,member,cells!,s);
        if (InventoryButton(canvas,Id+19,layout.LimbButton,"Limbs",overlay))
            LimbInput.Toggle.Invoke(windowsHost,[member]);
    }

    private void InteractiveAvatar(object canvas,CharacterSnapshot member,UiRect view,bool overlay=false)
    {
        if (view.Width<=0 || view.Height<=0) return;
        SelectAvatar(member);
        subject=member;

        SetLimbs(overlay);
        if (!overlay)
        {
            RegisterAvatar(member,view);
            Orbit(canvas,view);
        }
        pixelWidth=(int)view.Width;
        pixelHeight=(int)view.Height;
        PaintAvatar(canvas,view);
    }
}
