using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal readonly record struct TradeLayout(bool Right,int Extra=-1)
{
    internal static UiRect Area;
    internal static float S;
    internal static int Count=>OverviewInventory.More.Count+2;
    internal int Index=>Right?Count-1:Extra+1;
    internal static UiRect Column(int index)
    {
        float tip=Count==3?Area.Width*.16f:0;
        float width=(Area.Width-tip)/Count;
        float x=index<0?0:tip+index*width;
        return new(Area.X+x+4*S,Area.Y+58*S,(index<0?tip:width)-8*S,Area.Height-58*S);
    }
    internal static UiRect Middle=>Count==3?Column(-1):new(Area.X+Area.Width*.41f,Area.Y+58*S,Area.Width*.18f,Area.Height-58*S);
    internal UiRect Side=>Count>2?Column(Index):new(Area.X+(Right?.596f:0)*Area.Width,Middle.Y,Area.Width*.404f,Middle.Height);
    internal float Pitch=>Math.Min(Side.Height*.50f/7,Side.Width/9);
    private float SlotPitch=>EquipmentLayout.ExtraSlots?Pitch:Pitch*7/EquipmentLayout.RightSlots.Length;
    internal float SlotWidth=>Math.Min((Side.Width-4*Pitch-48*S)/(EquipmentLayout.ExtraSlots?3:2),SlotPitch*1.45f);
    internal UiRect Preview=>Count>2?new(Side.X+Side.Width/2-Pitch*2,Side.Y+40*S,Pitch*4,Pitch*(EquipmentLayout.ExtraSlots?7:6)):new(Side.X+(Side.Width-Pitch*4-(EquipmentLayout.ExtraSlots?SlotWidth+6*S:0))/2,
        Side.Y+40*S,Pitch*4,Pitch*7);
    internal UiRect LimbButton
    {
        get
        {
            if(Count>2) return new(Preview.X+Preview.Width*.2f,Preview.Y+Pitch*6-30*S,Preview.Width*.6f,26*S);
            var bottom=Slot("boots");
            float w=Math.Min(Preview.Width,130*S), h=Math.Min(bottom.Height,28*S);
            return new(Preview.X+(Preview.Width-w)/2,bottom.Y+(bottom.Height-h)/2,w,h);
        }
    }
    internal UiRect AvatarView=>Preview with {Height=LimbButton.Y-Preview.Y-4*S};
    internal UiRect Slot(string key)
    {
        if(Count>2) return CompactSlot(key);
        bool pack=key=="backpack_attach";
        int row=Array.IndexOf(EquipmentLayout.RightSlots,key);
        float x=Preview.X+Preview.Width+10*S;
        if (pack && EquipmentLayout.ExtraSlots) {row=0;x+=SlotWidth+6*S;}
        else if (row<0)
        {
            row=Array.IndexOf(EquipmentLayout.LeftSlots,key);
            x=Preview.X-10*S-SlotWidth;
        }
        return new(x,Preview.Y+row*SlotPitch,SlotWidth,SlotPitch-4*S);
    }
    private static readonly string[] CompactLeft=["eyes_hats","head","eyes_eyes","neck","armour","shirt"];
    private static readonly string[] SimpleWithNeck=["back","back_2","head","lw_neck","armour","shirt"];
    private static readonly string[] CompactRight=["gloves","belt","eyes_belts","legs","boots","backpack_attach"];
    private static readonly string[] SimpleLeft=["back","back_2","head","armour","shirt"];
    private static readonly string[] SimpleRight=["hip","backpack_attach","belt","legs","boots"];
    private UiRect CompactSlot(string key)
    {
        float width=Math.Min(Pitch*1.35f,(Side.Width-Preview.Width)/2-10*S);
        int weapon=key switch {"back"=>0,"back_2"=>1,"hip"=>2,_=>-1};
        if(EquipmentLayout.ExtraSlots && weapon>=0)
            return new(Side.X+(Side.Width-width)/2+(weapon-1)*(width+6*S),Preview.Y+6*Pitch,width,Pitch-4*S);
        if (key=="lw_neck" && EquipmentLayout.ExtraSlots) key="neck";
        var left=EquipmentLayout.ExtraSlots?CompactLeft:EquipmentLayout.LivingNeck?SimpleWithNeck:SimpleLeft;
        var right=EquipmentLayout.ExtraSlots?CompactRight:SimpleRight;
        int row=Array.IndexOf(left,key);
        float x=Side.X+5*S;
        if(row<0) {row=Array.IndexOf(right,key);x=Side.X+Side.Width-width-5*S;}
        float step=Pitch*6/left.Length;
        return new(x,Preview.Y+step*row,width,step-4*S);
    }
    private static readonly bool[] hasBag=new bool[4];
    internal bool HasBag=>hasBag[Index];
    private static readonly float[] personalShare=new float[4];
    internal void SetBag(int columns,int rows,int personalColumns)
    {
        hasBag[Index]=columns>0 && rows>0;
        personalShare[Index]=HasBag && columns<=12 && personalColumns>0
            ? Math.Clamp((float)personalColumns/(personalColumns+columns),.4f,.6f) : 0;
    }
    // Each character frame is arranged before its associated bag.
    private static readonly float[] personalWidths=new float[4];
    private static readonly float[] packWidths=new float[4];
    internal void MeasurePersonal(UiRect grid,float gutter,int columns,int packColumns,int packRows)
    {
        float cell=grid.Width/Math.Max(1,columns);
        float height=Area.Y+Area.Height-Preview.Y-Preview.Height-50*S;
        personalWidths[Index]=grid.Width+(grid.Height>height ? gutter : 0);
        packWidths[Index]=cell*packColumns+(cell*packRows>height ? gutter : 0);
    }

    internal UiRect Grid(bool bag)
    {
        float y=Preview.Y+Preview.Height+42*S;
        float h=Math.Max(1,Area.Y+Area.Height-y-8*S);
        float width=Side.Width-(Count>2?12:20)*S;
        if (!HasBag || (Count>2 && personalShare[Index]==0))
        {
            float split=HasBag?h*.43f:h;
            float w=Math.Min(width,Math.Max(168*S,bag?packWidths[Index]:personalWidths[Index]));
            return new(Side.X+(Side.Width-w)/2,bag?y+split+38*S:y,w,bag?Math.Max(1,h-split-38*S):split);
        }
        float gap=8*S, available=width-gap;
        float personal=Math.Max(168*S,personalWidths[Index]);
        float pack=Math.Max(168*S,packWidths[Index]);
        if (personal+pack>available)
        {
            personal=Count>2 ? available*personalShare[Index] : Math.Min(personal,available*.55f);
            pack=available-personal;
        }
        float start=Side.X+(Side.Width-personal-gap-pack)/2;
        return new(start+(bag?personal+gap:0),y,bag?pack:personal,h);
    }
}

internal static partial class EquipmentLayout
{
    private static bool TradeDock(object player,string id,List<UiControl> controls,bool barter=false)
    {
        bool right=id is "loot" or "loot-bag" || id==OverviewInventory.TradeSlot || id==OverviewInventory.TradeBag;
        int extra=OverviewInventory.ExtraIndex(id);
        if (extra<0 && !right && id is not ("inventory" or "bag")) return false;
        if (extra<0 && !barter && !OverviewInventory.HasTradePair)
        {
            controls.RemoveAll(c=>c.Type!="Window");
            for(int i=0;i<controls.Count;i++) controls[i]=controls[i] with {Pickable=false};
            return true;
        }
        bool bag=id is "bag" or "loot-bag" || OverviewInventory.IsTradeBag(id);
        var layout=new TradeLayout(right,extra);
        var windows=Inventory.GetValue(player);
        if (layout.Side.Width<=0 || Owner.Invoke(windows,[id]) is not CharacterSnapshot owner ||
            owner.ItemGrid is not {} grid) return true;
        layout.SetBag(grid.BagWidth,grid.BagHeight,grid.Width);
        if (owner.Animal)
        {
            DockAnimal(player,id,controls,owner,AnimalLayout.Trade(layout,owner),bag);
            return true;
        }
        if (!bag && controls.Find(c=>c.Name=="main") is {} main)
            layout.MeasurePersonal(main.Bounds,24*Convert.ToSingle(Scale.GetValue(player)),grid.Width,grid.BagWidth,grid.BagHeight);
        var view=layout.Grid(bag);
        float s=TradeLayout.S;
        string key=bag?"backpack_content":"main";
        controls.RemoveAll(c=>c.Type!="Window" && c.Name!=key && c.Name!="ArrangeButton" &&
            !c.Name.StartsWith("inventory-item-",StringComparison.Ordinal) &&
            (bag || !Tiles.Any(t=>t.Key==c.Name)));
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            if (c.Type=="Window")
            {
                var bounds=bag?view with {Y=view.Y-36*s,Height=view.Height+36*s}:layout.Side;
                controls[i]=c with {Bounds=bounds,Clip=bounds,Pickable=false,
                    Properties=new Dictionary<string,string>(c.Properties){["NueTradeOwner"]=owner.Id.ToString()}};
            }
            if (c.Name=="ArrangeButton")
            {
                var b=new UiRect(view.X+view.Width-80*s,view.Y-33*s,80*s,27*s);
                controls[i]=c with {Bounds=b,Clip=b,Caption="Arrange"};
            }
        }
        InventoryPage.Grid(player,id,controls,owner,view,s,center:true);
        if (bag) return true;
        var held=Held.GetValue(windows) as HeldItemView;
        foreach(var name in LeftSlots.Concat(RightSlots))
        {
            bool inner=RightSlots.Contains(name);
            int row=Array.IndexOf(inner?RightSlots:LeftSlots,name);
            var b=layout.Slot(name);
            string section=name=="back_2"?"back":name;
            int i=controls.FindIndex(c=>c.Name==section);
            if (i<0) continue;
            var c=controls[i];
            bool occupied=grid.Items.Any(item=>item.Section==section &&
                (section!="back" || item.Y<=row && item.Y+item.Height>row));
            var props=new Dictionary<string,string>(c.Properties)
                {["TileSize"]=FormattableString.Invariant($"{b.Width} {b.Height}"),["NueTrade"]="1"};
            props.Remove("NueEmptyGear");
            if (!occupied) props["NueEmptyGear"]="1";
            if (section=="back") props["NuePrimaryRow"]=row.ToString();
            bool blocked=name=="back_2" && (grid.Items.Any(item=>item.Section=="back" && item.Height>1) ||
                held!=null && (held.Rotated?held.Width:held.Height)>1);
            if (blocked) props["State"]="disabled";
            var slot=c with {Name=name,Bounds=b,Clip=b,Properties=props,Enabled=c.Enabled&&!blocked};
            if (name=="back_2") controls.Insert(i+1,slot);
            else controls[i]=slot;
        }
        FitItems(controls,owner);
        return true;
    }

    internal static IEnumerable<(UiRect Box,string Title)> TradeLabels(TradeLayout layout)
    {
        foreach(var key in LeftSlots.Concat(RightSlots))
        {
            yield return (layout.Slot(key),key=="back_2"?"Primary II":Tiles.First(t=>t.Key==key).Title);
        }
    }
}
