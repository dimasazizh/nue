using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static bool pageDark,pageQuality;

    private static class PaintMethods
    {
        private static MethodInfo Method(string name)=>AccessTools.Method(NativeHud.Ui("Hud.MeitouInventoryWindows"),name);
        internal static readonly MethodInfo Slot=Method("DrawInventorySlot"), Background=Method("DrawItemBackground"),
            Button=Method("DrawForgedControlButton"), Eye=Method("DrawSlotVisibilityToggle"),
            Scroll=Method("DrawScrollPart"), Text=Method("DrawAlignedText");
        internal static readonly MethodInfo Measure=AccessTools.Method(Renderer.PropertyType,"MeasureText",
            [typeof(string),typeof(float),typeof(float),typeof(bool)]);
        internal static readonly MethodInfo Clip=AccessTools.Method(Renderer.PropertyType,"PushClip"),
            Pop=AccessTools.Method(Renderer.PropertyType,"PopClip"),
            Cover=AccessTools.Method(Input.PropertyType,"CoverWith",[typeof(IReadOnlyList<UiControl>)]);
        internal static readonly PropertyInfo Down=AccessTools.Property(Input.PropertyType,"LeftDown");
    }

    internal static void PageControls(object canvas,object player,string id,IReadOnlyList<UiControl> controls)
    {
        if (!ObserveBounds(id,controls) || !windows.ContainsKey(id)) return;
        var page=InventoryPage.Current;
        if (page.Scale<=0) return;
        NativeArtwork.SetPlayer(player);
        InventoryPage.Active=!OverviewInventory.FadingInventory;
        bool bagTitle=id=="bag" && !controls.Any(c=>c.Properties.ContainsKey("NueAnimal"));
        if (bagTitle) NativeArtwork.Skin(canvas)?.Metal(page.BagTitle);
        PaintCells(canvas,player,id,controls,page.Scale);
        if (bagTitle)
        {
            string title=controls.First(c=>c.Type=="Window").Caption;
            GridTitle(canvas,string.IsNullOrWhiteSpace(title)?"Backpack":title,
                page.BagTitle with {Width=page.BagTitle.Width-122*page.Scale},page.Scale);
        }
    }

    private static void GridTitle(object canvas,string title,UiRect bounds,float scale)
    {
        var renderer=Renderer.GetValue(canvas);
        float size=14*scale;
        var fit=Fit.Invoke(renderer,[title,bounds.Width,size,0f,false]);
        float width=(float)PaintMethods.Measure.Invoke(renderer,[fit,size,0f,false])!;
        Text.Invoke(canvas,[fit,bounds with {Width=width},size,new Vector4(.95f,.87f,.72f,1),0f,false]);
    }

    // Paint just the inventory contents. Native controls retain their screen IDs
    // for inventory picking, tooltips, item transfers and scroll actions.
    private static void PaintCells(object canvas,object player,string id,IReadOnlyList<UiControl> controls,float scale)
    {
        var painter=Renderer.GetValue(canvas);
        float progress=MoveFx && bags.TryGetValue(id,out var start)?Smooth(Phase(start,200)):1;
        if (progress<1)
        {
            PushAlpha.Invoke(painter,[progress]);
            PushShift.Invoke(painter,[new Vector2(0,10*scale*(1-progress))]);
        }
        try { PaintContents(canvas,player,id,controls,scale); }
        finally
        {
            if (progress<1)
            {
                PopShift.Invoke(painter,null);
                PopAlpha.Invoke(painter,null);
            }
        }
    }

    private static void PaintContents(object canvas,object player,string id,IReadOnlyList<UiControl> controls,float scale)
    {
        var inventory=Inventory.GetValue(player)!;
        var held=LimbInput.Held.GetValue(inventory) as HeldItemView;
        var member=held!=null && GearFx?Owner.Invoke(inventory,[id]) as CharacterSnapshot:null;
        var input=Input.GetValue(canvas);
        var renderer=Renderer.GetValue(canvas);
        var ptr=(Vector2)Pointer.GetValue(input)!;
        var down=PaintMethods.Down.GetValue(input);
        if (!OverviewInventory.FadingInventory) PaintMethods.Cover.Invoke(input,[controls]);
        NativeArtwork.Skin(canvas)?.Cells(controls,scale);
        var hovered=controls.LastOrDefault(c=>c.Properties.ContainsKey("tooltip_item") &&
            c.Bounds.Contains(ptr.X,ptr.Y) && (c.Clip==null || c.Clip.Value.Contains(ptr.X,ptr.Y)))?.Properties["tooltip_item"];
        foreach(var c in controls)
        {
            var r=c.Bounds;
            if (c.Type=="Window" || r.Width<=0 || r.Height<=0) continue;
            if (c.Clip is {} clip)
            {
                var visible=r.Intersect(clip);
                if (visible.Width<=0 || visible.Height<=0) continue;
                PaintMethods.Clip.Invoke(renderer,[clip]);
            }
            try
            {
                if (c.Name.StartsWith("inventory-scroll",StringComparison.Ordinal))
                    PaintMethods.Scroll.Invoke(null,[canvas,c,ptr,scale]);
                else if (IsGear(c.Name) && c.Skin.Contains("InventorySlot",StringComparison.Ordinal))
                    SlotFeedback(canvas,id,c,member,inventory,held,ptr,scale);
                else if (c.Skin.Contains("InventorySlot",StringComparison.Ordinal))
                    PaintMethods.Slot.Invoke(null,[canvas,c,scale,pageDark]);
                else if (c.Name.EndsWith("-background",StringComparison.Ordinal))
                    PaintMethods.Background.Invoke(null,[canvas,player,c,HoverFx?null:hovered,pageQuality,scale]);
                else if (c.Name.EndsWith("-icon",StringComparison.Ordinal))
                {
                    if (!flights.ContainsKey(c.Name[..^5]))
                        LimbInput.DrawIcon(canvas,player,LimbInput.Textures.GetValue(player),c,scale);
                }
                else if (c.Properties.ContainsKey("tooltip_item"))
                {
                    ItemGlow(canvas,player,c,hovered,scale,cells.TryGetValue(c.Name,out var item) && item.Gear);
                    if (!string.IsNullOrEmpty(c.Caption))
                        PaintMethods.Text.Invoke(null,[canvas,c,false,QuantityScale(c,scale)]);
                }
                else if (c.Type=="Button")
                {
                    var method=c.Name.StartsWith("slot-vis-",StringComparison.Ordinal)?PaintMethods.Eye:PaintMethods.Button;
                    method.Invoke(null,[canvas,c,ptr,down,scale]);
                }
                else if (c.Name=="InventoryMainTitle")
                    GridTitle(canvas,c.Caption,r,scale);
                else if (EquipmentLayout.EquipmentCaption(c.Name))
                    Caption(canvas,c.Caption,r,13*scale);
                else if (c.Type is "TextBox" or "EditBox" && !string.IsNullOrEmpty(c.Caption))
                    PaintMethods.Text.Invoke(null,[canvas,c,false,scale]);
                else if (c.Name.EndsWith("-charge",StringComparison.Ordinal) || c.Name.EndsWith("-charge-track",StringComparison.Ordinal))
                    Meter.Invoke(renderer,[r,c.Name.EndsWith("-charge",StringComparison.Ordinal)?
                        new Vector4(.55f,.8f,.33f,1):new Vector4(.04f,.03f,.02f,.9f),1f,null,1f,0f]);
                else if (c.Type=="Widget" && c.Background.W>.01f && string.IsNullOrEmpty(c.Skin))
                    Meter.Invoke(renderer,[r,c.Background,2*scale,null,1f,0f]);
            }
            finally { if (c.Clip!=null) PaintMethods.Pop.Invoke(renderer,null); }
        }
        if (controls.Any(c=>c.Name is "main" or "backpack_content"))
            HorizontalScroll(canvas,id,scale);
    }

    private static void HorizontalScroll(object canvas,string id,float scale)
    {
        if (!InventoryPage.Track(id,out var view,out float offset,out float maximum)) return;
        var input=Input.GetValue(canvas);
        var renderer=Renderer.GetValue(canvas);
        var ptr=(Vector2)Pointer.GetValue(input)!;
        var track=new UiRect(view.X,view.Y+view.Height+2*scale,view.Width,16*scale);
        float thumb=track.Width*track.Width/(track.Width+maximum);
        int extra=OverviewInventory.ExtraIndex(id);
        ulong key=extra>=0?0x4e558020UL+(ulong)(2*extra+(OverviewInventory.IsTradeBag(id)?1:0)):id switch {"inventory"=>0x4e558010UL,"bag"=>0x4e558011UL,"loot"=>0x4e558013UL,_ when OverviewInventory.IsTradeSlot(id)=>0x4e558013UL,_=>0x4e558012UL};
        RegisterOverlay.Invoke(input,[track]);
        Interact.Invoke(input,[key,track,"Scroll horizontally",false,true]);
        if (ActiveId.GetValue(input) is ulong active && active==key)
        {
            offset=maximum*Math.Clamp((ptr.X-track.X-thumb/2)/Math.Max(1,track.Width-thumb),0,1);
            InventoryPage.Pan(id,offset);
        }
        Meter.Invoke(renderer,[track,new Vector4(.08f,.07f,.05f,.9f),2f,null,1f,0f]);
        Meter.Invoke(renderer,[track with {X=track.X+(track.Width-thumb)*offset/maximum,Width=thumb},
            new Vector4(.63f,.53f,.37f,1),2f,null,1f,0f]);
    }

    internal static void FinishPage(object canvas,object player)
    {
        primary.Show(canvas,player,"inventory");
        PaintFlights(canvas,player,InventoryPage.Current.Scale);
        partner.subject=null;
    }

    internal static void Details(object canvas,object player,CharacterSnapshot owner,UiRect row,float s)
    {
        float u=row.Width/1440;
        UiRect Cell(float x,float w)=>new(row.X+x*u,row.Y,w*u,row.Height);
        string funds=Session.GetValue(player) is ClientSession session ? $"c.{session.CurrentSnapshot.Viewer.Money:N0}" : "-";
        var renderer=Renderer.GetValue(canvas);
        float previousEnd=row.X;
        float InkWidth(string text,UiRect cell,float size)
        {
            var fit=Fit.Invoke(renderer,[text,cell.Width,size,0f,false]);
            return (float)PaintMethods.Measure.Invoke(renderer,[fit,size,0f,false])!;
        }
        void Value(string text,float x,float width,float size=14)
        {
            var bounds=Cell(x,width);
            Caption(canvas,text,bounds,size*s);
            previousEnd=bounds.X+(bounds.Width+InkWidth(text,bounds,size*s))/2;
        }
        void Title(string text,float x,float width)
        {
            var bounds=Cell(x,width);
            if (x>0)
            {
                float start=bounds.X+(bounds.Width-InkWidth(text,bounds,13*s))/2;
                float centre=(previousEnd+start)/2;
                var divider=new UiRect(centre-7*s,row.Y,14*s,row.Height);
                Text.Invoke(canvas,["|",divider,16*s,new Vector4(.58f,.51f,.40f,1),0f,false]);
            }
            Caption(canvas,text,bounds,13*s);
            Caption(canvas,text,bounds with {X=bounds.X+.6f*s},13*s);
        }
        Title("MONEY",0,76);
        Value(funds,76,170,15);
        var grid=owner.ItemGrid;
        Title("WEIGHT",266,70);
        float fraction=grid is {CarryCapacity:>0} ? (grid.TotalWeight/grid.CarryCapacity ?? 0f) : 0;
        Gauge(canvas,Cell(340,100) with {Y=row.Y+15*s,Height=14*s},fraction,
            fraction>1 ? new Vector4(.85f,.31f,.17f,1) : new Vector4(.55f,.71f,.39f,1));
        Value(grid==null?"-":$"{grid.TotalWeight:0} / {grid.CarryCapacity:0} kg",444,122);
        var (burden,_)=((string,string?))Burden.Invoke(null,[owner.Hud?.Encumbrance ?? grid?.Burden ?? 1f])!;
        string disguise=owner.Disguise?.Faction ?? "";
        string master=owner.Slave?.Owner ?? "";
        string looks=owner.Slave is {} slave ? $"{(int)(slave.Looks*100)}%" : "-";
        Title("ENCUMBRANCE",586,112);
        Value(burden,698,105);
        Title("DISGUISE",823,73);
        Value(disguise.Length==0?"None":disguise,896,123);
        Title("SLAVE OF",1039,73);
        Value(master.Length==0?"-":master,1112,119);
        Title("LOOKS LIKE SLAVE",1251,129);
        Caption(canvas,looks,Cell(1380,54),14*s);
    }

    private static void Gauge(object canvas,UiRect track,float value,Vector4 color)
    {
        var renderer=Renderer.GetValue(canvas);
        Meter.Invoke(renderer,[track,new Vector4(.06f,.05f,.04f,1),1f,null,1f,0f]);
        if (value>0) Meter.Invoke(renderer,[track with {Width=track.Width*Math.Min(value,1)},color,1f,null,1f,0f]);
    }
}
