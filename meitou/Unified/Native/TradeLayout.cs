using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal readonly record struct TradeLayout(bool Right)
{
    internal static UiRect Area;
    internal static float S;
    internal static UiRect Middle=>new(Area.X+Area.Width*.41f,Area.Y+58*S,Area.Width*.18f,Area.Height-58*S);
    internal UiRect Side=>new(Area.X+(Right?.596f:0)*Area.Width,Middle.Y,Area.Width*.404f,Middle.Height);
    internal float Pitch=>Math.Min(Side.Height*.50f/7,Side.Width/9);
    private float SlotPitch=>EquipmentLayout.ExtraSlots?Pitch:Pitch*7/5;
    internal float SlotWidth=>Math.Min((Side.Width-4*Pitch-48*S)/(EquipmentLayout.ExtraSlots?3:2),SlotPitch*1.45f);
    internal UiRect Preview=>new(Side.X+(Side.Width-Pitch*4-(EquipmentLayout.ExtraSlots?SlotWidth+6*S:0))/2,
        Side.Y+40*S,Pitch*4,Pitch*7);
    internal UiRect LimbButton
    {
        get
        {
            var bottom=Slot("boots");
            float w=Math.Min(Preview.Width,130*S), h=Math.Min(bottom.Height,28*S);
            return new(Preview.X+(Preview.Width-w)/2,bottom.Y+(bottom.Height-h)/2,w,h);
        }
    }
    internal UiRect AvatarView=>Preview with {Height=LimbButton.Y-Preview.Y-4*S};
    internal UiRect Slot(string key)
    {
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
    private static readonly bool[] hasBag=new bool[2];
    internal bool HasBag=>hasBag[Right?1:0];
    internal void SetBag(bool equipped)=>hasBag[Right?1:0]=equipped;
    // Each character frame is arranged before its associated bag.
    private static readonly float[] personalWidths=new float[2];
    internal void MeasurePersonal(UiRect grid,float gutter)
    {
        float width=grid.Width+(grid.Height>Grid(false).Height ? gutter : 0);
        personalWidths[Right?1:0]=width;
    }

    internal UiRect Grid(bool bag)
    {
        float y=Preview.Y+Preview.Height+42*S;
        float available=Side.Width-28*S;
        float personal=Math.Clamp(personalWidths[Right?1:0],168*S,available*.55f);
        float w=bag?available-personal:personal;
        if (!bag && !HasBag)
            return new(Side.X+(Side.Width-w)/2,y,w,Area.Y+Area.Height-y-8*S);
        return new(bag!=Right?Side.X+Side.Width-10*S-w:Side.X+10*S,y,w,Area.Y+Area.Height-y-8*S);
    }
}

internal static partial class EquipmentLayout
{
    private static bool TradeDock(object player,string id,List<UiControl> controls,bool barter=false)
    {
        bool right=id is "loot" or "loot-bag" || id==OverviewInventory.TradeSlot || id==OverviewInventory.TradeBag;
        if (!right && id is not ("inventory" or "bag")) return false;
        if (!barter && !OverviewInventory.HasTradePair)
        {
            controls.RemoveAll(c=>c.Type!="Window");
            for(int i=0;i<controls.Count;i++) controls[i]=controls[i] with {Pickable=false};
            return true;
        }
        bool bag=id is "bag" or "loot-bag" || id==OverviewInventory.TradeBag;
        var layout=new TradeLayout(right);
        var windows=Inventory.GetValue(player);
        if (layout.Side.Width<=0 || Owner.Invoke(windows,[id]) is not CharacterSnapshot owner ||
            owner.ItemGrid is not {} grid) return true;
        layout.SetBag(grid.BagWidth>0 && grid.BagHeight>0);
        if (owner.Animal)
        {
            DockAnimal(player,id,controls,owner,AnimalLayout.Trade(layout,owner),bag);
            return true;
        }
        if (!bag && controls.Find(c=>c.Name=="main") is {} main)
            layout.MeasurePersonal(main.Bounds,24*Convert.ToSingle(Scale.GetValue(player)));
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
        InventoryPage.Grid(player,id,controls,owner,view,s);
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
