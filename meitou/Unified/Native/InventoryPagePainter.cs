using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Simulation;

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
        InventoryPage.Active=!OverviewInventory.FadingInventory;
        PaintCells(canvas,player,id,controls,page.Scale);
        if (id=="bag")
        {
            string title=controls.First(c=>c.Type=="Window").Caption;
            Caption(canvas,string.IsNullOrWhiteSpace(title)?"Backpack":title,
                page.BagTitle with {Width=page.BagTitle.Width-116*page.Scale},14*page.Scale);
        }
    }

    // Paint just the inventory contents. Native controls retain their screen IDs
    // for inventory picking, tooltips, item transfers and scroll actions.
    private static void PaintCells(object canvas,object player,string id,IReadOnlyList<UiControl> controls,float scale)
    {
        var input=Input.GetValue(canvas);
        var renderer=Renderer.GetValue(canvas);
        var ptr=(Vector2)Pointer.GetValue(input)!;
        var down=PaintMethods.Down.GetValue(input);
        if (!OverviewInventory.FadingInventory) PaintMethods.Cover.Invoke(input,[controls]);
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
                else if (c.Skin.Contains("InventorySlot",StringComparison.Ordinal))
                    PaintMethods.Slot.Invoke(null,[canvas,c,scale,pageDark]);
                else if (c.Name.EndsWith("-background",StringComparison.Ordinal))
                    PaintMethods.Background.Invoke(null,[canvas,player,c,hovered,pageQuality,scale]);
                else if (c.Name.EndsWith("-icon",StringComparison.Ordinal))
                    LimbInput.Icon.Invoke(null,[canvas,LimbInput.Textures.GetValue(player),c]);
                else if (c.Type=="Button")
                {
                    var method=c.Name.StartsWith("slot-vis-",StringComparison.Ordinal)?PaintMethods.Eye:PaintMethods.Button;
                    method.Invoke(null,[canvas,c,ptr,down,scale]);
                }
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
        ulong key=id switch {"inventory"=>0x4e558010UL,"bag"=>0x4e558011UL,_=>0x4e558012UL};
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
        partner.subject=null;
    }

    internal static void Details(object canvas,object player,CharacterSnapshot owner,UiRect row,float s)
    {
        NativeHud.Panel(canvas,row);
        float u=row.Width/1440;
        UiRect Cell(float x,float w)=>new(row.X+x*u,row.Y,w*u,row.Height);
        string funds=Session.GetValue(player) is WorldSession session ? $"c.{session.World.Player.Money:N0}" : "-";
        Caption(canvas,"Money   "+funds,Cell(0,160),15*s);
        var grid=owner.ItemGrid;
        Caption(canvas,"Weight",Cell(160,76),14*s);
        float fraction=grid is {CarryCapacity:>0} ? (grid.TotalWeight/grid.CarryCapacity ?? 0f) : 0;
        Gauge(canvas,Cell(240,200) with {Y=row.Y+15*s,Height=14*s},fraction,
            fraction>1 ? new Vector4(.85f,.31f,.17f,1) : new Vector4(.55f,.71f,.39f,1));
        Caption(canvas,grid==null?"-":$"{grid.TotalWeight:0} / {grid.CarryCapacity:0} kg",Cell(444,130),14*s);
        var (burden,_)=((string,string?))Burden.Invoke(null,[owner.Hud?.Encumbrance ?? grid?.Burden ?? 1f])!;
        string disguise=owner.Disguise?.Faction ?? "";
        string master=owner.Slave?.Owner ?? "";
        string looks=owner.Slave is {} slave ? $"{(int)(slave.Looks*100)}%" : "-";
        Caption(canvas,"Encumbrance   "+burden,Cell(580,230),14*s);
        Caption(canvas,"Disguise   "+(disguise.Length==0?"None":disguise),Cell(816,210),14*s);
        Caption(canvas,"Slave of   "+(master.Length==0?"-":master),Cell(1032,206),14*s);
        Caption(canvas,"Looks like slave   "+looks,Cell(1244,190),14*s);
    }

    private static void Gauge(object canvas,UiRect track,float value,Vector4 color)
    {
        var renderer=Renderer.GetValue(canvas);
        Meter.Invoke(renderer,[track,new Vector4(.06f,.05f,.04f,1),1f,null,1f,0f]);
        if (value>0) Meter.Invoke(renderer,[track with {Width=track.Width*Math.Min(value,1)},color,1f,null,1f,0f]);
    }
}
