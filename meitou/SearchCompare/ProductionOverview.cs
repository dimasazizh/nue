using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.SearchCompare;

public sealed partial class SearchMod
{
    private static bool craftAllStations;
    private static bool researchReadyOnly;

    internal static void InstallProductionOverview(ModContext context)
    {
        HarmonyMethod Hook(string name) => new(typeof(SearchMod), name);
        context.Harmony.Patch(AccessTools.Method(Production, "AddCraftContent"), postfix: Hook(nameof(DecorateCraftOverview)));
        context.Harmony.Patch(AccessTools.Method(Production, "AddResearchContent"), postfix: Hook(nameof(DecorateResearchOverview)));
        context.Harmony.Patch(AccessTools.Method(Router, "FaithfulAction"), prefix: Hook(nameof(ProductionScopeInput)));
    }

    private static bool ProductionScopeInput(object __instance, MyGuiEvent e)
    {
        if (e.Screen != Overview) return true;
        bool crafting;
        switch (e.Action)
        {
            case "nue-production:craft-local": crafting = true; craftAllStations = false; break;
            case "nue-production:craft-all": crafting = true; craftAllStations = true; break;
            case "nue-production:research-all": crafting = false; researchReadyOnly = false; break;
            case "nue-production:research-ready": crafting = false; researchReadyOnly = true; break;
            default: return true;
        }

        var production = Property(RouterPlayer.GetValue(__instance)!, "Production");
        if (ClearProductionListScroll is not null)
            ClearProductionListScroll.Invoke(production, [crafting ? CraftListView : ResearchListView]);
        else
            (crafting ? CraftScroll : ResearchScroll)?.SetValue(production, 0f);
        return false;
    }

    private static void AddProductionScope(List<UiControl> controls, UiRect scope, string key)
    {
        var left = scope with { Width = (scope.Width - 3) / 2 };
        var right = left with { X = left.X + left.Width + 3 };
        if (key == CraftTab)
        {
            OverviewButton(controls, "NueCraftLocalScope", left, "Selected station", "nue-production:craft-local", !craftAllStations);
            OverviewButton(controls, "NueCraftAllScope", right, "All stations", "nue-production:craft-all", craftAllStations);
        }
        else
        {
            OverviewButton(controls, "NueResearchAllScope", left, "All statuses", "nue-production:research-all", !researchReadyOnly);
            OverviewButton(controls, "NueResearchReadyScope", right, "Ready to research", "nue-production:research-ready", researchReadyOnly);
        }
    }

    private static void DecorateResearchOverview(object __instance, List<UiControl> controls)
    {
        if (ProductionPlayer.GetValue(__instance) is not {} player || ScreensOf(player).GetTab(Overview, "TabsMain") != 2 ||
            controls.Find(c => c.Name == "ResearchQueueList") is not {} queue) return;

        var research = SnapshotOf(player).Research;
        string title = research.BenchLevel <= 0 ? "No research bench" :
            research.Queue.Count == 0 ? "No research queued" : NueText.Get("Current research") + "  ·  " + research.Queue[0].Name;
        var header = ProductionQueueHeader(queue.Bounds);
        OverviewText(controls, "NueResearchQueueHeading", header, title, translate: research.Queue.Count == 0 || research.BenchLevel <= 0);
        if (research.BenchLevel <= 0)
        {
            controls.RemoveAll(c => c.Name == "ResearchBenchMessage");
            OverviewText(controls, "NueResearchBenchHint", header with { Y = header.Y + header.Height },
                "Build a research bench and assign a researcher.");
        }
        else if (research.Queue.Count > 0)
            DrawQueueProgress(controls, "NueResearchActiveProgress", header, research.Queue[0].Progress);

        if (!controls.Any(c => c.Name.StartsWith("research-row-", StringComparison.Ordinal)) &&
            controls.Find(c => c.Name == "NueResearchListFrame") is { } emptyList)
            OverviewText(controls, "NueResearchEmpty", emptyList.Bounds with { Height = header.Height * 2 },
                Query(ResearchTab).Length > 0 ? "No matching blueprints" : "No blueprints in this view", "Center VCenter");

        var queued = research.Queue.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < controls.Count; i++)
        {
            var row = controls[i];
            if (!row.Name.StartsWith("research-row-", StringComparison.Ordinal) || row.Caption.Length == 0) continue;
            foreach (var option in research.Available)
            {
                if (row.Action != "research-queue:" + option.Id &&
                    !row.Caption.Contains(option.Name, StringComparison.Ordinal)) continue;
                string status = queued.Contains(option.Id) ? "Queued" :
                    research.BenchLevel <= 0 ? "No bench" : option.BenchTooLow ? "Bench level too low" :
                    option.RequirementsUnmet ? "Prerequisites missing" : !option.Affordable ? "Materials missing" : "Ready";
                controls[i] = WithProductionStatus(row with { Caption = row.Caption + "  ·  " + NueText.Get(status) }, status);
                break;
            }
        }
    }

    private static void DecorateCraftOverview(object __instance, List<UiControl> controls)
    {
        if (ProductionPlayer.GetValue(__instance) is not {} player || ScreensOf(player).GetTab(Overview, "TabsMain") != 3 ||
            controls.Find(c => c.Name == "CraftQueue") is not {} queue) return;

        var snapshot = SnapshotOf(player);
        var current = CraftStation.GetValue(__instance) as string;
        var station = snapshot.CraftStations.FirstOrDefault(site => site.Site == current);
        string title = station.Name ?? (snapshot.CraftStations.Count == 0 ? "No crafting stations" : "Select a station");
        var header = ProductionQueueHeader(queue.Bounds);
        OverviewText(controls, "NueCraftQueueHeading", header, title, translate: station.Name is null);
        if (current is not null && snapshot.Machines.FirstOrDefault(machine => machine.Site == current)?.Craft is {} craft)
        {
            if (craft.Queue.Count > 0)
            {
                var active = craft.Queue[0];
                var activeLine = header with { Y = header.Y + header.Height };
                OverviewText(controls, "NueCraftActiveRecipe", activeLine,
                    NueText.Get("Current recipe") + "  ·  " + active.Name, translate: false);
                DrawQueueProgress(controls, "NueCraftActiveProgress", activeLine, active.Progress);
            }
            else OverviewText(controls, "NueCraftQueueEmpty", header with { Y = header.Y + header.Height }, "No recipes queued");
        }

        bool hasRecipes = controls.Any(row => row.Name.StartsWith("craft-row-", StringComparison.Ordinal));
        if (!hasRecipes && controls.Find(c => c.Name == "NueCraftListFrame") is { } list)
        {
            string hint = snapshot.CraftStations.Count == 0 ? "Build a crafting station to see its recipes." :
                Query(CraftTab).Length > 0 ? "No matching recipes" : "Select a station or search for a recipe.";
            OverviewText(controls, "NueCraftEmpty", list.Bounds with { Height = header.Height * 2 }, hint, "Center VCenter");
        }
        if (controls.Find(c => c.Name == "CraftingStationsList") is { } stations && snapshot.CraftStations.Count == 0)
            OverviewText(controls, "NueCraftNoStations", stations.Bounds with { Height = header.Height * 2 }, "No stations", "Center VCenter");

        for (int i = 0; i < controls.Count; i++)
        {
            var row = controls[i];
            if (!row.Name.StartsWith("craft-row-", StringComparison.Ordinal) ||
                !TryCraftRecipe(row.Action, out string recipe, out bool enqueue) ||
                FindRecipe(snapshot.Crafts, recipe, current, enqueue) is not {} match) continue;

            var machine = snapshot.Machines.FirstOrDefault(site => site.Site == match.Station);
            bool missing = machine is not null && match.Option.Inputs.Any(input =>
                machine.Inputs.Any(slot => slot.Item == input.Item1) &&
                machine.Inputs.Where(slot => slot.Item == input.Item1).Sum(slot => slot.Count) < input.Item2);
            string status = !match.Option.Unlocked ? "Locked" : missing ? "Materials missing at station" : "Unlocked";
            if (craftAllStations)
            {
                string? destination = snapshot.CraftStations.FirstOrDefault(site => site.Site == match.Station).Name;
                if (!string.IsNullOrEmpty(destination))
                {
                    if (row.Caption.Length > 0) row = row with { Caption = row.Caption + "  ·  " + destination };
                    controls[i] = WithProductionStatus(row, status, destination);
                    continue;
                }
            }
            controls[i] = WithProductionStatus(row, status);
        }
    }

    private static UiControl WithProductionStatus(UiControl row, string status, string? extra = null)
    {
        var style = new Dictionary<string, string>(row.Properties);
        string hint = extra is null ? NueText.Get(status) : NueText.Get(status) + "  ·  " + extra;
        style["tooltip_type"] = "0";
        style["tooltip_text"] = hint;
        return row with { Properties = style };
    }

    private static UiRect ProductionQueueHeader(UiRect queue)
    {
        float line = Math.Clamp(queue.Height * .035f, 16, 25);
        return new(queue.X, queue.Y - line * 2.65f, queue.Width, line);
    }

    private static void DrawQueueProgress(List<UiControl> controls, string name, UiRect header, float progress)
    {
        float fraction = Math.Clamp(progress, 0, 1);
        var bar = new UiRect(header.X, header.Y + header.Height + 2, header.Width, Math.Max(2, header.Height * .13f));
        controls.Add(new(name + "Track", "Widget", bar, "", "", "", true, new Dictionary<string, string>(),
            new(.31f, .25f, .19f, 1), Pickable: false, Clip: bar));
        if (fraction > 0)
            controls.Add(new(name, "Widget", bar with { Width = bar.Width * fraction }, "", "", "", true,
                new Dictionary<string, string>(), new(.91f, .74f, .45f, 1), Pickable: false, Clip: bar));
    }
}
