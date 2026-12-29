using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;

namespace Nue.Unified;

internal static partial class NativeArtwork
{
    internal static bool InspectorInk => dock=="InspectorDock";
    private static readonly Vector4 Parchment=new(.91f,.85f,.68f,1);
    internal static Vector4 InstrumentInk(string text,bool uppercase)
    {
        if (dock=="CommandDock" && !text.Any(char.IsDigit)) return Parchment;
        if (dock!=null && uppercase && !text.Any(char.IsDigit)) return Parchment;
        return dock!=null ? new(.65f,.84f,.59f,1) : Phosphor;
    }

    private static bool ShowJobFill(bool muted,bool stuck,bool lifted) =>
        dock!="CommandDock" || muted || stuck || lifted;

    private static bool HudCard(object __instance,UiRect __0)
    {
        if (currentDock is not {Name:"CommandDock" or "InspectorDock"} draw ||
            Skin(__instance) is not {} skin) return true;
        skin.Housing(__0,draw,false,true);
        return false;
    }

    private static Instruments? tileSkin;
    private static UiRect portraitBox;
    private static bool portraitPainted;

    private static void BeginPortrait(object __instance,UiRect tileR,float frameH,ref string portraitEdgeMode)
    {
        if (dock!="SquadDock" || Skin(__instance) is not {} skin) return;
        tileSkin=skin;
        portraitBox=tileR with {Height=frameH};
        portraitPainted=false;
        portraitEdgeMode="clip";
    }

    // The sprite already includes Meitou's hover offset. Replace its paper
    // before the face and native damage flashes are composited over it.
    internal static void PortraitSurface(UiRect box)
    {
        if (tileSkin==null || portraitPainted || box.Width!=portraitBox.Width ||
            box.Height!=portraitBox.Height || box.X!=portraitBox.X) return;
        portraitBox=box;
        portraitPainted=true;
        tileSkin.PortraitGlass(box);
    }

    private static void EndPortrait(bool selected,bool isHurt,bool isCombat,bool isUnderAttack)
    {
        var skin=tileSkin;
        tileSkin=null;
        skin?.PortraitRim(portraitBox,selected,isHurt || isCombat || isUnderAttack);
    }

    private static bool HudProgress(object __instance,UiRect __1,float __2)
    {
        if (dock is not ("InspectorDock" or "OutpostDock") || Skin(__instance) is not {} skin) return true;
        skin.GreenBar(__1,__2);
        return false;
    }

    // Keep Meitou's layer ordering, damage trail, splints and robotic parts.
    private static bool HudLife(object __instance,UiRect __0,object __1,bool __2)
    {
        if (!InspectorInk || __2 || AccessTools.Property(__1.GetType(),"Layer")?.GetValue(__1)?.ToString()!="Life" ||
            AccessTools.Property(__1.GetType(),"Frac")?.GetValue(__1) is not float fraction ||
            Skin(__instance) is not {} skin) return true;
        skin.GreenBar(__0,fraction,false);
        return false;
    }

    internal sealed partial class Instruments
    {
        // Sample only the hardware from the 1344x756 HUD reference. The live
        // game still draws the readouts, portraits, controls and all labels.
        private void Piece(UiRect src,UiRect dst,bool flip=false)
        {
            if (hud==null || dst.Width<=0 || dst.Height<=0) return;
            float l=(src.X+.5f)/1344,r=(src.X+src.Width-.5f)/1344;
            var uv=new Vector4(flip?r:l,(src.Y+.5f)/756,flip?l:r,(src.Y+src.Height-.5f)/756);
            Texture.Invoke(renderer,[hud,dst,uv,Vector4.One,0f,false,null,0f,0f,0f,0f]);
        }

        // Preserve the corner screws and bevel widths when stretching a case.
        private void Rim(UiRect source,UiRect box,float x,float y,float size)
        {
            float a=Math.Min(size*x,box.Width/2),b=Math.Min(size*y,box.Height/2);
            for(int i=0;i<3;i++)
            for(int j=0;j<3;j++)
            {
                if (i==1 && j==1) continue;
                static float Offset(int k,float width,float cap)=>k==0?0:k==1?cap:width-cap;
                var from=new UiRect(source.X+Offset(i,source.Width,x),source.Y+Offset(j,source.Height,y),
                    i==1?source.Width-2*x:x,j==1?source.Height-2*y:y);
                var to=new UiRect(box.X+Offset(i,box.Width,a),box.Y+Offset(j,box.Height,b),
                    i==1?box.Width-2*a:a,j==1?box.Height-2*b:b);
                Piece(from,to);
            }
        }

        internal void Housing(UiRect box,DockDraw draw,bool well,bool card=false)
        {
            if (hud==null) { Monitor(box,3); return; }
            var panel=draw.Name;
            if (panel is "CommandDock" or "InspectorDock")
            {
                // LastBounds is resolved by Meitou after layout and HUD scaling.
                // Draw once, before the first child, including the gap between rows.
                var bounds=draw.Bounds;
                if (!draw.Painted && bounds.Width>0 && bounds.Height>0)
                {
                    draw.Painted=true;
                    float k=Math.Clamp(bounds.Width/430,.65f,1.6f);
                    var casing=Inset(bounds,-4*k);
                    Draw(Iron,casing);
                    Rim(new(0,603,147,152),casing,9,9,k);
                    if (panel=="InspectorDock")
                        Piece(new(1128,650,184,49),Inset(bounds,5*k));
                }
                // Leave the jobs well transparent. Only the clock and floor
                // readouts need glass, with no additional outer metal frames.
                if (panel=="CommandDock")
                {
                    if (!well && (card || Math.Abs(box.X-bounds.X)<2 && box.Height<bounds.Height*.3f))
                        Piece(new(1128,650,184,49),Inset(box,5));
                    return;
                }
                if (box.Y>=bounds.Y-1 && box.Y+box.Height<=bounds.Y+bounds.Height+1) return;
            }
            float s=Math.Clamp(box.Height/115,.72f,1.12f);
            if (panel=="SquadDock")
            {
                draw.Painted=true;
                var rail=Inset(box,-5*s);
                Draw(Iron,rail);
                Piece(new(1128,650,184,49),Inset(box,2*s));
                Rim(new(388,675,521,80),rail,10,7,s);
                return;
            }
            Piece(new(1128,650,184,49),box);
            if (panel=="OutpostDock" && !well && box.Height>90)
            {
                Rim(new(1131,305,212,150),Inset(box,-5*s),18,18,s);
                Piece(new(1131,455,212,37),new(box.X-5*s,box.Y+box.Height+5*s,box.Width+10*s,box.Width*.174f));
            }
            else if (box.Height<54 || well)
                Rim(new(0,573,311,33),box,12,9,Math.Min(1,box.Height/38));
            else
                Rim(new(0,603,147,152),box,10,10,s);
        }

        private static readonly System.Reflection.MethodInfo? Gradient=AccessTools.Method(
            Renderer.PropertyType,"RadialGradient",[typeof(UiRect),typeof(Vector4),typeof(Vector4),typeof(float),typeof(Vector2)]);

        internal void PortraitGlass(UiRect box) =>
            Gradient?.Invoke(renderer,[box,new Vector4(.74f,.66f,.51f,1),new Vector4(.14f,.13f,.11f,1),2f,Vector2.Zero]);

        internal void PortraitRim(UiRect box,bool selected,bool alert)
        {
            float k=Math.Clamp(Math.Min(box.Height,box.Width)/48,.7f,1.6f);
            var r=Inset(box,-k);
            Rim(new(457,687,51,47),r,4,4,k);
            if (selected || alert)
                Edge(Inset(r,2*k),alert?new(.95f,.26f,.12f,1):new(.51f,.86f,.34f,1),1);
        }

        internal void GreenBar(UiRect r,float fraction,bool track=true)
        {
            if (track) Rect.Invoke(renderer,[r,new Vector4(.055f,.09f,.05f,1),1f,null,0f,0f]);
            float width=r.Width*Math.Clamp(fraction,0,1);
            if (width<=0) return;
            var fill=r with {Width=width};
            if (hud!=null) Piece(new(155,615,32,10),fill);
            else Rect.Invoke(renderer,[fill,new Vector4(.09f,.29f,.1f,1),1f,null,0f,0f]);
        }

        internal void Switch(UiRect box)
        {
            if (hud==null) { Tab(box,false,box.Height/42); return; }
            Piece(new(1239,10,19,15),box);
            Rim(new(1235,6,101,24),box,6,6,Math.Min(1,box.Height/22));
        }

        // Each strip follows the silhouette of the part, excluding the
        // scenery in the corners of the source rectangle.
        private void Cutout(UiRect src,float x,float y,float s,ReadOnlySpan<(int bottom,int left,int right)> strips,bool flip=false)
        {
            int top=0;
            foreach(var (bottom,left,right) in strips)
            {
                float width=src.Width-left-right;
                Piece(new(src.X+left,src.Y+top,width,bottom-top),
                    new(x+(flip?right:left)*s,y+top*s,width*s,(bottom-top)*s),flip);
                top=bottom;
            }
        }

        internal void CompassCase(UiRect r,float s)
        {
            float k=Math.Min(r.Height/32,1.3f*s);
            var box=Inset(r,-3*k);
            Piece(new(575,20,33,9),box);
            Rim(new(467,0,409,38),box,17,8,k);
            foreach(bool flip in new[]{false,true})
                Cutout(new(411,6,56,25),flip?box.X+box.Width:box.X-56*k,box.Y+(box.Height-25*k)/2,k,
                    [(2,10,0),(5,6,0),(9,3,0),(18,1,0),(22,5,0),(25,10,0)],flip);
        }

        internal void Hardware(string panel,UiRect r,float s)
        {
            float right=r.X+r.Width;
            if (panel=="CommandDock" && r.Y>=73*s)
            {
                Cutout(new(1223,502,121,70),right-121*s,r.Y-70*s,s,
                    [(4,31,0),(9,26,0),(14,21,0),(19,16,0),(24,11,0),(29,6,0),(70,1,0)]);
                for(int i=0;i<3;i++)
                    Cutout(new(1096+36*i,514,28,58),right-(247-36*i)*s,r.Y-58*s,s,
                        [(5,13,13),(8,9,9),(11,5,5),(15,3,3),(46,2,2),(58,1,1)]);
            }
            if (panel=="InspectorDock" && r.Height>130*s)
                Cutout(new(311,625,45,131),right,r.Y+r.Height-131*s,s,
                    [(3,0,8),(6,0,5),(10,0,2),(131,0,1)]);
            if (panel=="SquadDock" && r.X>34*s && r.Height>48)
            {
                float k=Math.Min(s,r.Height/80);
                foreach(bool flip in new[]{false,true})
                    Cutout(new(360,675,34,80),flip?right:r.X-34*k,r.Y+(r.Height-80*k)/2,k,
                        [(8,16,0),(18,12,0),(28,7,0),(37,3,0),(46,2,0),(56,6,0),(67,10,0),(80,16,0)],flip);
            }
        }
    }
}
