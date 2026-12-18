using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Simulation;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    internal static int AvatarPage=>InventoryPage.Barter ? -2 : lastTab is Tab or TradeTab or SkillsTab ? lastTab : -1;
}

internal sealed partial class NativeInventory
{
    // One spare stage per side. Swap it in immediately before drawing the new
    // model, leaving the previous colour/depth pair untouched during the fade.
    private readonly object?[] frozenTargets=new object?[3];
    private bool freezeStage;
    private int avatarPage=-1;
    private SampledTexture? outgoing;
    private CharacterId? outgoingId;
    private long? fadeStart;
    private float fadeProgress=1, resumeProgress, outgoingAspect;

    private void CancelAvatarFade()
    {
        freezeStage=false;
        outgoing=null;
        outgoingId=null;
        fadeStart=null;
        fadeProgress=1;
        resumeProgress=0;
    }

    private void SwitchAvatar(CharacterId next)
    {
        if (OverviewInventory.AnimationDuration==0)
        {
            CancelAvatarFade();
            return;
        }
        if (image is not {} previous) return;
        bool reverse=outgoingId==next;
        // If a third character is picked quickly, keep the more visible frame.
        if (reverse || outgoing==null || fadeProgress>=.5f)
        {
            outgoing=previous;
            outgoingId=lastOwner;
            outgoingAspect=(float)pixelWidth/Math.Max(1,pixelHeight);
            freezeStage=true;
        }
        resumeProgress=reverse?1-fadeProgress:0;
        fadeStart=null;
        fadeProgress=0;
    }

    private void PaintAvatar(object canvas,UiRect view)
    {
        float duration=180*OverviewInventory.AnimationDuration;
        if (duration<=0) CancelAvatarFade();
        float weight=1;
        if (outgoing is {} old)
        {
            if (image!=null)
            {
                long now=Environment.TickCount64;
                fadeStart??=now;
                fadeProgress=Math.Clamp(resumeProgress+(now-fadeStart.Value)/duration,0,1);
            }
            weight=fadeProgress*fadeProgress*(3-2*fadeProgress);
            if (weight>=1) CancelAvatarFade();
            else
            {
                // Humans and animals can have different viewport proportions.
                float w=Math.Min(view.Width,view.Height*outgoingAspect);
                float h=Math.Min(view.Height,view.Width/outgoingAspect);
                Draw(old,new(view.X+(view.Width-w)/2,view.Y+(view.Height-h)/2,w,h),1-weight);
            }
        }
        if (image is {} current && weight>0) Draw(current,view,weight);

        void Draw(SampledTexture texture,UiRect rect,float alpha) =>
            Texture.Invoke(Renderer.GetValue(canvas),[texture,rect,new Vector4(0,0,1,1),
                new Vector4(1,1,1,alpha),0f,true,null,0f,0f,0f,0f]);
    }
}
