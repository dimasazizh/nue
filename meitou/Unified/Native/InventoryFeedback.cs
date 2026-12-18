using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static float SpeedFactor=>OverviewInventory.AnimationDuration;
    private static bool HoverFx=>SpeedFactor>0 && inspectorSettings?.HoverAnimations==true;
    private static bool GearFx=>SpeedFactor>0 && inspectorSettings?.EquipmentAnimations==true;
    private static bool MoveFx=>SpeedFactor>0 && inspectorSettings?.MovementAnimations==true;
    private static long NowMs=>Environment.TickCount64;
    private static float Phase(long start,float ms)=>start==0 || SpeedFactor==0 ? 1 :
        Math.Clamp((NowMs-start)/(ms*SpeedFactor),0,1);
    private static float Smooth(float t)=>t*t*(3-2*t);
    private static UiRect Grow(UiRect box,float k)=>new(box.X+box.Width*(1-k)/2,box.Y+box.Height*(1-k)/2,
        box.Width*k,box.Height*k);
    private static float Shake(float t)=>MathF.Sin(t*8*MathF.PI)*(1-t);
    private static readonly Vector4 Gold=new(1,.76f,.32f,1);
    private static readonly Dictionary<string,(long Start,float From,float To)> fades=[];
    private static float Fade(string key,float target,float duration)
    {
        if (!fades.TryGetValue(key,out var f))
        {
            if (target!=0) fades[key]=(NowMs,0,target);
            return 0;
        }
        float t=Smooth(Phase(f.Start,duration));
        float value=f.From+(f.To-f.From)*t;
        if (target!=f.To) fades[key]=(NowMs,value,target);
        else if (t>=1 && target==0) fades.Remove(key);
        return value;
    }

    private static float QuantityScale(UiControl c,float scale)
    {
        if (!MoveFx || !stackPulse.TryGetValue(c.Name,out long pulse)) return scale;
        float t=Phase(pulse,180);
        if (t>=1) { stackPulse.Remove(c.Name); return scale; }
        return scale*(1+.32f*MathF.Sin(t*MathF.PI));
    }

    private static void Glow(object canvas,UiRect box,Vector4 tint,float amount,float s,bool outlineOnly=false)
    {
        if (amount<=0) return;
        var painter=Renderer.GetValue(canvas);
        for(int i=2;i>=0;i--)
        {
            float pad=i*1.6f*s;
            var r=new UiRect(box.X-pad,box.Y-pad,box.Width+2*pad,box.Height+2*pad);
            var border=tint with {W=amount*(i==0?.92f:.22f/i)};
            Meter.Invoke(painter,[r,tint with {W=i==0 && !outlineOnly?.1f*amount:0f},2*s,border,Math.Max(1f,1.6f*s),0f]);
        }
    }

    private static long rattled,rejected;
    private static UiRect rejectedBox;
    private static readonly MethodInfo? RadialGlow=AccessTools.Method(Game("Rendering.Ui.MeitouUiRenderer"),"RadialGradient",
        [typeof(UiRect),typeof(Vector4),typeof(Vector4),typeof(float),typeof(Vector2)]);
    internal static float EmptySlotHover {get;private set;}
    internal static void TrashDropped()
    {
        if (MoveFx) rattled=NowMs;
        pendingDrop=null;
    }

    internal static UiRect TrashFeedback(object canvas,object player,UiRect box)
    {
        var p=(Vector2)Pointer.GetValue(Input.GetValue(canvas))!;
        bool over=box.Contains(p.X,p.Y) && LimbInput.Held.GetValue(Inventory.GetValue(player))!=null;
        float hot=HoverFx?Fade("trash",over?1:0,120):0;
        float t=MoveFx?Phase(rattled,260):1;
        float s=box.Width/138;
        var art=Grow(box,.75f*(1+.08f*hot));
        float red=Math.Max(hot,1-t);
        if (red>0)
        {
            if (RadialGlow!=null)
                RadialGlow.Invoke(Renderer.GetValue(canvas),[Grow(art,1.26f),new Vector4(1,.06f,.01f,.92f*red),
                    new Vector4(.95f,.01f,0,0),0f,Vector2.Zero]);
            else Glow(canvas,Grow(box,.82f),new(1,.13f,.06f,1),red,s*2);
        }
        return art with {X=art.X+7*s*Shake(t),Y=art.Y-3*s*Math.Abs(Shake(t))};
    }

    private static readonly MethodInfo DropAt=AccessTools.Method(NativeHud.Ui("InventoryWindows"),"DropAt");
    private static readonly PropertyInfo DropKind=AccessTools.Property(DropAt.ReturnType,"Kind"),
        DropArea=AccessTools.Property(DropAt.ReturnType,"Area");
    private static void CheckPlacement(object __instance,Vector2 p)
    {
        if (!itemScreen || (!GearFx && !MoveFx) || LimbInput.Held.GetValue(__instance) is not HeldItemView held) return;
        var spot=DropAt.Invoke(__instance,[p]);
        if (DropKind.GetValue(spot)?.ToString()!="Section")
        {
            // Disabled equipment slots can be classified as window space.
            if (GearFx && itemPlayer!=null)
                foreach(var (_,controls) in OverviewInventory.ItemFrames(itemPlayer))
                    foreach(var c in controls)
                        if (IsGear(c.Name) && c.Bounds.Contains(p.X,p.Y))
                        {
                            rejectedBox=c.Bounds;
                            rejected=NowMs;
                            rejectedPoint=p;
                            return;
                        }
            return;
        }
        if (LimbInput.Shows.GetValue(spot) is not true)
        {
            if (GearFx)
            {
                rejectedBox=(UiRect)DropArea.GetValue(spot)!;
                rejected=NowMs;
                rejectedPoint=p;
            }
        }
        else if (MoveFx) pendingDrop=new(held.Record,p,NowMs,false);
    }
    private static Vector2 rejectedPoint;
    private static float Breathe()=>.64f+.29f*MathF.Sin((float)(NowMs%(1200d*SpeedFactor)/(1200d*SpeedFactor))*MathF.Tau);

    private static bool IsGear(string key)=>EquipmentLayout.LeftSlots.Contains(key) ||
        EquipmentLayout.RightSlots.Contains(key) || EquipmentLayout.Limbs.Contains(key);
    private static void SlotFeedback(object canvas,string id,UiControl slot,CharacterSnapshot? member,
        object windows,HeldItemView? held,Vector2 p,float s)
    {
        var rect=slot.Bounds;
        bool over=rect.Contains(p.X,p.Y);
        string key=id+"/"+slot.Name;
        if (held!=null || !slot.Properties.ContainsKey("NueEmptyGear")) fades.Remove(key);
        float hover=HoverFx && held==null && slot.Properties.ContainsKey("NueEmptyGear")?
            Fade(key,over?1:0,140):0;
        float t=GearFx?Phase(rejected,180):1;
        bool invalid=t<1 && rect.Contains(rejectedPoint.X,rejectedPoint.Y);
        if (invalid) rect=rect with {X=rect.X+Shake(t)*5*s};
        EmptySlotHover=hover;
        try { PaintMethods.Slot.Invoke(null,[canvas,invalid?slot with {Bounds=rect}:slot,s,pageDark]); }
        finally { EmptySlotHover=0; }
        if (invalid)
        {
            rejectedBox=slot.Bounds;
            return;
        }
        if (GearFx && held!=null && member!=null && slot.Enabled &&
            slot.Properties.GetValueOrDefault("State")!="disabled" &&
            LimbInput.Shows.GetValue(LimbInput.Spot.Invoke(windows,[ItemOwner.Of(member.Id),
                slot.Name=="back_2"?"back":slot.Name,slot,new Vector2(rect.X,rect.Y),held])) is true)
            eligibleSlots.Add((rect,s));
        Glow(canvas,rect,Gold,hover,s);
    }

    private static void ItemGlow(object canvas,object player,UiControl hit,string? hovered,float s,bool gear)
    {
        if (!HoverFx) return;
        if (LimbInput.Held.GetValue(Inventory.GetValue(player))!=null || flights.ContainsKey(hit.Name))
        {
            fades.Remove("hover/"+hit.Name);
            return;
        }
        float a=Fade("hover/"+hit.Name,hit.Name==hovered?1:0,gear?120:140);
        if (a<=0) return;
        var tint=Gold;
        if (gear && pageQuality && TradeQuality.Grade.Invoke(TradeQuality.Tips.GetValue(player),[hit.Name]) is int grade)
            tint=(Vector4)TradeQuality.Color.Invoke(null,[grade])!;
        Glow(canvas,hit.Bounds,tint,a,s);
    }

    private static void IlluminateMatches(object canvas,IReadOnlyList<UiControl> controls,
        HashSet<string>? matches,float scale)
    {
        var renderer=Renderer.GetValue(canvas);
        foreach(var c in controls)
        {
            if (!c.Properties.ContainsKey("tooltip_item") || c.Pickable!=true) continue;
            var rect=c.Clip is {} clip?c.Bounds.Intersect(clip):c.Bounds;
            if (rect.Width<=0 || rect.Height<=0) continue;
            float value=matches==null?0:matches.Contains(c.Name)?1:-1;
            if (HoverFx) value=Fade("search/"+c.Name,value,170);
            if (value>0)
                Meter.Invoke(renderer,[rect,new Vector4(1,.72f,.2f,.16f*value),1f,
                    new Vector4(1,.78f,.3f,value),2*scale,0f]);
            else if (value<0)
                Meter.Invoke(renderer,[rect,new Vector4(0,0,0,-.58f*value),0f,null,0f,0f]);
        }
    }
}
