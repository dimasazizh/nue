using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.HudTabs;

public sealed class HudTabsMod : IMod, IUiExtension
{
    public string Id => "nue.hud-tabs";
    static bool showStats;
    static bool showDetails;
    internal static bool ShowingStats => showStats;
    const string StatsTab = "NueHudStatsTab";
    const string HealthTab = "NueHudHealthTab";
    const string IdentityBackdrop = "NueHudIdentityBackdrop";
    static readonly ConditionalWeakTable<object, TabMotion> TabMotions = new();

    sealed class TabMotion
    {
        long updated;
        public float Stats { get; private set; }
        public float Details { get; private set; }

        public void Update(bool stats, bool details)
        {
            long now = Stopwatch.GetTimestamp();
            float amount = updated == 0 ? 1 : 1 - MathF.Exp(-22 * (float)Stopwatch.GetElapsedTime(updated, now).TotalSeconds);
            updated = now;
            Stats = Move(Stats, stats);
            Details = Move(Details, details);

            float Move(float current, bool active)
            {
                float target = active ? 1 : 0;
                float next = current + (target - current) * amount;
                return Math.Abs(next - target) < .01f ? target : next;
            }
        }
    }

    static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
    static readonly Type Panels = typeof(IMod).Assembly.GetType("Meitou.Game.Ui.HudPanels", true)!;
    static readonly FieldInfo Owner = Panels.GetFields(AccessTools.all).Single(f => f.FieldType == Player);
    static readonly FieldInfo Expanded = AccessTools.Field(Player, "InfoExpanded");
    static readonly PropertyInfo BuildingSelection = AccessTools.Property(Player, "BuildingSelection");
    static readonly MethodInfo BuildingFocus = AccessTools.Method(BuildingSelection.PropertyType, "BuildingFocus");
    static readonly MethodInfo BuildingLines = AccessTools.Method(BuildingSelection.PropertyType, "BuildingLines");
    static readonly PropertyInfo ModButtons = AccessTools.Property(BuildingSelection.PropertyType, "ModButtons");
    static readonly MethodInfo ButtonLines = AccessTools.Method(ModButtons.PropertyType, "Lines");
    static readonly PropertyInfo UiScale = AccessTools.Property(Player, "UiScale");
    static readonly PropertyInfo StandardPixels = AccessTools.Property(Player, "StandardPixels");
    static readonly PropertyInfo? Session = AccessTools.Property(Player, "Session");
    static readonly PropertyInfo? SessionClock = Session is null ? null : AccessTools.Property(Session.PropertyType, "Clock");
    static readonly PropertyInfo? ClockHour = FindClockProperty("HourOfDay");
    static readonly PropertyInfo? ClockSunrise = FindClockProperty("Sunrise");
    static readonly PropertyInfo? ClockSunset = FindClockProperty("Sunset");
    static readonly Func<float, float, float, float>? LampDaylight = FindLampDaylight();
    static readonly PropertyInfo HudVisible = AccessTools.Property(Player, "UiVisible");
    static readonly MethodInfo ArrangeUi = AccessTools.Method(Player, "ArrangeUi");
    static readonly MethodInfo ExecuteUiAction = AccessTools.Method(Player, "ExecuteUiAction");
    static readonly FieldInfo Painter = AccessTools.Field(Player, "UiPainter");
    static readonly FieldInfo Layout = AccessTools.Field(Player, "FaithfulHud");
    static readonly FieldInfo Width = AccessTools.Field(Player, "Width");
    static readonly FieldInfo Height = AccessTools.Field(Player, "Height");
    static readonly Dictionary<string, string> Empty = [];

    public void Initialize(ModContext context)
    {
        context.AddUi(this);
        HarmonyMethod Hook(string name) => new(typeof(HudTabsMod), name);
        context.Harmony.Patch(AccessTools.Method(Player, "ArrangeHud"), prefix: Hook(nameof(Position)), postfix: Hook(nameof(Tabs)));
        context.Harmony.Patch(AccessTools.Method(Panels, "AddHudText"), prefix: Hook(nameof(Expand)),
#if NUE_UNIFIED
            postfix: Hook(nameof(MergeStats)),
#endif
            finalizer: Hook(nameof(Restore)));
        context.Harmony.Patch(AccessTools.Method(Player, "AddLines"), prefix: Hook(nameof(FitRows)),
            postfix: Hook(nameof(ArrangeNameLines)));
    }

    internal static void InstallReadouts(ModContext context)
    {
        context.Harmony.Patch(AccessTools.Method(Player, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(HudTabsMod), nameof(PositionArenaMarks)));
        context.Harmony.Patch(AccessTools.Method(Player, "ArrangeHud"),
            postfix: new HarmonyMethod(typeof(HudTabsMod), nameof(ArrangeReadouts)));
        context.Harmony.Patch(AccessTools.Method(Player, "ModButtonDown"),
            postfix: new HarmonyMethod(typeof(HudTabsMod), nameof(ReverseReadout)));
        var portraits = typeof(IMod).Assembly.GetType("Meitou.Game.Ui.PortraitBar", true)!;
        context.Harmony.Patch(AccessTools.Method(portraits, "AddSquadPortraits"),
            postfix: new HarmonyMethod(typeof(HudTabsMod), nameof(SpaceSquadPortraits)));
    }

    static void PositionArenaMarks(List<UiControl> controls)
    {
        const string marks = "proving-grounds.marks-hud.PG_MarksHUD";
        if (controls.Find(c => c.Name == "NUE_RightHudBackdrop") is not { } hud ||
            controls.Find(c => c.Name.EndsWith(marks, StringComparison.Ordinal)) is not { } panel)
            return;

        float dx = hud.Bounds.X + (hud.Bounds.Width - panel.Bounds.Width) / 2 - panel.Bounds.X;
        float dy = hud.Bounds.Y - panel.Bounds.Height - 5 - panel.Bounds.Y;
        for (int i = 0; i < controls.Count; i++)
        {
            var control = controls[i];
            if (!control.Name.EndsWith(marks, StringComparison.Ordinal) &&
                !control.Name.EndsWith(marks + "Text", StringComparison.Ordinal)) continue;
            controls[i] = control with
            {
                Bounds = Shift(control.Bounds),
                Clip = control.Clip is { } clip ? Shift(clip) : null
            };
        }
        UiRect Shift(UiRect rect) => rect with { X = rect.X + dx, Y = rect.Y + dy };
    }

    static void SpaceSquadPortraits(List<UiControl> controls, UiRect panel)
    {
        var cells = controls.Where(c => c.Action == "meitou:member" && c.Name.StartsWith("member-", StringComparison.Ordinal))
            .ToDictionary(c => c.Argument, c => c.Bounds, StringComparer.Ordinal);
        if (cells.Count == 0) return;
        const float scale = .94f;
        float left = cells.Values.Min(c => c.X + c.Width * (1 - scale) / 2);
        var firstTab = controls.Find(c => c.Name == "SquadPanel@tab0");
        for (int i = 0; i < controls.Count; i++)
        {
            var control = controls[i];
            if (firstTab is not null && control.Name.StartsWith("SquadPanel@tab", StringComparison.Ordinal))
            {
                float x = control.Bounds.X + left - firstTab.Bounds.X;
                float width = Math.Max(0, Math.Min(control.Bounds.Width, panel.X + panel.Width - x));
                controls[i] = control with { Bounds = control.Bounds with { X = x, Width = width } };
                continue;
            }
            if (!(control.Name.StartsWith("portrait-", StringComparison.Ordinal) ||
                  control.Name.StartsWith("member-", StringComparison.Ordinal)) ||
                !cells.TryGetValue(control.Name[(control.Name.LastIndexOf('-') + 1)..], out var cell)) continue;
            var bounds = control.Bounds;
            float centerX = cell.X + cell.Width / 2, centerY = cell.Y + cell.Height / 2;
            controls[i] = control with { Bounds = new UiRect(centerX + (bounds.X - centerX) * scale,
                centerY + (bounds.Y - centerY) * scale, bounds.Width * scale, bounds.Height * scale) };
        }
    }

    static void ReverseReadout(object __instance, MouseButton button, Vector2 p, ref bool __result)
    {
        if (__result || button != MouseButton.Right || !(bool)HudVisible.GetValue(__instance)!) return;
        var controls = (IReadOnlyList<UiControl>)ArrangeUi.Invoke(__instance, null)!;
        if (MyGuiPresentation.HitTest(controls, p.X, p.Y) is not { Enabled: true } target) return;
        string? action = target.Action switch
        {
            "meitou:runspeed.1" when target.Name == "SpeedArrowRight" => "runspeed.-1",
            "meitou:floor-up" when target.Name == "FloorArrowUp" => "floor-down",
            "FloorArrowUp" when target.Name == "FloorArrowUp" => "floor-down",
            _ => null
        };
        if (action is null) return;
        ExecuteUiAction.Invoke(__instance, [action, ""]);
        __result = true;
    }

    static void ArrangeReadouts(object __instance, List<UiControl> __result, UiBindings b)
    {
        int squadIndex = __result.FindIndex(c => c.Name == "NueSquadBackground");
        if (__result.Find(c => c.Name == "FloorArrowUp") is { } floor &&
            __result.Find(c => c.Name == "OrdersRangedButton") is { } orders)
        {
            int backdropIndex = __result.FindIndex(c => c.Name == "NUE_RightHudBackdrop");
            if (backdropIndex >= 0)
            {
                var backdrop = __result[backdropIndex];
                var bounds = backdrop.Bounds;
                float leftMargin = Math.Max(0, floor.Bounds.X - bounds.X);
                float top = Math.Min(floor.Bounds.Y, orders.Bounds.Y) - leftMargin;
                var frame = bounds with { Y = top, Height = bounds.Y + bounds.Height - top };
                __result[backdropIndex] = backdrop with { Bounds = frame, Clip = frame };
            }
            if (squadIndex >= 0)
            {
                var panel = __result[squadIndex];
                // The textbox texture has five transparent pixels on each side.
                float inset = MathF.Floor(5 * b.TemplateScale);
                float left = floor.Bounds.X - inset;
                float right = orders.Bounds.X + orders.Bounds.Width + inset;
                if (right > left)
                    __result[squadIndex] = panel with { Bounds = panel.Bounds with { X = left, Width = right - left } };
            }
        }
        const string prefix = "NUE_Art_";
        for (int i = 0; i < __result.Count; i++)
        {
            var icon = __result[i];
            if (icon.Name == "SpeedPanel")
            {
                // Kenshi_CharacterSpeedSet uses square 50 × 50 frames.
                var slot = icon.Bounds;
                float size = Math.Min(slot.Width, slot.Height);
                __result[i] = icon with { Bounds = new UiRect(slot.X + (slot.Width - size) / 2,
                    slot.Y + (slot.Height - size) / 2, size, size) };
                continue;
            }
            bool railIcon = icon.Name.StartsWith(prefix + "Shortcut", StringComparison.Ordinal) ||
                icon.Name == prefix + "BuildButton";
            bool timeIcon = icon.Name.StartsWith(prefix + "TimeSpeedButton", StringComparison.Ordinal);
            if (!(railIcon || timeIcon) ||
                __result.Find(c => c.Name == icon.Name[prefix.Length..]) is not { } button) continue;
            var bounds = button.Bounds;
            float side = Math.Min(bounds.Width, bounds.Height) * .72f;
            bool selected = (button.Properties.TryGetValue("Checked", out var check) ||
                button.Properties.TryGetValue("StateSelected", out check)) &&
                string.Equals(check, "true", StringComparison.OrdinalIgnoreCase);
            __result[i] = icon with { Skin = selected ? icon.Skin + "_Checked" : icon.Skin, Bounds = new UiRect(bounds.X + (bounds.Width - side) / 2,
                bounds.Y + (bounds.Height - side) / 2, side, side) };
        }
        Clock(__instance, __result, b);
    }

    static void Clock(object player, List<UiControl> controls, UiBindings b)
    {
        int index = controls.FindIndex(c => c.Name == "TimeText");
        if (index < 0) return;
        var clock = controls[index];
        float baseSize = (float)StandardPixels.GetValue(player)!;
        float fontSize = baseSize * 1.65f;
        var face = new Dictionary<string, string>(clock.Properties)
        {
            ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["FontPixels"] = Pixels(fontSize),
            ["TextAlign"] = "Center VCenter",
            ["tooltip_type"] = "0",
            ["tooltip_text"] = b.Text.TryGetValue("DayText", out var day) ? day : ""
        };
        controls[index] = clock with { Properties = face, Pickable = true };
        if (ClockPhase(player) is { } phase)
        {
            var row = clock.Bounds;
            float size = Math.Min(baseSize * 2.025f, row.Width * .27f);
            float squadLeft = controls.Find(c => c.Name == "SquadPanel")?.Bounds.X ?? row.X;
            float iconX = Math.Clamp(squadLeft, row.X, row.X + row.Width * .2f);
            float margin = iconX - row.X + size + baseSize * .25f;
            var text = row with { X = row.X + margin, Width = Math.Max(1, row.Width - margin - baseSize * .65f) };
            controls[index] = controls[index] with { Bounds = text, Clip = text };
            AddIcon(controls, "NueClockPhase", new(iconX, row.Y + (row.Height - size) / 2, size, size),
                "clock_" + phase);
        }
        controls.RemoveAll(c => c.Name is "MoneyLabelText" or "MoneyAmountText" or "DayText");
    }

    static PropertyInfo? FindClockProperty(string name) =>
        SessionClock is null ? null : AccessTools.Property(SessionClock.PropertyType, name);

    static Func<float, float, float, float>? FindLampDaylight()
    {
        var lights = typeof(UiControl).Assembly.GetType("Meitou.Data.World.WorldLights");
        if (lights is null)
            return null;
        var method = AccessTools.Method(lights, "DaylightFactor", [typeof(float), typeof(float), typeof(float)]);
        return method is { IsStatic: true } && method.ReturnType == typeof(float)
            ? method.CreateDelegate<Func<float, float, float, float>>()
            : null;
    }

    static string? ClockPhase(object player)
    {
        if (LampDaylight is null || Session?.GetValue(player) is not { } session ||
            SessionClock?.GetValue(session) is not { } clock ||
            ClockHour?.GetValue(clock) is not double hour ||
            ClockSunrise?.GetValue(clock) is not double sunrise ||
            ClockSunset?.GetValue(clock) is not double sunset)
            return null;

        float daylight = LampDaylight((float)hour, (float)sunrise, (float)sunset);
        // The dawn icon originally covered the 10% to 25% part of Meitou's two-hour sunrise ramp.
        double dawnStart = sunrise + 2 * .10 - 1;
        double dawnEnd = sunrise + 2 * .25 - 1;
        if (hour >= dawnStart && hour < dawnEnd)
            return "dawn";
        if (hour >= dawnEnd && hour < sunrise + 2 * .75)
            return "sunrise";

        // Meitou's night-controlled outdoor lights switch on at this daylight level.
        if (daylight <= .1f)
            return "night";

        bool beforeNoon = hour < (sunrise + sunset) / 2;
        if (beforeNoon)
            return "morning";

        return hour >= sunset - 1 ? "sunset" : "noon";
    }

    public void Register(UiRegistration registration)
    {
        registration.RegisterAction("stats", _ => showStats = true);
        registration.RegisterAction("health", _ => showStats = false);
        registration.RegisterAction("details", _ => showDetails = !showDetails);
    }

    static void Position(object __instance, UiBindings b, out UiRect? __state)
    {
        __state = null;
        var layout = (MyGuiLayout)Layout.GetValue(__instance)!;
        if (layout.Find("NUE_HealthBackdrop") is not { } backdrop || b.Hidden.Contains("InformationPanel")
            || b.Hidden.Contains("MedicalPanel"))
            return;

        var screen = new UiRect(0, 0, (int)Width.GetValue(__instance)!, (int)Height.GetValue(__instance)!);
        var dock = (b.RelativePositions.TryGetValue(backdrop, out var position) ? position : backdrop.Position)
            .RelativeTo(screen, true);
        var selection = BuildingSelection.GetValue(__instance);
        if (BuildingFocus.Invoke(selection, null) is { } focus)
        {
            var lines = (ITuple)BuildingLines.Invoke(selection, [focus])!;
            int buttons = ((Array)ButtonLines.Invoke(ModButtons.GetValue(selection), [focus])!).Length;
            int meters = 0;
            while (!b.Hidden.Contains($"LifeBar{meters + 1}") && layout.Find($"LifeBar{meters + 1}") != null)
                meters++;
            ArrangeBuilding(b, dock, (float)UiScale.GetValue(__instance)!, ((Array)lines[1]!).Length,
                ((Array)lines[2]!).Length + buttons, ((Array)lines[5]!).Length, meters,
                (bool)Expanded.GetValue(__instance)!, (float)StandardPixels.GetValue(__instance)!);
            return;
        }
        __state = dock;
        ArrangePanels(b, dock, showStats, (float)StandardPixels.GetValue(__instance)!);
    }

    static void ArrangeBuilding(UiBindings b, UiRect dock, float scale, int state, int stats, int extra, int meters,
        bool expanded, float fontSize)
    {
        float row = 20 * scale, pad = 4 * scale;
        float bottom = dock.Y + dock.Height;
        float cursor = bottom - pad;
        var positions = b.Positions;
        UiRect Above(float height)
        {
            cursor -= height;
            return new(dock.X + pad, cursor, dock.Width - 2 * pad, height);
        }

        // Use the same row spacing as AddHudText, including the visible slice of a scrollable meter list.
        var medical = Above(meters * row);
        if (meters == 0) b.Hidden.Add("MedicalPanelDragAndMove");
        foreach (var name in new[] { "MedicalPanelDragAndMove", "MedicalPanel", "MedicalPanel_Back", "MedicalPanel_Front" })
            positions[name] = medical;
        for (int i = 1; i <= meters; i++)
        {
            float y = medical.Y + (i - 1) * row;
            var bar = new UiRect(medical.X + pad, y + scale, medical.Width * .72f, row - 2 * scale);
            string name = $"LifeBar{i}";
            positions[name] = bar;
            positions[name + "Value"] = new(bar.X + bar.Width, y, medical.Width - bar.Width - 2 * pad, row);
            positions[name + "Tooltip"] = medical with { Y = y, Height = row };
        }
        if (meters > 0) cursor -= pad;
        positions["StatsText"] = Above(stats * row);
        positions["StatsPanel"] = positions["StatsText"];
        positions["ExtendedStatsText"] = Above(expanded ? extra * row : 0);
        if (extra > 0)
        {
            var strip = Above(row);
            positions["ExtendedStatsButton"] = strip with { X = strip.X + strip.Width / 2 - row, Width = row * 2 };
        }
        else b.Hidden.Add("ExtendedStatsButton");
        positions["StateText"] = Above(state * row);
        float headerHeight = HeaderHeight(fontSize, pad);
        var header = dock with { Y = cursor - headerHeight, Height = headerHeight };
        BindHeader(positions, header, fontSize, pad);
        cursor = header.Y;
        var group = dock with { Y = cursor, Height = bottom - cursor };
        positions["ExtendedStatsPanel"] = positions["ExtendingPanel"] = positions["InformationPanel"] = group;
        b.Hidden.Add("NUE_HealthBackdrop");
        b.Hidden.Add("BountyPanel");
    }

    static void ArrangePanels(UiBindings b, UiRect dock, bool stats, float fontSize)
    {
        // Keep the summary immediately above the shared slot. All positions here are screen coordinates.
        float unit = dock.Height / 229f;
        float stateHeight = showDetails ? 98 * unit : 0;
        var state = dock with { Y = dock.Y - stateHeight, Height = stateHeight };
        float pad = 4 * unit;
        float headerHeight = HeaderHeight(fontSize, pad);
        var header = state with { Y = state.Y - headerHeight, Height = headerHeight };
        var bounty = state with { Y = header.Y - 32 * unit, Height = 32 * unit };
        var group = bounty with { Height = dock.Y + dock.Height - bounty.Y };
        var p = b.Positions;
        p["InformationPanel"] = group;
        p["ExtendingPanel"] = group;
        p["BountyPanel"] = bounty;
        BindHeader(p, header, fontSize, pad);
        p["ExtendedStatsPanel"] = state;
        if (showDetails) p["StateText"] = Inset(state, 4 * unit);
        else
        {
            b.Hidden.Add("StateText");
            b.Hidden.Add("ExtendedStatsPanel");
        }
        b.Hidden.Add("ExtendedStatsButton");
        // This host normally shares the summary background. Tabs() places it inside the stats slot.
        b.Hidden.Add("ExtendedStatsText");
        if (stats)
        {
            b.Hidden.Add("NUE_HealthBackdrop");
            b.Hidden.Add("MedicalPanelDragAndMove");
            p["StatsPanel"] = dock;
            p["StatsText"] = Inset(dock with { Height = dock.Height
#if !NUE_UNIFIED
                / 2
#endif
            }, 3 * unit);
        }
        else b.Hidden.Add("StatsPanel");
    }

    static float NameHeight(float size) => MathF.Ceiling(size * 1.75f);
    static float SecondaryHeight(float size) => MathF.Ceiling(size * 1.45f);
    static float HeaderHeight(float size, float pad) => NameHeight(size) + 2 * SecondaryHeight(size) + 2 * pad;

    static void BindHeader(IDictionary<string, UiRect> positions, UiRect header, float size, float pad)
    {
        var names = header with { Y = header.Y + pad, Height = NameHeight(size) + SecondaryHeight(size) };
        var status = header with { Y = names.Y + names.Height, Height = SecondaryHeight(size) };
        positions["NamePanel"] = header;
        positions["NameText"] = names;
        positions["HealthText"] = positions["StatusPanel"] = status;
    }

    static UiRect Inset(UiRect r, float n) => new(r.X + n, r.Y + n, r.Width - 2 * n, r.Height - 2 * n);

    static void Tabs(object __instance, List<UiControl> __result, UiRect? __state, UiBindings b)
    {
        RestoreIdentityBackdrop(__result, b);
        if (__state is not { } dock)
        {
            if (b.Positions.ContainsKey("MedicalPanel_Front") && b.Positions.ContainsKey("InformationPanel") &&
                b.Positions.TryGetValue("NamePanel", out var header))
            {
                float bodyTop = header.Y + header.Height;
                for (int i = 0; i < __result.Count; i++)
                {
                    var control = __result[i];
                    if (control.Name == "InformationPanel")
                        __result[i] = control with { Skin = "NUE_PanelBackground", Bounds = control.Bounds with {
                            Y = bodyTop, Height = Math.Max(0, control.Bounds.Y + control.Bounds.Height - bodyTop) } };
                    else if (control.Name is "StatsPanel" or "ExtendedStatsPanel")
                        __result[i] = control with { Skin = "PanelEmpty", Pickable = false };
                }
                ArrangeStatus(__instance, __result);
            }
            return;
        }
        float unit = dock.Height / 229f;
        if (showStats)
        {
            var lower = Inset(
#if NUE_UNIFIED
                dock,
#else
                dock with { Y = dock.Y + dock.Height / 2, Height = dock.Height / 2 },
#endif
                3 * unit);
            __result.Add(new("ExtendedStatsText", "Widget", lower, "", "", "PanelEmpty", true, Empty, default,
                Pickable: false, Clip: lower));
        }

        string statsLabel = "STATS", healthLabel = "HEALTH";
#if NUE_UNIFIED
        statsLabel = Nue.SearchCompare.NueText.Get(statsLabel);
        healthLabel = Nue.SearchCompare.NueText.Get(healthLabel);
#endif
        float gap = 2 * unit, width = 30 * unit;
        int statsCells = statsLabel.Length + 1, healthCells = healthLabel.Length + 1;
        float cell = (dock.Height - gap) / (statsCells + healthCells);
        var stats = new UiRect(dock.X + dock.Width, dock.Y, width, cell * statsCells);
        var health = stats with { Y = stats.Y + stats.Height + gap, Height = cell * healthCells };
        ArrangeStatus(__instance, __result);
        var inactiveTab = new List<UiControl>(showStats ? healthCells : statsCells);
        float overlap = 7 * b.TemplateScale;
        var motion = TabMotions.GetValue(__instance, static _ => new TabMotion());
        motion.Update(showStats, showDetails);
        float recess = width * .20f;
        stats = stats with { X = stats.X - recess * (1 - motion.Stats) };
        health = health with { X = health.X - recess * motion.Stats };
        var details = new UiRect(dock.X + dock.Width - recess * (1 - motion.Details),
            dock.Y - width - gap, width, width);
        var detailsTab = showDetails ? __result : new List<UiControl>(2);
        AddTabButton(detailsTab, details, "NueHudDetailsToggle", "details", overlap, showDetails);
        AddIcon(detailsTab, "NueHudDetailsIcon", Inset(details, width * .26f), showDetails ? "down" : "up");
        if (!showDetails)
        {
            int headerIndex = __result.FindIndex(control => control.Name == IdentityBackdrop);
            __result.InsertRange(Math.Max(0, headerIndex), detailsTab);
        }
        if (showStats)
        {
            AddTab(inactiveTab, health, HealthTab, healthLabel, "health", cell, overlap, false);
            AddTab(__result, stats, StatsTab, statsLabel, "stats", cell, overlap, true);
        }
        else
        {
            AddTab(inactiveTab, stats, StatsTab, statsLabel, "stats", cell, overlap, false);
            AddTab(__result, health, HealthTab, healthLabel, "health", cell, overlap, true);
        }
        string panelName = showStats ? "StatsPanel" : "NUE_HealthBackdrop";
        int panelIndex = __result.FindIndex(control => control.Name == panelName);
        __result.InsertRange(panelIndex >= 0 ? panelIndex : 0, inactiveTab);
    }

    static void RestoreIdentityBackdrop(List<UiControl> controls, UiBindings bindings)
    {
        if (!bindings.Positions.TryGetValue("NamePanel", out var header)) return;
        int first = controls.FindIndex(control => control.Name is "NamePanel" or "NameText" or "StatusPanel" or "HealthText");
        if (first < 0) return;

        int namePanel = controls.FindIndex(control => control.Name == "NamePanel");
        if (namePanel >= 0)
            controls[namePanel] = controls[namePanel] with { Skin = "PanelEmpty", Pickable = false };

        controls.Insert(first, new(IdentityBackdrop, "Widget", header, "", "", "", true, Empty,
            new(.12f, .10f, .085f, 1), Pickable: false, Clip: header));
        controls.Insert(first + 1, new(IdentityBackdrop + "Skin", "Widget", header, "", "", "NUE_PanelBackground",
            true, Empty, default, Pickable: false, Clip: header));
    }

    static void ArrangeStatus(object player, List<UiControl> controls)
    {
        int statusPanelIndex = controls.FindIndex(c => c.Name == "StatusPanel");
        if (statusPanelIndex >= 0)
            controls[statusPanelIndex] = controls[statusPanelIndex] with { Skin = "PanelEmpty", Pickable = false };
        int statusIndex = controls.FindIndex(c => c.Name == "HealthText" && c.Caption.Length > 0);
        if (statusIndex >= 0)
        {
            float size = (float)StandardPixels.GetValue(player)!;
            var row = controls[statusIndex].Bounds;
            controls[statusIndex] = HeaderText(player, controls[statusIndex], row, size, 1.2f);
        }
    }

    static string Pixels(float size) => Math.Max(1, (int)MathF.Round(size)).ToString(CultureInfo.InvariantCulture);

    static void AddIcon(List<UiControl> controls, string name, UiRect bounds, string icon) =>
        controls.Add(new(name, "Widget", bounds, "", "", "NUE_Icon_" + icon, true, Empty, default, Pickable: false));

    static void ArrangeNameLines(object __instance, List<UiControl> controls, string panel, float? fontPixels)
    {
        if (panel != "NameText" || controls.Find(c => c.Name == panel) is not { } host) return;
        var area = host.Bounds;
        float size = fontPixels ?? area.Height / 5;
        float first = NameHeight(size);
        if (area.Height + 1 < first + SecondaryHeight(size)) return;
        Arrange("label", area with { Height = first }, 1.5f);
        Arrange("value", area with { Y = area.Y + first, Height = area.Height - first }, 1.2f);

        void Arrange(string side, UiRect row, float multiplier)
        {
            int index = controls.FindLastIndex(c => c.Name == $"NameText-{side}-0");
            if (index < 0 || string.IsNullOrEmpty(controls[index].Caption)) return;
            var text = controls[index];
            controls[index] = HeaderText(__instance, text, row, size, multiplier);
        }
    }

    static UiControl HeaderText(object player, UiControl text, UiRect row, float size, float multiplier)
    {
        float margin = size * .55f;
        var bounds = row with { X = row.X + margin, Width = Math.Max(1, row.Width - 2 * margin) };
        const string font = "Kenshi_StandardFont_Medium";
        float pixels = size * multiplier;
        if (Painter.GetValue(player) is Meitou.Game.Rendering.Ui.UiPainter painter)
        {
            int height = (int)Height.GetValue(player)!;
            float width = painter.MeasureText(font, text.Caption, height, 0, pixels).Width;
            if (width > bounds.Width) pixels *= bounds.Width / width;
        }
        var face = new Dictionary<string, string>(text.Properties)
        {
            ["FontName"] = font,
            ["TextAlign"] = "Center VCenter",
            ["FontPixels"] = Pixels(pixels)
        };
        return text with { Bounds = bounds, Properties = face, Clip = bounds };
    }

    static void AddTab(List<UiControl> controls, UiRect rect, string name, string label, string action,
        float cell, float overlap, bool selected)
    {
        var face = new Dictionary<string, string> { ["TextAlign"] = "Center", ["FontName"] = "Kenshi_PaintedTextFont_Medium",
            ["FontPixels"] = Math.Max(1, (int)(Math.Min(cell, rect.Width) * .85f)).ToString(CultureInfo.InvariantCulture) };
        AddTabButton(controls, rect, name, action, overlap, selected);
        float y = rect.Y + cell / 2;
        for (int i = 0; i < label.Length; i++)
        {
            var line = rect with { Y = y + i * cell, Height = cell };
            controls.Add(new(name + i, "TextBox", line, label[i].ToString(), "", "", true, face, default,
                TextColour: selected ? new(.96f, .91f, .84f, 1) : new(.76f, .69f, .60f, 1), Pickable: false));
        }
    }

    static void AddTabButton(List<UiControl> controls, UiRect rect, string name, string action, float overlap, bool selected)
    {
        var skin = selected ? new Dictionary<string, string> { ["Checked"] = "true" } : Empty;
        // Overlap the panel rim so draw order controls which edge appears in front.
        var tab = rect with { X = rect.X - overlap, Width = rect.Width + overlap };
        controls.Add(new(name, "Button", tab, "", "nue.hud-tabs:" + action, "NUE_HudTab",
            true, skin, default, Pickable: true));
    }

    // Ask the native HUD to populate its extended rows, including equipment modifiers and tooltips.
    static void Expand(object __instance, List<UiControl> controls, out bool? __state)
    {
        __state = null;
        if (!controls.Any(c => c.Name == StatsTab) || !showStats) return;
        var player = Owner.GetValue(__instance);
        __state = (bool)Expanded.GetValue(player)!;
        Expanded.SetValue(player, true);
    }

    static void Restore(object __instance, bool? __state)
    {
        if (__state.HasValue) Expanded.SetValue(Owner.GetValue(__instance), __state.Value);
    }

#if NUE_UNIFIED
    static void MergeStats(object __instance, List<UiControl> controls)
    {
        if (!showStats || !controls.Any(c => c.Name == StatsTab) ||
            controls.Find(c => c.Name == "StatsText") is not { } panel) return;
        var player = Owner.GetValue(__instance)!;
        Nue.Unified.HudStatsRows.Arrange(controls, panel.Bounds, player,
            Painter.GetValue(player) as Meitou.Game.Rendering.Ui.UiPainter, (int)Height.GetValue(player)!);
    }
#endif

    static void FitRows(object __instance, List<UiControl> controls, string panel, object lines, ref float rowHeight,
        ref float? fontPixels, ref float? valuePixels)
    {
        if (panel is not ("StatsText" or "ExtendedStatsText" or "StateText") || lines is not ICollection { Count: > 0 } rows
            || !controls.Any(c => c.Name == StatsTab) || controls.FirstOrDefault(c => c.Name == panel) is not { } host)
            return;
        rowHeight = Math.Min(rowHeight, host.Bounds.Height / rows.Count);
        float cap = Math.Max(8, rowHeight * .85f);
        if (panel is "StatsText" or "ExtendedStatsText")
        {
            float size = Math.Min((float)StandardPixels.GetValue(__instance)!, cap);
            fontPixels = valuePixels = size;
            return;
        }
        fontPixels = Math.Min(fontPixels ?? cap, cap);
        valuePixels = Math.Min(valuePixels ?? cap, cap);
    }
}
