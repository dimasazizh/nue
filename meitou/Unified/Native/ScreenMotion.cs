using System.Collections;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    internal static float AnimationDuration => settings.AnimationSpeed switch
    {
        "Off"=>0, "Fast"=>.65f, "Slow"=>1.5f, _=>1
    };

    // A completed draw list is visual only. Replaying it never calls a tab's
    // input handlers, selects a character or reopens a closed container.
    internal static class Motion
    {
        private static readonly PropertyInfo CanvasRenderer=AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"),"Renderer");
        private static readonly Slice background=new(0), header=new(1);
        private static Slice current=new(2), previous=new(3);
        private static object? owner, renderer;
        private static bool drawn, shop, closing;
        private static int page=-1, oldPage=-1;
        private static long started, switched;
        private static float from, fromY=16, fromBackground, alpha, y, backdrop;
        private static float incomingX, outgoingX, incomingAlpha, outgoingAlpha, destination;
        private static float x, opacity=1, oldX, oldOpacity;
        private static float sandFrom,sandTarget,sandAlpha;
        private static long sandTime;
        private static SampledTexture leftStage,rightStage,leftFrozen,rightFrozen;
        internal static void UpdateStage(bool right,SampledTexture image,SampledTexture frozen)
        {
            if (right) (rightStage,rightFrozen)=(image,frozen);
            else (leftStage,leftFrozen)=(image,frozen);
        }
        private static long Now=>Environment.TickCount64;
        private static float Ease(float t)=>1-(1-t)*(1-t)*(1-t);
        private static float Progress(long time,float ms)=>AnimationDuration==0?1:
            Math.Clamp((Now-time)/(ms*AnimationDuration),0,1);
        private static float Mix(float a,float b,float t)=>a+(b-a)*t;

        internal static bool Holds(object? player)=>owner!=null && ReferenceEquals(player,owner) && AnimationDuration>0;
        internal static bool Closing(object player)=>Holds(player) && !OpenOverview(player) && !BarterOpen(player);

        private static void Start(bool close)
        {
            closing=close;
            started=Now;
            from=alpha;
            fromY=y;
            fromBackground=backdrop;
        }

        private static void Sample()
        {
            float t=Progress(started,closing?180:250);
            t=closing?t*t*t:Ease(t);
            alpha=Mix(from,closing?0:1,t);
            y=Mix(fromY,closing?12:0,t);
            backdrop=closing?fromBackground*(1-t):Mix(fromBackground,1,Ease(Progress(started,300)));
        }

        internal static void Begin(object canvas,object player,bool external)
        {
            drawn=true;
            var r=CanvasRenderer.GetValue(canvas)!;
            if (!ReferenceEquals(owner,player) || !ReferenceEquals(renderer,r) || shop!=external)
            {
                owner=player;
                renderer=r;
                shop=external;
                sandTime=0;
                page=oldPage=-1;
                x=oldOpacity=alpha=backdrop=0;
                opacity=1;
                y=16;
                Start(false);
            }
            else if (closing) Start(false);
            Sample();
            if (AnimationDuration>0) background.Begin(r);
        }

        internal static void Sands(object canvas,object player,UiRect screen,bool visible)
        {
            float target=visible?1:0;
            if (sandTime==0 || target!=sandTarget)
            {
                sandFrom=sandTime==0?target:sandAlpha;
                sandTarget=target;
                sandTime=Now;
            }
            sandAlpha=Mix(sandFrom,sandTarget,Ease(Progress(sandTime,300)));
            if (sandAlpha>0) NativeArtwork.Sands(canvas,player,screen,.30f*sandAlpha);
        }

        internal static void Foreground()
        {
            if (renderer==null || AnimationDuration==0) return;
            background.End(renderer,backdrop,0,0);
            header.Begin(renderer);
        }

        private static void SampleTabs()
        {
            if (oldPage<0) return;
            float t=Ease(Progress(switched,220));
            x=Mix(incomingX,0,t);
            opacity=Mix(incomingAlpha,1,t);
            oldX=Mix(outgoingX,destination,t);
            oldOpacity=outgoingAlpha*(1-t);
            if (t>=1) oldPage=-1;
        }

        internal static void Tab(object player,int next)
        {
            if (renderer==null || shop || AnimationDuration==0) return;
            header.End(renderer,alpha,0,y);
            SampleTabs();
            if (page>=0 && next!=page)
            {
                var tabs=(List<(int Index,string Label)>)VisibleTabs.Invoke(null,[player])!;
                int delta=tabs.FindIndex(i=>i.Index==next)-tabs.FindIndex(i=>i.Index==page);
                if (settings.CenterTabs && Math.Abs(delta)*2>tabs.Count) delta-=Math.Sign(delta)*tabs.Count;
                float direction=delta<0?-40:40;
                // A reversal starts at the two pages' current positions.
                bool reverse=next==oldPage;
                incomingX=reverse?oldX:direction;
                incomingAlpha=reverse?oldOpacity:0;
                destination=-direction;
                if (!reverse && oldOpacity>opacity)
                {
                    // A third click before the new tab is visible should keep
                    // the dominant outgoing page instead of flashing blank.
                    outgoingX=oldX;
                    outgoingAlpha=oldOpacity;
                }
                else
                {
                    outgoingX=x;
                    outgoingAlpha=opacity;
                    oldPage=page;
                    (current,previous)=(previous,current);
                }
                switched=Now;
                SampleTabs();
            }
            page=next;
            if (oldPage>=0) previous.Paint(renderer,oldOpacity*alpha,oldX,y);
            current.Begin(renderer);
        }

        internal static void EndForeground()
        {
            if (renderer==null) return;
            header.End(renderer,alpha,0,y);
            current.End(renderer,opacity*alpha,x,y);
        }

        // Meitou calls Overview.Draw once per HUD frame, after the trade pass,
        // including frames in which neither native window remains on the stack.
        internal static void Finish(object player,object canvas)
        {
            if (drawn)
            {
                drawn=false;
                EndForeground();
                if (AnimationDuration==0) owner=null;
                return;
            }
            if (renderer==null || !Holds(player) || !ReferenceEquals(renderer,CanvasRenderer.GetValue(canvas))
                || OpenOverview(player) || BarterOpen(player))
            {
                owner=null;
                return;
            }
            if (!closing) Start(true);
            Sample();
            if (alpha<=0) { owner=null; return; }
            background.Paint(renderer,backdrop,0,0);
            header.Paint(renderer,alpha,0,y);
            if (shop) return;
            if (oldPage>=0) previous.Paint(renderer,oldOpacity*alpha,oldX,y);
            current.Paint(renderer,opacity*alpha,x,y);
        }

        // Meitou 0.33's dock cache checks viewport and font generation before
        // replay. Only transform the frame copy, never the stored vertices.
        private sealed class Slice(ulong index)
        {
            private static readonly Type R=CanvasRenderer.PropertyType;
            private static readonly MethodInfo Record=AccessTools.Method(R,"TryReplayOrBeginDock");
            private static readonly MethodInfo EndDock=AccessTools.Method(R,"EndDock");
            private static readonly MethodInfo FlushGlyphs=AccessTools.Method(R,"FlushDeferredGlyphs");
            private static readonly FieldInfo Recording=AccessTools.Field(R,"_recordingDock"),
                Vertices=AccessTools.Field(R,"_vertices"), Glyphs=AccessTools.Field(R,"_glyphVertices"),
                Count=AccessTools.Field(R,"_floatCount"), GlyphCount=AccessTools.Field(R,"_glyphFloatCount"),
                Opaque=AccessTools.Field(R,"_opaqueRects"), Runs=AccessTools.Field(R,"_runs");
            private static readonly PropertyInfo Scissor=AccessTools.Property(R.GetNestedType("DrawRun",BindingFlags.NonPublic),"Scissor");
            private static readonly PropertyInfo Texture=AccessTools.Property(Scissor.DeclaringType,"Texture");
            private SampledTexture left,right,oldLeft,oldRight;
            private readonly ulong key=0x4e55454d00000000UL+index;
            private ulong revision;
            private int start,glyph,opaque,run;
            private bool recording;

            private void Mark(object r)
            {
                start=(int)Count.GetValue(r)!;
                glyph=(int)GlyphCount.GetValue(r)!;
                opaque=((IList)Opaque.GetValue(r)!).Count;
                run=((IList)Runs.GetValue(r)!).Count;
            }

            internal void Begin(object r)
            {
                if (Recording.GetValue(r)!=null) return;
                Record.Invoke(r,[key,++revision]);
                recording=Recording.GetValue(r)!=null;
                if (recording) Mark(r);
            }

            internal void End(object r,float a,float dx,float dy)
            {
                if (!recording) return;
                recording=false;
                EndDock.Invoke(r,null);
                left=leftStage;
                right=rightStage;
                oldLeft=leftFrozen;
                oldRight=rightFrozen;
                Transform(r,a,dx,dy);
            }

            internal void Paint(object r,float a,float dx,float dy)
            {
                if (revision==0 || a<=0 || Recording.GetValue(r)!=null) return;
                FlushGlyphs.Invoke(r,null);
                Mark(r);
                if (Record.Invoke(r,[key,revision]) is true) Transform(r,a,dx,dy);
                else if (Recording.GetValue(r)!=null) EndDock.Invoke(r,null);
            }

            private void Transform(object r,float a,float dx,float dy)
            {
                bool resized=left!=leftStage || right!=rightStage || oldLeft!=leftFrozen || oldRight!=rightFrozen;
                if (!resized && a==1 && dx==0 && dy==0) return;
                int end=(int)Count.GetValue(r)!, last=(int)GlyphCount.GetValue(r)!;
                if ((end-start)%26!=0 || (last-glyph)%8!=0) return;
                var v=(float[])Vertices.GetValue(r)!;
                for(int i=start;i<end;i+=26)
                {
                    v[i]+=dx;
                    v[i+1]+=dy;
                    // Mirror EmitQuad's shadow and two-colour opacity paths.
                    if (v[i+20]==3) v[i+6]*=a;
                    else
                    {
                        v[i+13]*=a;
                        if (v[i+20] is not (2 or 4)) v[i+17]*=a;
                    }
                }
                var g=(float[])Glyphs.GetValue(r)!;
                for(int i=glyph;i<last;i+=8)
                {
                    g[i]+=dx;
                    g[i+1]+=dy;
                    g[i+7]*=a;
                }
                var rects=(IList)Opaque.GetValue(r)!;
                while(rects.Count>opaque) rects.RemoveAt(rects.Count-1);
                if (!resized && dx==0 && dy==0) return;
                var runs=(IList)Runs.GetValue(r)!;
                for(int i=run;i<runs.Count;i++)
                {
                    var entry=runs[i]!;
                    // Resizing the avatar viewport replaces its GPU texture.
                    // An outgoing page must never submit the discarded view.
                    if (resized)
                    {
                        var texture=(SampledTexture)Texture.GetValue(entry)!;
                        if (!texture.IsNull && (texture==left || texture==oldLeft) && texture!=leftFrozen)
                            Texture.SetValue(entry,leftStage);
                        if (!texture.IsNull && (texture==right || texture==oldRight) && texture!=rightFrozen)
                            Texture.SetValue(entry,rightStage);
                        runs[i]=entry;
                    }
                    var clip=(PixelRect)Scissor.GetValue(entry)!;
                    int w=(int)Viewport.Width,h=(int)Viewport.Height;
                    if (clip.Width>=w && clip.Height>=h) continue;
                    int edge=clip.X+(int)MathF.Round(dx), top=clip.Y+(int)MathF.Round(dy);
                    int x0=Math.Clamp(edge,0,w), y0=Math.Clamp(top,0,h);
                    Scissor.SetValue(entry,new PixelRect(x0,y0,(uint)(Math.Clamp(edge+(int)clip.Width,x0,w)-x0),
                        (uint)(Math.Clamp(top+(int)clip.Height,y0,h)-y0)));
                    runs[i]=entry;
                }
            }
        }
    }
}
