using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly MethodInfo PartArrows=AccessTools.Method(NativeHud.Ui("TooltipRuntime"),"PartArrows");
    private static readonly HealthTrends hudTrends=new(), inventoryTrends=new();

    private sealed class HealthTrends
    {
        private CharacterId? owner;
        private readonly Dictionary<string,(float Value,float Delta,long Changed,long Seen)> rows=[];

        internal void Select(CharacterId id)
        {
            if (owner==id) return;
            owner=id;
            rows.Clear();
        }

        internal float Update(string label,float value)
        {
            long now=Environment.TickCount64;
            if (!rows.TryGetValue(label,out var row) || now-row.Seen>1500)
                row=(value,0,0,now);
            float change=value-row.Value;
            if (Math.Abs(change)>.0001f)
            {
                float previous=change*row.Delta>0 && now-row.Changed<1000 ? Math.Abs(row.Delta)*.85f : 0;
                row.Delta=MathF.CopySign(Math.Max(Math.Abs(change),previous),change);
                row.Changed=now;
            }
            rows[label]=(value,row.Delta,row.Changed,now);
            return now-row.Changed<1500 ? Math.Abs(row.Delta) : 0;
        }
    }

    internal static void InstallHealthArrows(ModContext context)
    {
        HarmonyMethod Hook(string name)=>new(typeof(NativeInventory),name);
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Hud.InspectorDock"),"DrawCharacterMedicalColumn"),
            prefix:Hook(nameof(SelectHealthOwner)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"),"MedicalBarText"),
            prefix:Hook(nameof(HideStaticRate)),postfix:Hook(nameof(PaintHealthRate)));
    }

    private static void SelectHealthOwner(CharacterSnapshot lead)=>hudTrends.Select(lead.Id);

    // Both the rib cage and clean bars use this text pass. Preserve warning-only
    // strings and restore the caller's readonly spec after drawing its label.
    private static void HideStaticRate(ref MedicalBarSpec spec,out string? __state)
    {
        __state=null;
        if (spec.RateText is not ['<' or '>',..]) return;
        __state=spec.RateText;
        spec=spec with {RateText=""};
    }

    private static void PaintHealthRate(object __instance,UiRect trackR,ref MedicalBarSpec spec,string? __state)
    {
        float magnitude=hudTrends.Update(spec.Label,spec.LifeFrac);
        if (__state==null) return;
        spec=spec with {RateText=__state};
        float scale=(float)ArrowScale.GetValue(__instance)!;
        float labelWidth=(float)PaintMethods.Measure.Invoke(Renderer.GetValue(__instance),
            [spec.Label,12.5f*scale,0f,false])!;
        DrawArrows(__instance,trackR,__state,magnitude,labelWidth);
    }

    private static readonly PropertyInfo ArrowScale=AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"),"Scale");

    private static void DrawArrows(object canvas,UiRect area,string rate,float magnitude,float labelWidth)
    {
        if (rate is not ['<' or '>',..]) return;
        char direction=rate[0];
        int nativeCount=0;
        foreach(char c in rate) if (c==direction) nativeCount++;
        int extra=Math.Clamp(Math.Max(nativeCount-1,(int)(magnitude*100)),0,4);
        if (rate.Contains('!')) extra=Math.Max(3,extra);
        int count=3+extra;
        float step=.12f-.015f*extra, light=.26f-.023f*extra, pause=1.4f-.28f*extra;
        float phase=(float)((Environment.TickCount64/1000d)%((count-1)*step+light+pause));
        float available=Math.Min(area.Width*.28f,(area.Width-labelWidth)/2-2);
        float stride=Math.Min(area.Height*.45f,available/count);
        if (stride<=0) return;
        float size=Math.Min(area.Height*.9f,stride*1.7f);
        for (int order=0;order<count;order++)
        {
            float t=(phase-order*step)/light;
            if (t<0 || t>=1) continue;
            int slot=direction=='<'?count-1-order:order;
            float alpha=Math.Min(1,t*8+.25f)*(1-t);
            var box=area with {X=area.X+area.Width-(count-slot)*stride-1,Width=stride};
            string glyph=direction=='<'?"<":">";
            Text.Invoke(canvas,[glyph,box with {Y=box.Y+1},size,new Vector4(0,0,0,alpha),0f,false]);
            Text.Invoke(canvas,[glyph,box,size,new Vector4(1,.96f,.84f,alpha),0f,false]);
        }
    }
}
