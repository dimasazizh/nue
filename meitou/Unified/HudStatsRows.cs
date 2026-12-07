using System.Globalization;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Nue.HoverStats;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class HudStatsRows
{
    private static readonly string[] BonusLabels = ["Athletics XP", "Strength XP", "Toughness XP"];
    private static readonly string[] BonusIcons = ["NUE_Stats_athletics", "NUE_Stats_weapons", "NUE_Icon_block"];

    internal static void Arrange(List<UiControl> controls, UiRect area, object player, UiPainter? painter, int viewportHeight)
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

        float horizontalPadding = area.Width * .04f;
        float verticalPadding = area.Height * .035f;
        area = new(area.X + horizontalPadding, area.Y + verticalPadding,
            area.Width - 2 * horizontalPadding, area.Height - 2 * verticalPadding);
        var bonuses = rows.Where(r => r.Bonus >= 0).OrderBy(r => r.Bonus).ToArray();
        int regular = rows.Count - bonuses.Length;
        float rowHeight = area.Height / (regular + (bonuses.Length > 0 ? 1 : 0));
        int fontSize = Math.Max(1, (int)(rowHeight * .74f));
        var subject = StatsMod.DisplayLead(player);
        float y = area.Y;
        foreach (var (label, value, bonus) in rows)
        {
            if (bonus >= 0) continue;

            var stat = StatOf(label);
            float pie = stat is not null && subject is not null ? rowHeight * .76f : 0;
            float pieGap = pie > 0 ? rowHeight * .28f : 0;
            float labelWidth = area.Width * .53f;
            controls.Add(Place(label, new(area.X, y, labelWidth, rowHeight), right: false));
            controls.Add(Place(value, new(area.X + labelWidth, y, area.Width - labelWidth - pie - pieGap, rowHeight), right: true));
            if (stat is { } skill && subject is not null)
            {
                float level = subject.AllSkills.ElementAtOrDefault((int)skill);
                SkillsLayout.AddProgressPie(controls, value, level - MathF.Floor(level), area.X + area.Width - pie,
                    y, rowHeight, area);
            }
            y += rowHeight;
        }

        if (bonuses.Length > 0)
        {
            float columnWidth = area.Width / bonuses.Length;
            float side = Math.Min(rowHeight * .72f, columnWidth * .25f);
            float iconGap = Math.Min(rowHeight * .18f, columnWidth * .08f);
            float groupGap = Math.Min(rowHeight * .75f, columnWidth * .20f);
            float maxTextWidth = columnWidth - side - iconGap - groupGap;
            var widths = bonuses.Select(r => Math.Min(maxTextWidth, MathF.Ceiling(Measure(r.Value, fontSize)) + 1)).ToArray();
            float totalWidth = widths.Sum() + bonuses.Length * (side + iconGap) + (bonuses.Length - 1) * groupGap;
            float x = area.X + (area.Width - totalWidth) / 2;
            for (int i = 0; i < bonuses.Length; i++)
            {
                var (_, value, bonus) = bonuses[i];
                var icon = new UiRect(x, y + (rowHeight - side) / 2, side, side);
                controls.Add(new("NueHudXpBonus-" + bonus, "Widget", icon, "", "", BonusIcons[bonus], true,
                    new Dictionary<string, string> { ["tooltip_type"] = "0", ["tooltip_text"] = NueText.Get(BonusLabels[bonus]) },
                    default, Pickable: true, Clip: area));
                controls.Add(Place(value, new(x + side + iconGap, y, widths[i], rowHeight), right: false));
                x += side + iconGap + widths[i] + groupGap;
            }
        }

        float Measure(UiControl control, int pixels)
        {
            string font = control.Properties.GetValueOrDefault("FontName", "Kenshi_StandardFont_Medium");
            return painter?.MeasureText(font, control.Caption, viewportHeight, 0, pixels).Width
                ?? control.Caption.Length * pixels / 1.65f;
        }

        UiControl Place(UiControl control, UiRect bounds, bool right)
        {
            int size = fontSize;
            while (size > 1 && Measure(control, size) > bounds.Width) size--;
            var style = new Dictionary<string, string>(control.Properties)
            {
                ["FontPixels"] = size.ToString(CultureInfo.InvariantCulture),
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
