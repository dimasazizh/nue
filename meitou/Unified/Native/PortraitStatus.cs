using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Localisation;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal static partial class NativeArtwork
{
    private static readonly Vector2[] Beat =
    [
        new(0, .5f), new(.20f, .5f), new(.27f, .39f), new(.34f, .5f),
        new(.41f, .5f), new(.46f, .62f), new(.53f, .03f), new(.60f, .97f),
        new(.67f, .5f), new(.74f, .5f), new(.81f, .37f), new(.90f, .5f), new(1, .5f)
    ];

    private static class Portrait
    {
        internal static readonly FieldInfo Canvas=AccessTools.Field(
            typeof(IMod).Assembly.GetType("Meitou.Modding.ModKitCanvasAdapter",true)!,"<canvas>P");
        internal static readonly MethodInfo Health=AccessTools.Method(NativeHud.Ui("HudPanels"),"HealthWord",
            [typeof(CharacterSnapshot),typeof(bool)]);
        internal static readonly string Bite="file:"+Path.Combine(folder,"nue_portrait_bite.png");
        internal static readonly string Combat="file:"+Path.Combine(folder,"nue_portrait_selection_combat.png");
    }

    internal static void HudPortrait(object adapter,CharacterSnapshot member,UiRect face)
    {
        if (Portrait.Canvas.GetValue(adapter) is {} canvas) PortraitStatus(canvas,member,face);
    }

    internal static void PortraitStatus(object canvas,CharacterSnapshot member,UiRect face)
    {
        if (!Preferences.Current.ShowStatus || face.Width<=0 || face.Height<=0 || member.Body is not {} body) return;
        double time=Environment.TickCount64/1000d;
        var painter=Renderer.GetValue(canvas)!;
        float size=Math.Min(face.Width,face.Height);
        void Mark(string text,Vector4 tint)
        {
            var box=face with {Width=size*.5f,Height=size*.4f};
            Text.Invoke(canvas,[text,box,Math.Clamp(size*.24f,8,16),tint,0f,false]);
        }
        if (body.Dead)
        {
            Mark("+",new(1,.32f,.2f,.7f+.25f*MathF.Sin((float)(time%2)*MathF.Tau)));
            return;
        }
        if (body.BeingEaten)
        {
            Bite(painter,face,time);
            return;
        }
        var status=((string,string?,string))Portrait.Health.Invoke(null,[member,false])!;
        bool critical=status.Item1==Loc.Tr("Critical") || status.Item1==Loc.Tr("Dying") ||
            (body.Blood<=0 && member.Hud is {BleedRate:>0});
        if (critical || !member.Asleep && (body.Unconscious || member.Down))
        {
            Heartbeat(painter,face,time,critical);
            return;
        }
        if (member.Asleep || member.InBed)
        {
            Sleep(canvas,face,time);
            return;
        }
        if (!member.CombatMode) return;
        double combatTime=time*.25;
        float pulse=(float)(.5-.5*Math.Cos(combatTime*Math.Tau/1.30));
        Rect.Invoke(painter,[face,new Vector4(.9f,.12f,.04f,.06f+.15f*pulse),2f,null,1f,0f]);
        if (store==null || Sample.Invoke(store,[Portrait.Combat]) is not ITuple atlas) return;
        int frame=(int)(combatTime%20*20);
        float u=frame%20/20f,v=frame/20/20f;
        Texture.Invoke(painter,[atlas[0],face,new Vector4(u,v,u+.05f,v+.05f),
            new Vector4(1,1,1,.65f+.35f*pulse),0f,false,null,0f,0f,0f,0f]);
    }

    private static readonly Vector3 SleepBrown = new(.35f, .24f, .16f);
    private static readonly Vector2[] OutlineOffsets =
    [
        new(-1, 0), new(1, 0), new(0, -1), new(0, 1),
        new(-.707f, -.707f), new(.707f, -.707f), new(-.707f, .707f), new(.707f, .707f)
    ];

    private static void Sleep(object canvas,UiRect area,double time)
    {
        const float lifetime = 1.65f, spacing = .34f, cycle = 2.65f;
        float phase = (float)(time % cycle);
        for (int letter = 0; letter < 3; letter++)
        {
            float t = (phase - letter * spacing) / lifetime;
            if (t < 0 || t >= 1) continue;
            float fade = Math.Min(SleepEase(t / .20f), SleepEase((1 - t) / .23f));
            float size = area.Width * (.072f + .112f * MathF.Sin(MathF.PI * t));
            float u = 1 - t;
            // Cubic Bézier, from the sleeping pose toward the upper-right of the preview.
            float x = u*u*u*.37f + 3*u*u*t*.24f + 3*u*t*t*.72f + t*t*t*.84f;
            float y = u*u*u*.65f + 3*u*u*t*.50f + 3*u*t*t*.29f + t*t*t*.12f;
            var bounds = new UiRect(area.X + x * area.Width - size, area.Y + y * area.Height - size,
                2 * size, 2 * size);
            float weight=Math.Clamp(size*.10f,.8f,2.5f);
            foreach(var offset in OutlineOffsets)
            {
                var outline=bounds with {X=bounds.X+offset.X*weight,Y=bounds.Y+offset.Y*weight};
                Text.Invoke(canvas,["Z",outline,size,new Vector4(SleepBrown,fade*.65f),0f,false]);
            }
            Text.Invoke(canvas,["Z",bounds,size,new Vector4(.96f,.87f,.69f,fade),0f,false]);
        }
    }

    private static float SleepEase(float value)
    {
        float t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
    private static void Bite(object painter,UiRect face,double time)
    {
        if (store==null || Sample.Invoke(store,[Portrait.Bite]) is not ITuple atlas) return;
        static float Ease(float t)=>t*t*(3-2*t);
        float phase=(float)(time%1.16/1.16);
        float open=phase<.59f?Ease(phase/.59f):phase<.83f?1-Ease((phase-.59f)/.24f):0;
        float w=Math.Min(face.Width*.72f,face.Height*.8f),h=w*.375f;
        float gap=w*(.005f+.43f*open);
        float x=face.X+(face.Width-w)/2,y=face.Y+face.Height*.49f,lower=y+gap*.55f;
        void Draw(UiRect r,Vector4 uv,float alpha=1)=>Texture.Invoke(painter,
            [atlas[0],r,uv,new Vector4(1,1,1,alpha),0f,false,null,0f,0f,0f,0f]);
        Draw(new(x,y-gap*.45f-h,w,h),new(2f/68,2f/78,66f/68,26f/78));
        Draw(new(x,lower,w,h),new(2f/68,30f/78,66f/68,54f/78));
        void Drop(float offset,float delay,float scale)
        {
            float t=(phase+1-delay)%1/.37f;
            if (t>=1) return;
            float height=w*scale,start=lower+h*.88f;
            float travel=Math.Max(0,face.Y+face.Height-height-start);
            Draw(new(x+offset*w,start+travel*t*t,height*2/3,height),new(2f/68,58f/78,14f/68,76f/78),1-t);
        }
        Drop(.32f,.77f,.095f);
        Drop(.70f,.88f,.068f);
    }

    private static void Heartbeat(object painter,UiRect face,double time,bool critical)
    {
        float phase=(float)(time%(critical?1.4:2.3)/(critical?.66:.88));
        if (phase>=1.48f) return;
        var ink=critical?new Vector3(1,.24f,.30f):new Vector3(.24f,.72f,1);
        float width=Math.Clamp(face.Width*.035f,1.3f,2.8f);
        for(int i=1;i<Beat.Length;i++)
        {
            var a=Beat[i-1];
            var b=Beat[i];
            float start=Math.Max(a.X,phase-.48f),end=Math.Min(b.X,phase);
            if (end<=start) continue;
            Vector2 Point(float x)=>new(face.X+(.07f+.86f*x)*face.Width,
                face.Y+(.25f+.5f*(a.Y+(b.Y-a.Y)*(x-a.X)/(b.X-a.X)))*face.Height);
            var tip=Point(end);
            float alpha=1-(phase-(start+end)/2)/.48f;
            Line.Invoke(painter,[Point(start),tip,width,new Vector4(Vector3.Lerp(ink,Vector3.One,.2f),alpha)]);
            if (end!=phase) continue;
            void Dot(float r,Vector4 colour)=>Rect.Invoke(painter,
                [new UiRect(tip.X-r,tip.Y-r,2*r,2*r),colour,r,null,1f,0f]);
            Dot(width*1.8f,new(ink,.4f));
            Dot(width*.9f,new(Vector3.Lerp(ink,Vector3.One,.8f),1));
        }
    }
}
