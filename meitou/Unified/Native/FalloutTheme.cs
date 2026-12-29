using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static partial class NativeArtwork
{
    // Text-free hardware and CRT samples from the supplied mockups, in atlas pixels.
    private static readonly UiRect Iron=new(2,2,126,56);
    private static readonly UiRect Glass=new(131,2,196,135);
    private static readonly UiRect Lamp=new(330,2,35,104);
    private static readonly UiRect Dials=new(368,2,44,102);
    private static readonly UiRect Speaker=new(2,140,96,155);
    private static readonly UiRect Bolt=new(267,140,13,13);
    private static readonly UiRect Vent=new(283,140,47,43);
    private static readonly UiRect Gauge=new(333,140,61,67);
    private static readonly UiRect Button=new(441,140,18,30);
    private static readonly UiRect Gold=new(462,140,15,30);

    private static UnifiedMod.Options? themeOptions;
    private static string atlasPath="";
    internal static bool Fallout => themeOptions?.Theme=="Fallout";
    internal sealed class DockDraw(object instance)
    {
        internal readonly string Name=instance.GetType().Name;
        internal UiRect Bounds=>(UiRect)AccessTools.Property(instance.GetType(),"LastBounds").GetValue(instance)!;
        internal bool Painted;
    }
    private static DockDraw? currentDock;
    private static string? dock=>currentDock?.Name;
    private static string hudPath="";
    internal static bool OverviewDrawing;
    internal static bool InstrumentText => Fallout && (dock!=null || OverviewDrawing);
    internal static readonly Vector4 Phosphor=new(.61f,.92f,.56f,1);
    private static readonly Vector4 Brass=new(.61f,.52f,.37f,1), Black=new(.035f,.03f,.024f,1);

    internal static void InstallTheme(ModContext context, UnifiedMod.Options options)
    {
        themeOptions=options;
        atlasPath="file:"+Path.Combine(context.Folder,"artwork","nue_fallout.png");
        hudPath="file:"+Path.Combine(context.Folder,"artwork","nue_hud_fallout.png");
        HarmonyMethod Hook(string name)=>new(typeof(NativeArtwork),name);
        foreach(string name in new[]{"InspectorDock","CommandDock","SquadDock","OutpostDock"})
        {
            var type=typeof(IMod).Assembly.GetType("Meitou.Game.Ui.Hud."+name);
            if (type==null || AccessTools.Property(type,"LastBounds")?.PropertyType!=typeof(UiRect)) continue;
            var draw=type.GetMethods(AccessTools.allDeclared).FirstOrDefault(m=>m.Name=="Draw" &&
                m.GetParameters() is [{Name:"canvas"},{Name:"player"},..]);
            if (draw==null) continue;
            var prefix=Hook(name=="SquadDock"?nameof(StartSquad):nameof(StartInstrument));
            // Read the final frame mode after the integrated HUD applies its layout.
            if (name=="SquadDock") prefix.priority=Priority.Last;
            context.Harmony.Patch(draw,prefix,Hook(nameof(EndInstrument)));
        }
        var kit=NativeHud.Ui("Kit.KitCanvas");
        var jobFill=NativeHud.Ui("Hud.CommandDock").GetMethods(AccessTools.allDeclared)
            .FirstOrDefault(m=>m.Name=="DrawJobRowFill" &&
                m.GetParameters() is [_,_,_,{Name:"muted"},{Name:"stuck"},{Name:"lifted"}]);
        if (jobFill!=null) context.Harmony.Patch(jobFill,prefix:Hook(nameof(ShowJobFill)));
        context.Harmony.Patch(AccessTools.Method(kit,"PaperCard"),prefix:Hook(nameof(HudCard)));
        var tile=kit.GetMethods(AccessTools.allDeclared).Where(m=>m.Name=="PortraitTile")
            .MaxBy(m=>m.GetParameters().Length);
        if (tile!=null)
            context.Harmony.Patch(tile,Hook(nameof(BeginPortrait)),Hook(nameof(EndPortrait)));
        context.Harmony.Patch(AccessTools.Method(kit,"ProgressBar"),prefix:Hook(nameof(HudProgress)));
        foreach (var layer in new[]{"DrawPaperBarLayer","DrawColourBarLayer"})
            if (AccessTools.Method(kit,layer) is {} draw)
                context.Harmony.Patch(draw,prefix:Hook(nameof(HudLife)));
        foreach(var method in kit.GetMethods(AccessTools.allDeclared))
        {
            if (method.Name is "Plate" or "Well" && method.ReturnType==typeof(void) &&
                method.GetParameters() is [var rect,..] && rect.ParameterType==typeof(UiRect))
                context.Harmony.Patch(method,prefix:Hook(nameof(InstrumentPlate)));
            if (method.Name=="ForgedButtonFrame" && method.ReturnType==typeof(ValueTuple<bool,bool,bool,UiRect,Vector4>) &&
                method.GetParameters() is [_,_,{Name:"selected"},{Name:"danger"},{Name:"disabled"},..])
                context.Harmony.Patch(method,postfix:Hook(nameof(InstrumentButton)));
        }
    }

    private static void InstrumentButton(object __instance,bool selected,bool danger,bool disabled,
        (bool Clicked,bool Hovered,bool Pressed,UiRect DrawRect,Vector4 TextColour) __result)
    {
        if (!InstrumentText || danger || disabled) return;
        var r=__result.DrawRect;
        if (r.Width<24 || r.Height<16 || Skin(__instance) is not {} skin) return;
        if (dock!=null && !__result.Hovered && !selected && !__result.Pressed) skin.Switch(r);
        else if (selected || __result.Pressed) skin.Monitor(r,2);
        else if (!__result.Hovered) skin.Tab(r,false,r.Height/42);
    }

    private static void StartSquad(object __instance,bool solidDock,ref bool cacheAllowed,out DockDraw? __state)
    {
        __state=currentDock;
        currentDock=Fallout && solidDock ? new DockDraw(__instance) : null;
        if (currentDock!=null) cacheAllowed=false;
    }

    private static void StartInstrument(object __instance,object player,out DockDraw? __state)
    {
        __state=currentDock;
        if (!Fallout) return;
        SetPlayer(player);
        currentDock=new(__instance);
    }

    private static void EndInstrument(object canvas,DockDraw? __state)
    {
        var draw=currentDock;
        currentDock=__state;
        if (draw==null || !draw.Painted) return;
        var r=draw.Bounds;
        if (r.Width<60 || r.Height<24) return;
        float s=Math.Clamp(draw.Name=="SquadDock"?r.Height/90:r.Height/248,.65f,1.5f);
        Skin(canvas,true)?.Hardware(draw.Name,r,s);
    }

    private static bool InstrumentPlate(object __instance,UiRect __0,MethodBase __originalMethod)
    {
        if (!InstrumentText || __0.Width<38 || __0.Height<20 ||
            __0.Equals(OverviewInventory.Viewport) || Skin(__instance) is not {} skin) return true;
        if (currentDock!=null) skin.Housing(__0,currentDock,__originalMethod.Name=="Well");
        else skin.Monitor(__0,Math.Min(5,__0.Height*.1f));
        return false;
    }

    // Resolve the sampled texture through Meitou so device resets and mod reloads
    // never leave a retained GPU handle. Native mode performs no texture lookup.
    internal static Instruments? Skin(object canvas,bool includeHud=false)
    {
        if (!Fallout || store==null || Sample.Invoke(store,[atlasPath]) is not ITuple atlas || atlas[0] is not {} tex)
            return null;
        object? hud=null;
        if ((dock!=null || includeHud) && Sample.Invoke(store,[hudPath]) is ITuple sheet) hud=sheet[0];
        return new Instruments(Renderer.GetValue(canvas)!,tex,hud);
    }

    internal sealed partial class Instruments(object renderer, object texture, object? hud)
    {
        internal void Draw(UiRect source,UiRect dest,bool mirror=false)
        {
            if(dest.Width<=0 || dest.Height<=0) return;
            float l=source.X+.5f,r=source.X+source.Width-.5f;
            var uv=new Vector4(mirror?r:l,source.Y+.5f,mirror?l:r,source.Y+source.Height-.5f)/512f;
            Texture.Invoke(renderer,[texture,dest,uv,Vector4.One,0f,false,null,0f,0f,0f,0f]);
        }

        internal static UiRect Inset(UiRect r,float n)=>new(r.X+n,r.Y+n,r.Width-2*n,r.Height-2*n);
        private void Edge(UiRect r,Vector4 colour,float radius=3) =>
            Rect.Invoke(renderer,[r,Vector4.Zero,radius,colour,1f,0f]);

        internal void Frame(UiRect r,float n)
        {
            if (r.Width<2*n || r.Height<2*n) return;
            Draw(Iron,new(r.X,r.Y,r.Width,n));
            Draw(Iron,new(r.X,r.Y+r.Height-n,r.Width,n));
            Draw(Iron,new(r.X,r.Y+n,n,r.Height-2*n));
            Draw(Iron,new(r.X+r.Width-n,r.Y+n,n,r.Height-2*n));
            Edge(r,Black);
            Edge(Inset(r,n),Brass);
            float b=Math.Min(n*1.55f,11);
            for(int i=0;i<4;i++)
                Draw(Bolt,new(r.X+((i&1)==0?0:r.Width-b),r.Y+(i<2?0:r.Height-b),b,b));
        }

        internal void Monitor(UiRect r,float n=5)
        {
            if (r.Width<=2*n || r.Height<=2*n) return;
            Draw(Glass,Inset(r,n-1));
            Frame(r,n);
        }

        internal void Metal(UiRect r)
        {
            Draw(Iron,r);
            Edge(r,Black);
            Edge(Inset(r,2),new(.46f,.4f,.29f,.65f));
        }

        internal UiRect Tab(UiRect r,bool active,float s)
        {
            float h=Math.Min(42*s,r.Height-2),w=r.Width;
            var box=new UiRect(r.X,r.Y+(r.Height-h)/2,w,h);
            var art=active?Gold:Button;
            float cap=Math.Min(w/2,12*s);
            Draw(art,new(box.X,box.Y,cap,h));
            Draw(art with {X=art.X+art.Width-3,Width=2},new(box.X+cap,box.Y,w-cap*2,h));
            Draw(art,new(box.X+w-cap,box.Y,cap,h),true);
            Edge(box,active?Brass:Black);
            return Inset(box,Math.Min(5*s,w*.1f));
        }

        internal void Inventory(InventoryPage page)
        {
            float s=page.Scale;
            Monitor(InventoryPage.ExpandedTip?page.Left:page.Tip,4*s);
            if (!InventoryPage.ExpandedTip) Monitor(page.Chart,5*s);
            var v=page.View;
            Metal(new(page.Body,v.Y-18*s,v.Width+198*s,v.Height+68*s));
            Monitor(Inset(v,-5*s),5*s);
            Metal(page.Search);
            Metal(page.BagTitle with {Y=page.Main.Y-36*s});
        }

        internal void Cells(IReadOnlyList<UiControl> controls,float s)
        {
            foreach(var c in controls)
            {
                if (!c.Skin.Contains("InventorySlot",StringComparison.Ordinal)) continue;
                var r=c.Clip is {} clip?c.Bounds.Intersect(clip):c.Bounds;
                if (r.Width<10 || r.Height<10) continue;
                bool grid=c.Name is "main" or "backpack_content";
                float n=(grid?4f:2f)*s;
                Frame(Inset(r,-n),n);
            }
        }

        internal void Trade(TradeLayout layout,float s)
        {
            var view=layout.Preview;
            float w=layout.SlotWidth;
            var body=new UiRect(view.X-w-10*s,layout.Side.Y,view.Width+2*w+20*s,
                view.Y+view.Height-layout.Side.Y);
            bool instruments=TradeLayout.Count==2 && EquipmentLayout.ExtraSlots;
            Metal(instruments?body with {Width=body.Width+w+6*s}:body);
            Monitor(view,4*s);
            foreach(bool bag in new[]{false,true})
            {
                if (bag && !layout.HasBag) continue;
                var grid=layout.Grid(bag);
                Metal(new(grid.X,grid.Y-36*s,grid.Width,34*s));
            }
            if (instruments)
            {
                float x=body.X+body.Width+6*s,y=view.Y+layout.Pitch;
                Draw(Gauge,new(x,y,w,w));
                Draw(Dials,new(x+.1f*w,y+w+4*s,.8f*w,1.85f*w));
            }
        }

        internal UiRect Cabinet(UiRect r,float s,bool avatar)
        {
            Metal(r);
            float rail=Math.Min(r.Width*.12f,(avatar?52:106)*s);
            var inner=new UiRect(r.X+rail,r.Y+5*s,r.Width-2*rail,r.Height-10*s);
            if (avatar)
            {
                float w=rail*.74f;
                Draw(Lamp,new(r.X+rail*.12f,r.Y+42*s,w,3*w));
                Draw(Dials,new(r.X+r.Width-rail*.88f,r.Y+42*s,w,2.3f*w));
                Draw(Vent,new(r.X+rail*.1f,r.Y+r.Height*.62f,w,w));
            }
            else
            {
                float h=Math.Min(rail*1.55f,r.Height-10*s);
                Draw(Speaker,new(r.X,r.Y+(r.Height-h)/2,rail,h));
                Draw(Speaker,new(r.X+r.Width-rail,r.Y+(r.Height-h)/2,rail,h),true);
            }
            Monitor(inner,6*s);
            return Inset(inner,7*s);
        }
    }
}
