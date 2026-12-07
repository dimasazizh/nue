using System.Globalization;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Nue.HoverStats;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class HudStatsRows
{
    private static readonly string[] BonusLabels = ["Athletics XP", "Strength XP", "Toughness XP"];
    private static readonly string[] BonusIcons = ["NUE_Stats_athletics", "NUE_Stats_weapons", "NUE_Icon_block"];

    internal static void Arrange(List<UiControl> controls, UiRect area, object player)
    {
        if (area.Width <= 0 || area.Height <= 0) return;
        var rows = new List<(UiControl Label, UiControl Value, int Bonus)>();
        foreach (string panel in new[] { "StatsText", "ExtendedStatsText" })
        {
            string prefix = panel + "-label-";
            foreach (var label in controls.Where(c => c.Name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                string valueName = panel + "-value-" + label.Name[prefix.Length..];
                if (controls.Find(c => c.Name == valueName) is not { } value) continue;
                int bonus = panel == "ExtendedStatsText" ? Array.FindIndex(BonusLabels, name => IsLabel(label, name)) : -1;
                rows.Add((label, value, bonus));
            }
        }
        if (rows.Count == 0) return;
        controls.RemoveAll(c => c.Name.StartsWith("StatsText-", StringComparison.Ordinal) ||
            c.Name.StartsWith("ExtendedStatsText-", StringComparison.Ordinal));

        bool bonuses = rows.Any(r => r.Bonus >= 0);
        int regular = rows.Count(r => r.Bonus < 0);
        float rowHeight = area.Height / Math.Max(1, regular + (bonuses ? 1 : 0));
        var subject = StatsMod.DisplayLead(player);
        float y = area.Y;
        foreach (var (label, value, bonus) in rows)
        {
            if (bonus >= 0)
            {
                float width = area.Width / BonusLabels.Length;
                float side = Math.Min(rowHeight * .75f, width * .28f);
                float x = area.X + bonus * width;
                float bottom = area.Y + area.Height - rowHeight;
                var icon = new UiRect(x + side * .12f, bottom + (rowHeight - side) / 2, side, side);
                controls.Add(new("NueHudXpBonus-" + bonus, "Widget", icon, "", "", BonusIcons[bonus], true,
                    new Dictionary<string, string> { ["tooltip_type"] = "0", ["tooltip_text"] = NueText.Get(BonusLabels[bonus]) },
                    default, Pickable: true, Clip: area));
                controls.Add(Place(value, new(icon.X + side, bottom, width - side * 1.12f, rowHeight), right: false));
                continue;
            }

            var stat = StatOf(label);
            float pie = stat is not null && subject is not null ? rowHeight * .85f : 0;
            float labelWidth = area.Width * .53f;
            controls.Add(Place(label, new(area.X, y, labelWidth, rowHeight), right: false));
            controls.Add(Place(value, new(area.X + labelWidth, y, area.Width - labelWidth - pie, rowHeight), right: true));
            if (stat is { } skill && subject is not null)
            {
                float level = subject.AllSkills.ElementAtOrDefault((int)skill);
                SkillsLayout.AddProgressPie(controls, value, level - MathF.Floor(level), area.X + area.Width - pie,
                    y, rowHeight, area);
            }
            y += rowHeight;
        }

        UiControl Place(UiControl control, UiRect bounds, bool right)
        {
            float size = Math.Max(1, Math.Min(rowHeight * .74f, bounds.Width / Math.Max(1, control.Caption.Length) * 1.65f));
            var style = new Dictionary<string, string>(control.Properties)
            {
                ["FontPixels"] = Math.Max(1, (int)MathF.Floor(size)).ToString(CultureInfo.InvariantCulture),
                ["TextAlign"] = right ? "Right VCenter" : "Left VCenter"
            };
            return control with { Bounds = bounds, Clip = bounds.Intersect(area), Properties = style };
        }
    }

    private static bool IsLabel(UiControl label, string name)
    {
        string text = label.Caption.Trim().TrimEnd(':').TrimEnd();
        return text.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            text.Equals(NueText.Get(name + ":").TrimEnd(':'), StringComparison.CurrentCultureIgnoreCase);
    }

    private static StatsEnumerated? StatOf(UiControl label)
    {
        if (IsLabel(label, "Attack")) return StatsEnumerated.MeleeAttack;
        if (IsLabel(label, "Defense")) return StatsEnumerated.MeleeDefence;
        if (IsLabel(label, "Dodge")) return StatsEnumerated.Dodge;
        if (IsLabel(label, "Strength")) return StatsEnumerated.Strength;
        if (IsLabel(label, "Dexterity")) return StatsEnumerated.Dexterity;
        if (IsLabel(label, "Toughness")) return StatsEnumerated.Toughness;
        if (IsLabel(label, "Perception")) return StatsEnumerated.Perception;
        return null;
    }
}
