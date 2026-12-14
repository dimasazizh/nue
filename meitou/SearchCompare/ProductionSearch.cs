using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Nue.SearchCompare;

public sealed partial class SearchMod
{
    private const string Overview = "overview", CraftTab = "craft", ResearchTab = "research";

    internal static void InstallQueueCancelStyle(ModContext context)
    {
        var style = new HarmonyMethod(typeof(SearchMod), nameof(StyleQueueCancelButtons));
        context.Harmony.Patch(AccessTools.Method(Production, "AddResearchContent"), postfix: style);
        context.Harmony.Patch(AccessTools.Method(Production, "AddCraftContent"), postfix: style);
    }

    private static void StyleQueueCancelButtons(List<UiControl> controls)
    {
        for (int i = 0; i < controls.Count; i++)
        {
            var control = controls[i];
            if (control.Type == "Button" &&
                (control.Action.StartsWith("research-cancel:", StringComparison.Ordinal) ||
                 control.Action.StartsWith("craft-cancel:", StringComparison.Ordinal)))
                controls[i] = StyleJobsCancel(control);
        }
    }
    private const string CraftListView = "overview-craft-items", ResearchListView = "overview-research-blueprints";
    private static readonly MethodInfo? ClearProductionListScroll =
        AccessTools.Method(Production, "ClearListScroll", [typeof(string)]);
    private static readonly FieldInfo? CraftScroll = AccessTools.Field(Production, "_craftScroll"),
        ResearchScroll = AccessTools.Field(Production, "_researchScroll");
    private static MyGuiScreenHost ScreensOf(object player) => (MyGuiScreenHost)PlayerScreens.GetValue(player)!;
    private static WorldSnapshot SnapshotOf(object player) => ((WorldSession)PlayerSession.GetValue(player)!).CurrentSnapshot;

    private static bool ProductionSearchInput(MyGuiEvent e, object player)
    {
        if (e.Screen != Overview) return false;
        string? key = (e.Widget, e.Action) switch
        {
            (Prefix + CraftTab, "text") or ("NueClear." + CraftTab, ClearAction) => CraftTab,
            (Prefix + ResearchTab, "text") or ("NueClear." + ResearchTab, ClearAction) => ResearchTab,
            _ => null
        };
        if (key is null) return false;
        if (e.Action == ClearAction)
        {
            ScreensOf(player).SetText(Overview, Prefix + key, "");
            Queries.Remove(Prefix + key);
        }
        else
            Queries[Prefix + key] = e.Text;

        var production = Property(player, "Production");
        if (ClearProductionListScroll is not null)
            ClearProductionListScroll.Invoke(production, [key == CraftTab ? CraftListView : ResearchListView]);
        else
            (key == CraftTab ? CraftScroll : ResearchScroll)?.SetValue(production, 0f);
        return true;
    }

    private static void CraftBar(object __instance, List<UiControl> controls, out bool __state)
    {
        __state = false;
        var player = ProductionPlayer.GetValue(__instance)!;
        if (!ProductionBar(player, controls, CraftTab, 3, "QueueItemsPanel", "Search recipes") ||
            CraftStation.GetValue(__instance) is not null || !craftAllStations) return;

        // The native item list needs a live station even when the query searches all stations.
        var snapshot = SnapshotOf(player);
        if (snapshot.Machines.FirstOrDefault(m => m.Craft is not null && snapshot.Crafts.ContainsKey(m.Site)) is not {} station)
            return;
        CraftStation.SetValue(__instance, station.Site);
        __state = true;
    }

    private static void RestoreCraftStation(object __instance, bool __state)
    {
        if (__state) CraftStation.SetValue(__instance, null);
    }

    private static void ResearchBar(object __instance, List<UiControl> controls) =>
        ProductionBar(ProductionPlayer.GetValue(__instance)!, controls, ResearchTab, 2,
            "BlueprintsAvailablePanel", "Search blueprints");

    private static bool ProductionBar(object player, List<UiControl> controls, string key, int tab,
        string listName, string hint)
    {
        var screens = ScreensOf(player);
        if (!screens.IsOpen(Overview) || screens.GetTab(Overview, "TabsMain") != tab ||
            controls.Find(c => c.Type == "Window") is not {} window) return false;
        string framePrefix = key == CraftTab ? "NueCraft" : "NueResearch";
        if (controls.Find(c => c.Name == listName) is not {} list ||
            controls.Find(c => c.Name == framePrefix + "ListFrame") is not {} listFrame) return false;

        var bounds = list.Bounds.Intersect(list.Clip ?? window.Bounds);
        float scale = (float)Property(player, "UiScale");
        float gap = Math.Max(2, 3 * scale);
        float height = Math.Min(27 * scale, window.Bounds.Height * .031f);
        float y = listFrame.Bounds.Y - 2 * height - 2 * gap;
        float innerWidth = bounds.Width - 2 * gap;
        if (height <= 0 || innerWidth <= gap) return false;

        var field = new UiRect(bounds.X + gap, y, innerWidth, height);
        AddStockSearch(controls, screens, Overview, window.Bounds, field, key, hint);
        AddProductionScope(controls, field with { Y = y + height + gap }, key);
        return true;
    }

    private static IEnumerable<CodeInstruction> SearchAllCrafts(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            yield return op;
            if (EnumerableCall<CraftOptionView>(op, nameof(Enumerable.ToList)))
            {
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SearchMod), nameof(CraftMatches)));
            }
        }
    }

    private static IEnumerable<CodeInstruction> SearchAllResearch(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            if (EnumerableCall<ResearchOption>(op, nameof(Enumerable.Where)))
                op.operand = AccessTools.Method(typeof(SearchMod), nameof(ResearchMatches));
            yield return op;
        }
    }

    private static bool EnumerableCall<T>(CodeInstruction op, string name) =>
        op.operand is MethodInfo { IsGenericMethod: true } method && method.Name == name &&
        method.DeclaringType == typeof(Enumerable) && method.GetGenericArguments()[0] == typeof(T);

    private static List<CraftOptionView> CraftMatches(List<CraftOptionView> local, object production)
    {
        string query = Query(CraftTab);
        if (!craftAllStations) return query.Length == 0 ? local : local.Where(row => Match(row.Name, query)).ToList();
        var snapshot = SnapshotOf(ProductionPlayer.GetValue(production)!);
        return snapshot.Crafts.Values.SelectMany(rows => rows)
            .Where(row => Match(row.Name, query))
            .OrderByDescending(row => row.Unlocked).ThenBy(row => row.Name, StringComparer.Ordinal)
            .DistinctBy(row => row.Key).ToList();
    }

    private static IEnumerable<ResearchOption> ResearchMatches(IEnumerable<ResearchOption> rows,
        Func<ResearchOption, bool> currentCategory)
    {
        string query = Query(ResearchTab);
        return rows.Where(row => (!researchReadyOnly || row.Affordable && !row.BenchTooLow && !row.RequirementsUnmet) &&
            (query.Length == 0 ? currentCategory(row) : Match(row.Name, query)));
    }

    private static void RouteCraftResult(object __instance, MyGuiEvent e)
    {
        if (!craftAllStations || e.Screen != Overview || !e.Widget.StartsWith("craft-row-", StringComparison.Ordinal) ||
            !TryCraftRecipe(e.Action, out string recipe, out bool queue)) return;
        var stations = SnapshotOf(ProductionPlayer.GetValue(__instance)!).Crafts;
        var current = CraftStation.GetValue(__instance) as string;
        if (FindRecipe(stations, recipe, current, queue) is {} result && result.Station != current)
            CraftStation.SetValue(__instance, result.Station);
    }

    private static bool TryCraftRecipe(string action, out string recipe, out bool queue)
    {
        const string enqueue = "craft-queue:", focus = "craft-focus:";
        queue = action.StartsWith(enqueue, StringComparison.Ordinal);
        recipe = queue ? action[enqueue.Length..] :
            action.StartsWith(focus, StringComparison.Ordinal) ? action[focus.Length..] : "";
        return recipe.Length > 0;
    }

    private static (string Station, CraftOptionView Option)? FindRecipe(
        IReadOnlyDictionary<string, IReadOnlyList<CraftOptionView>> stations, string recipe, string? current, bool unlocked)
    {
        bool Matches(CraftOptionView row) => row.Key == recipe && (!unlocked || row.Unlocked);
        if (current is not null && stations.TryGetValue(current, out var local) && local.FirstOrDefault(Matches) is {} option)
            return (current, option);
        foreach (var (station, rows) in stations)
            if (rows.FirstOrDefault(Matches) is {} match) return (station, match);
        return null;
    }

    private static void CraftIconTooltip(object __instance, List<UiControl> controls)
    {
        var player = TooltipPlayer.GetValue(__instance)!;
        var screens = ScreensOf(player);
        if (!screens.IsOpen(Overview) || screens.GetTab(Overview, "TabsMain") != 3 ||
            PlayerMouse.GetValue(player) is not Vector2 mouse ||
            screens.HitTest(mouse) is not { Screen: Overview } hit ||
            !hit.Control.Name.StartsWith("craft-row-", StringComparison.Ordinal) ||
            !TryCraftRecipe(hit.Control.Action, out string recipe, out bool unlocked)) return;

        var stations = SnapshotOf(player).Crafts;
        var current = CraftStation.GetValue(Property(player, "Production")) as string;
        if (FindRecipe(stations, recipe, current, unlocked) is not {} result || result.Option.Product is not {} item) return;

        int width = (int)PlayerWidth.GetValue(player)!, height = (int)PlayerHeight.GetValue(player)!;
        float size = Math.Clamp(68 * (float)Property(player, "UiScale"), 42, 104);
        const float pad = 6, offset = 14;
        float x = mouse.X + offset + size <= width ? mouse.X + offset : Math.Max(0, mouse.X - offset - size);
        float y = Math.Clamp(mouse.Y + offset, 0, Math.Max(0, height - size));
        var popup = new UiRect(x, y, size, size);
        controls.Add(new("NueCraftIconTooltip", "Widget", popup, "", "", "Kenshi_GenericTextBoxSkin",
            true, new Dictionary<string, string>(), new Vector4(.09f, .07f, .05f, .96f), Pickable: false, Clip: popup));
        float cell = (size - 2 * pad) / Math.Max(1, Math.Max(item.Width, item.Height));
        float iconWidth = Math.Max(1, item.Width) * cell, iconHeight = Math.Max(1, item.Height) * cell;
        var icon = new UiRect(x + (size - iconWidth) / 2, y + (size - iconHeight) / 2, iconWidth, iconHeight);
        DrawItemCell.Invoke(ItemCells.Invoke(player, null), [controls, "NueCraftTooltipItem", icon, item.Record,
            item.Material, item.Name, 1, null, "", item.Index, popup, false, null, item.Colour, item.Rotated, false, ""]);
    }
}
