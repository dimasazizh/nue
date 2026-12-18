using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Nue.Unified;

// Layout and painting share the same rectangles, including pinned animals.
internal readonly record struct AnimalLayout(UiRect Area,UiRect View,UiRect Harness,UiRect Personal,UiRect Pack,UiRect Trash,float Scale)
{
    private static bool HasPersonal(CharacterSnapshot owner) =>
        owner.ItemGrid is {Width:>0,Height:>0} && !owner.ClosedSlots.Contains("main");

    internal static AnimalLayout Inventory(InventoryPage page,CharacterSnapshot owner)
    {
        float s=page.Scale;
        var storage=page.Storage;
        var area=new UiRect(page.Body,page.Top,storage.X+storage.Width-page.Body,storage.Height);
        var slot=new UiRect(area.X+16*s,area.Y+48*s,120*s,90*s);
        var trash=new UiRect(storage.X-164*s,area.Y+18*s,138*s,138*s);
        UiRect personal=default;
        var pack=storage with {Y=storage.Y+82*s,Height=storage.Height-82*s};
        var view=new UiRect(slot.X,area.Y+170*s,storage.X-slot.X-22*s,area.Height-180*s);
        if (HasPersonal(owner))
        {
            view=view with {Height=view.Height*.5f};
            float top=view.Y+view.Height+44*s;
            personal=view with {Y=top,Height=area.Y+area.Height-top};
        }
        return new(area,view,slot,personal,pack,trash,s);
    }

    internal static AnimalLayout Trade(TradeLayout layout,CharacterSnapshot owner)
    {
        float s=TradeLayout.S;
        var area=layout.Side;
        var slot=new UiRect(area.X+10*s,area.Y+62*s,96*s,72*s);
        var view=new UiRect(area.X+116*s,area.Y+40*s,area.Width-126*s,area.Height*.44f);
        float y=view.Y+view.Height+42*s;
        float height=area.Y+area.Height-y-10*s;
        var pack=new UiRect(area.X+10*s,y,area.Width-20*s,height);
        UiRect personal=default;
        if (HasPersonal(owner))
        {
            personal=pack with {Height=layout.HasBag?height*.35f:height};
            float offset=personal.Height+46*s;
            if (layout.HasBag) pack=pack with {Y=y+offset,Height=height-offset};
            else pack=default;
        }
        return new(area,view,slot,personal,pack,default,s);
    }

    internal UiRect Title(UiRect grid)=>new(grid.X,grid.Y-36*Scale,grid.Width,30*Scale);
}

internal static partial class EquipmentLayout
{
    private static void DockAnimal(object player,string id,List<UiControl> controls,CharacterSnapshot owner,
        AnimalLayout layout,bool bag)
    {
        var view=bag?layout.Pack:layout.Personal;
        var title=layout.Title(view);
        float s=layout.Scale;
        string key=bag?"backpack_content":"main";
        controls.RemoveAll(c=>c.Type!="Window" && !(view.Width>0 && (c.Name==key || c.Name=="ArrangeButton")) &&
            !(!bag && c.Name=="backpack_attach") && !c.Name.StartsWith("inventory-item-",StringComparison.Ordinal));
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            if (c.Type=="Window")
            {
                var bounds=bag?new UiRect(view.X,title.Y,view.Width,view.Height+36*s):layout.Area;
                controls[i]=c with {Bounds=bounds,Clip=bounds,Pickable=false,
                    Properties=new Dictionary<string,string>(c.Properties)
                        {["NueAnimal"]="1",["NueTradeOwner"]=owner.Id.ToString()}};
            }
            else if (c.Name=="ArrangeButton")
            {
                var button=title with {X=title.X+title.Width-112*s,Width=112*s};
                controls[i]=c with {Bounds=button,Clip=button,Caption="Arrange"};
            }
        }
        if (view.Width>0 && view.Height>0) InventoryPage.Grid(player,id,controls,owner,view,s);
        if (bag) return;
        var slot=layout.Harness;
        Position(controls,"backpack_attach",slot,slot.Width,slot.Height);
        FitItems(controls,owner);
    }
}

internal sealed partial class NativeInventory
{
    private static void AnimalLabels(object canvas,AnimalLayout layout,CharacterSnapshot owner)
    {
        float s=layout.Scale;
        var slot=layout.Harness;
        Caption(canvas,"BACKPACK",new(slot.X,slot.Y-22*s,slot.Width,20*s),13*s);
        void Label(string text,UiRect grid)
        {
            if (grid.Width>0) GridTitle(canvas,text,layout.Title(grid) with {Width=grid.Width-120*s},s);
        }
        Label("PERSONAL INVENTORY",layout.Personal);
        if (owner.ItemGrid is {BagWidth:>0,BagHeight:>0}) Label("BACKPACK",layout.Pack);
        else if (layout.Pack.Width>0) Caption(canvas,"No backpack equipped",layout.Title(layout.Pack),14*s);
    }
}
