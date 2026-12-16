using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Localisation;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    private const int TradeTab=11;
    internal static bool TradingPage=>shared && lastTab==TradeTab;
    internal static string? TradeSlot,TradeBag;
    private static CharacterId? partnerId;
    internal static bool HasTradePair=>TradingPage && partnerId!=null;
    private static int chooser,choicePage;
    private static class Pins
    {
        internal static readonly MethodInfo Free=AccessTools.Method(Inventory.PropertyType,"FreePinnedSlot"),
            Bag=AccessTools.Method(Inventory.PropertyType,"PinnedBagOf"),
            Set=AccessTools.Method(Host,"SetPinned",[typeof(string),typeof(bool)]);
        internal static readonly FieldInfo Map=AccessTools.Field(Inventory.PropertyType,"PinnedInventories");
    }

    private static void EndTrade(object player)
    {
        if (TradeSlot!=null)
        {
            var host=Screens.GetValue(player)!;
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
        chooser=choicePage=0;
        NativeInventory.ClearTrade();
    }

    private static void BindPartner(object player,CharacterSnapshot member)
    {
        var host=Screens.GetValue(player)!;
        var windows=Inventory.GetValue(player)!;
        var pins=(Dictionary<string,CharacterId>)Pins.Map.GetValue(windows)!;
        if (TradeSlot!=null && pins.TryGetValue(TradeSlot,out var bound) && bound==member.Id &&
            ((List<string>)Stack.GetValue(host)!).Contains(TradeSlot)) return;
        EndTrade(player);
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
        var available=snapshot.Characters.Where(c=>valid.Contains(c.Id) && !c.Animal)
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
            do index=(index+step+members.Length)%members.Length; while(index==skip);
            return index;
        }
        var change=NativeInventory.TradeHeader(canvas,left,right,Name(left),Name(right),a,b,members.Length);
        if (Math.Abs(change)==3)
        {
            chooser=chooser==change?0:change;
            choicePage=0;
            if (chooser==0) return;
            change=0;
        }
        if (change!=0)
        {
            chooser=0;
            if (members.Length==2)
            {
                EndTrade(player);
                NativeInventory.TradeSelect(player,right);
            }
            else if (Math.Abs(change)==1) NativeInventory.TradeSelect(player,members[Next(a,b,change)]);
            else BindPartner(player,members[Next(b,a,Math.Sign(change))]);
            return;
        }
        if (chooser!=0)
        {
            int chosen=NativeInventory.TradeChoices(canvas,members,Name,chooser<0?b:a,ref choicePage);
            if (chosen>=0)
            {
                if (chooser<0) NativeInventory.TradeSelect(player,members[chosen]);
                else BindPartner(player,members[chosen]);
                chooser=0;
            }
            return;
        }
        NativeInventory.BeginTradeBorders();
        foreach(var frame in ((System.Collections.IEnumerable)LastFrame.GetValue(Screens.GetValue(player))!).Cast<object>().ToArray())
        {
            if (FrameId.GetValue(frame) is not string id || Controls.GetValue(frame) is not IReadOnlyList<UiControl> controls) continue;
            if (id is "inventory" or "bag" || id==TradeSlot || id==TradeBag)
                NativeInventory.TradeCells(canvas,player,id,controls,s,id is "inventory" or "bag"?left.Id:right.Id);
        }
        NativeInventory.TradePreview(canvas,left,right);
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

    internal static int TradeHeader(object canvas,CharacterSnapshot left,CharacterSnapshot right,
        string first,string second,int a,int b,int count)
    {
        float s=TradeLayout.S;
        var area=TradeLayout.Area;
        NativeHud.Panel(canvas,area with {Height=46*s});
        int Selector(bool other,string name,int index)
        {
            float x=other?area.X+area.Width-340*s:area.X+8*s;
            ulong key=other?0x4e55a020UL:0x4e55a010UL;
            UiRect Rect(float dx,float w)=>new(x+dx*s,area.Y+6*s,w*s,34*s);
            if (InventoryButton(canvas,key,Rect(0,34),"<",false)) return -1;
            if (InventoryButton(canvas,key+1,Rect(40,180),name,true)) return other?3:-3;
            if (InventoryButton(canvas,key+2,Rect(226,34),">",false)) return 1;
            Caption(canvas,$"{index+1} / {count}",Rect(262,70),13*s);
            return 0;
        }
        var delta=left.Position-right.Position;
        float distance=MathF.Sqrt(delta.X*delta.X+delta.Z*delta.Z);
        string status=distance<=60?"Close enough to trade":distance>1000?"Out of trading range":"Trade range depends on location and custody";
        Caption(canvas,status,new(area.X+350*s,area.Y,area.Width-700*s,46*s),15*s);
        NativeHud.Panel(canvas,new TradeLayout(false).Side);
        NativeHud.Panel(canvas,TradeLayout.Middle);
        NativeHud.Panel(canvas,new TradeLayout(true).Side);
        int l=Selector(false,first,a),r=Selector(true,second,b);
        return l!=0?l:r==3?3:r*2;
    }

    internal static int TradeChoices(object canvas,CharacterSnapshot[] members,Func<CharacterSnapshot,string> name,
        int excluded,ref int page)
    {
        float s=TradeLayout.S;
        var area=TradeLayout.Area;
        var panel=area with {Y=area.Y+52*s,Height=area.Height-52*s};
        RegisterOverlay.Invoke(Input.GetValue(canvas),[panel]);
        NativeHud.Panel(canvas,panel);
        const ulong key=0x4e55b000;
        int columns=Math.Max(1,(int)(panel.Width/(230*s)));
        int capacity=columns*Math.Max(1,(int)((panel.Height-70*s)/(48*s)));
        float pitch=(panel.Width-24*s)/columns;
        int pages=(members.Length+capacity-1)/capacity;
        page=Math.Min(page,pages-1);
        for(int i=0;i<capacity && page*capacity+i<members.Length;i++)
        {
            int index=page*capacity+i;
            var rect=new UiRect(panel.X+12*s+i%columns*pitch,panel.Y+(12+48*(i/columns))*s,pitch-6*s,40*s);
            string title=name(members[index]);
            if (index==excluded) Caption(canvas,title+" (other side)",rect,14*s);
            else if (InventoryButton(canvas,key+(ulong)i,rect,title,false)) return index;
        }
        if (pages>1)
        {
            var prev=new UiRect(panel.X+16*s,panel.Y+panel.Height-48*s,110*s,34*s);
            if (InventoryButton(canvas,key-1,prev,"Previous",false)) page=(page+pages-1)%pages;
            if (InventoryButton(canvas,key-2,prev with {X=prev.X+120*s},"Next",false)) page=(page+1)%pages;
        }
        return -1;
    }

    private static readonly List<(UiRect Bounds,Vector4 Color)> tradeBorders=[];
    internal static void BeginTradeBorders()=>tradeBorders.Clear();
    private static class TradeQuality
    {
        internal static readonly PropertyInfo Tips=AccessTools.Property(PlayerType,"TooltipRuntime");
        internal static readonly MethodInfo Grade=AccessTools.Method(Tips.PropertyType,"ItemGrade",[typeof(string)]);
        internal static readonly MethodInfo Color=AccessTools.Method(NativeHud.Ui("Hud.MeitouInventoryWindows"),"ItemQualityColour");
    }

    internal static void TradeCells(object canvas,object player,string id,IReadOnlyList<UiControl> controls,float s,CharacterId owner)
    {
        // An inventory frame can outlive a selection change by one UI pass.
        var root=controls.FirstOrDefault(c=>c.Type=="Window");
        if (root?.Properties.GetValueOrDefault("NueTradeOwner")!=owner.ToString()) return;
        NativeArtwork.SetPlayer(player);
        InventoryPage.Active=true;
        PaintCells(canvas,player,id,controls,s);
        if (!pageQuality || id=="bag" || id==OverviewInventory.TradeBag) return;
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

    internal static void TradePreview(object canvas,CharacterSnapshot left,CharacterSnapshot right)
    {
        primary.TradeSide(canvas,left,false);
        partner.TradeSide(canvas,right,true);
        // Finish the slot outlines after both the item art and the inset labels.
        var renderer=Renderer.GetValue(canvas);
        foreach(var (bounds,color) in tradeBorders)
            Meter.Invoke(renderer,[bounds,Vector4.Zero,0f,color,Math.Max(1f,TradeLayout.S),0f]);
    }

    private void TradeSide(object canvas,CharacterSnapshot member,bool right)
    {
        var layout=new TradeLayout(right);
        float s=TradeLayout.S;
        var side=layout.Side;
        if (member.ItemGrid is not {} grid)
        {
            subject=null;
            Caption(canvas,"Loading inventory...",layout.Preview,14*s);
            return;
        }
        float load=grid.CarryCapacity>0?(grid.TotalWeight/grid.CarryCapacity??0):0;
        var (burden,_)=((string,string?))Burden.Invoke(null,[member.Hud?.Encumbrance ?? grid.Burden])!;
        Caption(canvas,"ENCUMBRANCE   "+burden,new(side.X,side.Y,side.Width*.45f,36*s),14*s);
        Gauge(canvas,new(side.X+side.Width*.48f,side.Y+13*s,side.Width*.16f,10*s),load,
            load>1?new Vector4(.9f,.34f,.2f,1):new Vector4(.6f,.75f,.45f,1));
        Caption(canvas,$"{grid.TotalWeight:0} / {grid.CarryCapacity:0} kg",
            new(side.X+side.Width*.68f,side.Y,side.Width*.32f,36*s),14*s);
        foreach(var (box,title) in EquipmentLayout.TradeLabels(layout))
            Caption(canvas,title,box with {Y=box.Y+2*s,Height=14*s},12*s);
        foreach(bool bag in new[]{false,true})
        {
            var r=layout.Grid(bag);
            GridTitle(canvas,bag?"BACKPACK":"PERSONAL",new(r.X,r.Y-33*s,r.Width-84*s,27*s),s);
        }
        if (lastOwner!=member.Id)
        {
            lastOwner=member.Id;
            image=null;
            poseRig=null;
            framePoints=null;
            poseState.Reset();
            yaw=.12f;
            zoom=1;
        }
        subject=member;
        var view=layout.Preview;
        Orbit(canvas,view);
        pixelWidth=(int)view.Width;
        pixelHeight=(int)view.Height;
        if (image is {} sampled)
            Texture.Invoke(Renderer.GetValue(canvas),[sampled,view,new Vector4(0,0,1,1),Vector4.One,0f,true,null,0f,0f,0f,0f]);
    }
}
