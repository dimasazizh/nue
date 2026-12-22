using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Localisation;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    private const int SkillsTab=10;
    private static bool SkillsSelected(object player) =>
        (int)GetTab.Invoke(Screens.GetValue(player),["overview","TabsMain"])! == SkillsTab;

    internal static bool ShowingSkills(object player) =>
        OpenOverview(player) && SkillsSelected(player) && !BarterOpen(player);

    private static bool ToggleOverviewWindow(object __instance,string action)
    {
        if (openingNativeInventory) return true;
        if (action!="stats" && !(action=="inventory" && NativeWindows)) return true;
        var host=Screens.GetValue(__instance)!;
        var open=(List<string>)Stack.GetValue(host)!;
        if (action=="inventory")
        {
            // The hotkey and HUD button both call ToggleWindow. World interactions
            // open their linked screens directly, without taking this path.
            if (Owner.Invoke(Inventory.GetValue(__instance),null) is not CharacterSnapshot owner ||
                owner.Body is {Dead:true}) return true;
            foreach(var id in open.Where(id=>LinkedWindow(id) || id=="character-trade").ToArray())
                Close.Invoke(host,[id]);
            // SwitchTab opens NUE's inventory once the linked native screens
            // have finished releasing their inventory and bag windows.
            if (open.Contains("inventory")) CloseInventory.Invoke(Inventory.GetValue(__instance),null);
            if (!open.Contains("overview")) Open.Invoke(host,["overview"]);
            Choose(host,Tab);
            return false;
        }
        if (open.Contains("overview") && SkillsSelected(__instance))
        {
            Close.Invoke(host,["overview"]);
            return false;
        }
        if (!open.Contains("overview")) Open.Invoke(host,["overview"]);
        Choose(host,SkillsTab);
        return false;
    }

    private static class Skills
    {
        private static readonly Type Window=NativeHud.Ui("Hud.MeitouStatsWindow");
        internal static readonly MethodInfo Selected=AccessTools.Method(Player,"Selected",Type.EmptyTypes),
            Heading=AccessTools.Method(Window,"DrawSectionHeader"),
            Attributes=AccessTools.Method(Window,"DrawAttributesStrip"),
            Grid=AccessTools.Method(Window,"DrawSkillsGrid"),
            Details=AccessTools.Method(Window,"DrawDetailBar");
        internal static readonly MethodInfo Name=AccessTools.Method(Player,"ShownName",
            [typeof(CharacterSnapshot),typeof(ShownPlace)]);
    }

    internal static CharacterSnapshot? Lead(object player) =>
        ((IReadOnlyList<CharacterSnapshot>)Skills.Selected.Invoke(player,null)!).FirstOrDefault();

    // Use the same selected character, skill selection and training readouts as the
    // native stats screen. The overview handles navigation and input.
    private static void DrawSkills(object canvas,object player,UiRect area,float scale)
    {
        if (area.Width<=0 || area.Height<=0) return;
        var lead=Lead(player);
        if (lead is {Appearance:not null})
        {
            // Reserve the native text grid's minimum width before sizing the portrait.
            float unit=Math.Min(scale,Math.Min(area.Width/1280f,area.Height/646f));
            float gap=16*unit;
            float width=Math.Min(area.Width-940*unit-gap,
                Math.Min(area.Width*.26f,area.Height*.54f));
            var view=area with {Width=width};
            NativeInventory.SkillsAvatar(canvas,player,lead,view,unit);
            area=area with {X=area.X+width+gap,Width=area.Width-width-gap};
        }
        float s=Math.Min(scale,Math.Min(area.Width/940f,area.Height/646f));
        float y=area.Y;
        UiRect Row(float height)
        {
            var r=new UiRect(area.X,y,area.Width,height);
            y+=height+6*s;
            return r;
        }
        Skills.Heading.Invoke(null,[canvas,"Attributes",Row(16*s),s]);
        Skills.Attributes.Invoke(null,[canvas,player,lead,Row(68*s),s]);
        Skills.Heading.Invoke(null,[canvas,"Skills",Row(16*s),s]);
        float remaining=area.Y+area.Height-y-6*s;
        float gridHeight=Math.Clamp(remaining*.61f,268*s,remaining-232*s);
        Skills.Grid.Invoke(null,[canvas,player,lead,Row(gridHeight),s]);
        Skills.Details.Invoke(null,[canvas,player,lead,new UiRect(area.X,y,area.Width,area.Y+area.Height-y),s]);
    }
}
