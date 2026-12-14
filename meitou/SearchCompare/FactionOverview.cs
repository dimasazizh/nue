using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.SearchCompare;

public sealed partial class SearchMod
{
    private static readonly string[] FactionFilters = ["All", "Hostile", "Neutral", "Allied"];
    private static FieldInfo? factionScroll;
    private static PropertyInfo? factionWindow;
    private static FieldInfo? factionPlayer;
    private static IReadOnlyList<FactionListRow> factionRows = [];
    private static int factionFilter;
    private static bool sortStanding;
    private static int? selectedFaction;

    internal static void InstallFactionOverview(ModContext context)
    {
        var window = Ui("FactionWindow");
        factionScroll = AccessTools.Field(window, "_relationsScroll");
        factionPlayer = AccessTools.Field(window, "<player>P");
        factionWindow = AccessTools.Property(RouterPlayer.FieldType, "FactionWindow");
        context.ArrangeFactionList(ArrangeRelations);
        context.Harmony.Patch(AccessTools.Method(window, "AddFactionContent"),
            postfix: new HarmonyMethod(typeof(SearchMod), nameof(DecorateFaction)));
        context.Harmony.Patch(AccessTools.Method(Router, "FaithfulAction"),
            prefix: new HarmonyMethod(typeof(SearchMod), nameof(FactionInput)) { priority = Priority.First });
    }

    private static IReadOnlyList<FactionListRow> ArrangeRelations(IReadOnlyList<FactionListRow> rows)
    {
        factionRows = rows;
        string query = Query("faction");
        var matches = rows.Where(row => Match(row.Name, query) &&
            (factionFilter == 0 || factionFilter == FactionStanding(row.Relation)));
        return (sortStanding ? matches.OrderBy(row => row.Relation).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            : matches.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)).ToArray();
    }

    private static int FactionStanding(float relation) => relation <= -30 ? 1 : relation >= 50 ? 3 : 2;

    private static bool FactionInput(object __instance, MyGuiEvent e)
    {
        if (e.Screen != Overview) return true;
        var player = RouterPlayer.GetValue(__instance)!;
        switch (e.Action)
        {
            case "text" when e.Widget == Prefix + "faction":
                Queries[e.Widget] = e.Text;
                break;
            case ClearAction when e.Widget == "NueClear.faction":
                ScreensOf(player).SetText(Overview, Prefix + "faction", "");
                Queries.Remove(Prefix + "faction");
                break;
            case "nue-faction:sort":
                sortStanding = !sortStanding;
                break;
            default:
                const string filter = "nue-faction:filter:";
                const string select = "nue-faction:select:";
                if (e.Action.StartsWith(filter, StringComparison.Ordinal) &&
                    int.TryParse(e.Action[filter.Length..], out int group) && group >= 0 && group < FactionFilters.Length)
                    factionFilter = group;
                else if (e.Action.StartsWith(select, StringComparison.Ordinal) &&
                    int.TryParse(e.Action[select.Length..], out int faction))
                {
                    selectedFaction = faction;
                    return false;
                }
                else return true;
                break;
        }

        if (factionWindow?.GetValue(player) is {} window) factionScroll?.SetValue(window, 0f);
        return false;
    }

    private static void DecorateFaction(object __instance, List<UiControl> controls)
    {
        if (factionPlayer?.GetValue(__instance) is not {} player ||
            controls.Find(c => c.Name == "RelationsPanel") is not {} panel ||
            controls.Find(c => c.Type == "Window") is not {} window) return;
        var host = ScreensOf(player);
        if (host.GetTab(Overview, "TabsMain") != 1) return;

        var list = panel.Bounds;
        float line = Math.Clamp(window.Bounds.Height * .029f, 18, 32);
        float gap = line * .2f;
        float sortWidth = list.Width * .28f;
        var search = new UiRect(list.X, list.Y - 3 * line - gap, list.Width - sortWidth - gap, line);
        AddStockSearch(controls, host, Overview, window.Bounds, search, "faction", "Search factions");
        var sort = search with { X = search.X + search.Width + gap, Width = sortWidth };
        OverviewButton(controls, "NueFactionSort", sort, sortStanding ? "Sort by standing" : "Sort by name", "nue-faction:sort");
        float filterWidth = (list.Width - 3 * gap) / FactionFilters.Length;
        for (int i = 0; i < FactionFilters.Length; i++)
        {
            var bounds = new UiRect(list.X + i * (filterWidth + gap), list.Y - 2 * line, filterWidth, line);
            OverviewButton(controls, "NueFactionFilter" + i, bounds, FactionFilters[i], "nue-faction:filter:" + i, factionFilter == i);
        }

        var labels = new UiRect(list.X + gap, list.Y - line, list.Width - 2 * gap, line);
        OverviewText(controls, "NueFactionColumn", labels with { Width = labels.Width * .50f }, "Faction");
        OverviewText(controls, "NueFactionScale", labels with { X = labels.X + labels.Width * .52f, Width = labels.Width * .31f }, "−100   ·   0   ·   +100", "Center VCenter");
        OverviewText(controls, "NueFactionStanding", labels, "Standing", "Right VCenter");

        DecorateFactionRows(controls, list);
        if (controls.Find(c => c.Name == "FactionNameText") is { } nameBox)
        {
            var name = nameBox.Bounds;
            var detail = new UiRect(name.X, name.Y + name.Height + gap, name.Width, line * 3);
            controls.Add(new("NueFactionDetail", "Widget", detail, "", "", "Kenshi_GenericTextBoxSkin", true,
                new Dictionary<string, string>(), default, Pickable: false, Clip: detail));
            var text = new UiRect(detail.X + gap * 2, detail.Y + gap, detail.Width - gap * 4, line);
            if (selectedFaction is int id && factionRows.FirstOrDefault(row => row.Faction == id) is var row && row.Name is { Length: > 0 })
            {
                int category = FactionStanding(row.Relation);
                OverviewText(controls, "NueFactionSelectedName", text, row.Name, translate: false);
                string standing = NueText.Get(FactionFilters[category]) + "  ·  " + StandingValue(row.Relation);
                OverviewText(controls, "NueFactionSelectedStanding", text with { Y = text.Y + line }, standing,
                    colour: RelationColour(row.Relation), translate: false);
            }
            else OverviewText(controls, "NueFactionSelectHint", text, "Select a faction to inspect its standing.");
        }

        if (controls.Find(c => c.Name == "FactionInfoPanel") is { } events)
        {
            var contents = controls.Where(c => c.Caption.Length > 0 &&
                events.Bounds.Intersect(c.Bounds) == c.Bounds).ToArray();
            var heading = contents.FirstOrDefault(c => c.Caption == "---Upcoming Events---" ||
                c.Caption == NueText.Get("---Upcoming Events---"));
            if (heading is not null) controls.Remove(heading);
            if (contents.Length == (heading is null ? 0 : 1))
            {
                int background = controls.FindIndex(c => c.Skin == "Kenshi_GenericTextBoxSkin" &&
                    c.Bounds.Intersect(events.Bounds) == events.Bounds);
                if (background >= 0)
                {
                    var body = controls[background];
                    var compact = body.Bounds with { Height = Math.Min(body.Bounds.Height, line * 2) };
                    controls[background] = body with { Bounds = compact, Clip = compact.Intersect(body.Clip ?? compact) };
                }
                OverviewText(controls, "NueFactionNoEvents", events.Bounds with { Height = line },
                    "No upcoming events", "Center VCenter");
            }
        }
    }

    private static void DecorateFactionRows(List<UiControl> controls, UiRect list)
    {
        var nativeRows = controls.Where(c => c.Name.StartsWith("faction-", StringComparison.Ordinal) && c.Caption.Length > 0).ToArray();
        foreach (var title in nativeRows)
        {
            var row = factionRows.FirstOrDefault(item => item.Name == title.Caption);
            if (string.IsNullOrEmpty(row.Name)) continue;
            var bounds = new UiRect(list.X + 2, title.Bounds.Y, list.Width - 8, title.Bounds.Height);
            var clip = bounds.Intersect(list).Intersect(title.Clip ?? list);
            if (clip.Width <= 0 || clip.Height <= 0) continue;
            var rowControls = controls.Where(c => c.Name.StartsWith("faction-", StringComparison.Ordinal) &&
                c.Bounds.Y < bounds.Y + bounds.Height && c.Bounds.Y + c.Bounds.Height > bounds.Y).ToHashSet();
            string buttonName = rowControls.FirstOrDefault(c => c.Name.EndsWith("FactionLine", StringComparison.Ordinal))?.Name
                ?? "FactionLine-" + row.Faction;
            controls.RemoveAll(rowControls.Contains);
            OverviewButton(controls, buttonName, bounds, "", "nue-faction:select:" + row.Faction, row.Faction == selectedFaction, clip);
            var text = new UiRect(bounds.X + 6, bounds.Y, bounds.Width - 12, bounds.Height);
            OverviewText(controls, "NueFactionName-" + row.Faction, text with { Width = text.Width * .50f }, row.Name, clip: clip, translate: false);
            OverviewText(controls, "NueFactionValue-" + row.Faction, text, StandingValue(row.Relation), "Right VCenter", RelationColour(row.Relation), clip, false);
            float half = text.Width * .15f, center = text.X + text.Width * .68f;
            float y = bounds.Y + bounds.Height * .45f;
            float fill = half * Math.Clamp(row.Relation / 100, -1f, 1f);
            FactionInk("track", center - half, 2 * half, y, 3, new(.34f, .29f, .24f, 1));
            if (fill != 0) FactionInk("fill", center + Math.Min(0, fill), Math.Abs(fill), y, 3, RelationColour(row.Relation));
            FactionInk("zero", center - .5f, 1, y - 2, 7, new(.78f, .71f, .62f, 1));

            void FactionInk(string part, float x, float width, float top, float height, System.Numerics.Vector4 colour) =>
                controls.Add(new("NueFactionMeter-" + row.Faction + "-" + part, "Widget", new(x, top, width, height),
                    "", "", "", true, new Dictionary<string, string>(), colour, Pickable: false, Clip: clip));
        }
    }

    private static string StandingValue(float relation) => relation.ToString("+0.##;-0.##;0", CultureInfo.InvariantCulture);

    private static System.Numerics.Vector4 RelationColour(float relation) => relation < 0 ? new(.96f, .58f, .49f, 1)
        : relation > 0 ? new(.91f, .74f, .45f, 1) : new(.93f, .87f, .78f, 1);

    private static void OverviewText(List<UiControl> controls, string name, UiRect bounds, string caption,
        string align = "Left VCenter", System.Numerics.Vector4? colour = null, UiRect? clip = null, bool translate = true) =>
        controls.Add(new(name, "TextBox", bounds, translate ? NueText.Get(caption) : caption, "", "", true,
            new Dictionary<string, string> { ["TextAlign"] = align, ["FontName"] = "Kenshi_StandardFont_Medium" },
            default, TextColour: colour ?? new(.94f, .88f, .79f, 1), Pickable: false, Clip: clip ?? bounds));

    private static void OverviewButton(List<UiControl> controls, string name, UiRect bounds, string caption, string action,
        bool selected = false, UiRect? clip = null)
    {
        var style = new Dictionary<string, string> { ["TextAlign"] = "Center VCenter" };
        if (selected) style["Checked"] = "true";
        controls.Add(new(name, "Button", bounds, caption.Length == 0 ? "" : NueText.Get(caption), action, "Kenshi_Button1Skin",
            true, style, default, Pickable: true, Clip: clip ?? bounds));
    }
}
