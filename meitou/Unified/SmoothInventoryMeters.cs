using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal static class SmoothInventoryMeters
{
    internal const string OwnerProperty = "NueMeterOwner";
    private const string AvatarPrefix = "NueAvatarHealth";
    private const string TargetProperty = "NueMeterTarget";
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly ConditionalWeakTable<object, MeterSet> Players = new();
    private static readonly Dictionary<string, string> Empty = [];
    private static FieldInfo medicalRows = null!;

    private sealed class MeterSet
    {
        public readonly Dictionary<(string Owner, string Name), Meter> Meters = [];
        public double NextCleanup;
    }

    private sealed class Meter(float value, double now)
    {
        public float Display = value, Target = value, Trail = value, FullWidth;
        public double Updated = now, LossTime = double.NegativeInfinity;
        public double TrendAt = double.NegativeInfinity;
        public float Trend;
    }

    internal static void Install(ModContext context)
    {
        var game = typeof(IMod).Assembly;
        var hud = game.GetType("Meitou.Game.Ui.HudPanels", true)!;
        var town = game.GetType("Meitou.Game.Ui.TownPanel", true)!;
        var player = game.GetType("Meitou.Game.PlayerInterface", true)!;
        medicalRows = AccessTools.Field(hud, "_medicalRows");
        context.Harmony.Patch(AccessTools.Method(hud, "BindMedicalBars"),
            postfix: new HarmonyMethod(typeof(SmoothInventoryMeters), nameof(MarkHealthMeters)));
        context.Harmony.Patch(AccessTools.Method(town, "BindTownScreen"),
            postfix: new HarmonyMethod(typeof(SmoothInventoryMeters), nameof(MarkTownMeters)));
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(SmoothInventoryMeters), nameof(Animate)));
    }

    private static void MarkHealthMeters(object __instance, UiBindings b, CharacterSnapshot? lead)
    {
        if (lead is null) return;
        var rows = medicalRows.GetValue(__instance) as IDictionary;
        foreach (string name in b.Progress.Keys)
        {
            if (ParentName(name) is not string row || !row.StartsWith("LifeBar", StringComparison.Ordinal)) continue;
            string part = rows?[row] is ITuple { Length: > 0 } details && details[0] is string label ? label : row;
            Mark(b, name, $"hud:{lead.Id}:{part}");
        }
    }

    private static void MarkTownMeters(UiBindings b)
    {
        string owner = "town:" + b.Text.GetValueOrDefault("OutpostNameEditBox");
        Mark(b, "PowerProgressBar", owner);
        Mark(b, "BatteryProgressBar", owner);
    }

    private static void Mark(UiBindings b, string name, string owner)
    {
        if (!b.Progress.TryGetValue(name, out float target)) return;
        var properties = new Dictionary<string, string>(b.Properties.GetValueOrDefault(name) ?? Empty)
            { [OwnerProperty] = owner, [TargetProperty] = Math.Clamp(target, 0, 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        b.Properties[name] = properties;
    }

    private static string? ParentName(string name)
    {
        if (name is "PowerProgressBar@track" or "BatteryProgressBar@track")
            return name[..^"@track".Length];
        if (name.StartsWith(AvatarPrefix, StringComparison.Ordinal) && name.EndsWith("Fill", StringComparison.Ordinal))
            return name[..^"Fill".Length];
        if (!name.StartsWith("LifeBar", StringComparison.Ordinal)) return null;
        int end = "LifeBar".Length;
        while (end < name.Length && char.IsAsciiDigit(name[end])) end++;
        return name[end..] is "Green" or "Yellow" or "Red" or "White" or "Robot" ? name[..end] : null;
    }

    private static void Animate(object __instance, List<UiControl> controls)
    {
        double now = Clock.Elapsed.TotalSeconds;
        var set = Players.GetValue(__instance, static _ => new MeterSet());
        var trends = new Dictionary<string, float>(StringComparer.Ordinal);
        if (now >= set.NextCleanup)
        {
            foreach (var key in set.Meters.Where(entry => now - entry.Value.Updated > 1).Select(entry => entry.Key).ToArray())
                set.Meters.Remove(key);
            set.NextCleanup = now + 1;
        }

        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var fill = controls[i];
            if (ParentName(fill.Name) is not {} parentName) continue;
            var parent = controls.FindLast(c => c.Name == parentName && c.Bounds.Intersect(fill.Bounds).Height > 0);
            bool health = parentName.StartsWith("LifeBar", StringComparison.Ordinal) ||
                parentName.StartsWith(AvatarPrefix, StringComparison.Ordinal);
            var properties = fill.Properties.ContainsKey(OwnerProperty) ? fill.Properties : parent?.Properties;
            string? owner = properties?.GetValueOrDefault(OwnerProperty);
            if (owner is null && !health) continue;
            owner ??= "hud:" + parentName;
            var key = (owner, fill.Name);
            set.Meters.TryGetValue(key, out var meter);
            float fraction = float.TryParse(properties?.GetValueOrDefault(TargetProperty),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float raw) ? raw : 0;
            // Health row containers can be omitted by the stock presenter. Their bound
            // progress still gives us the unfilled width from the rendered fill.
            float fullWidth = parent?.Bounds.Width ?? (fraction > 0 ? fill.Bounds.Width / fraction : meter?.FullWidth ?? fill.Bounds.Width);
            float target = fraction > 0 && fullWidth > 0 ? fullWidth * fraction : fill.Bounds.Width;
            if (meter is null || now - meter.Updated > .75 ||
                meter.FullWidth > 0 && Math.Abs(fullWidth - meter.FullWidth) > Math.Max(4, meter.FullWidth * .10f))
            {
                set.Meters[key] = new(target, now) { FullWidth = fullWidth };
                continue;
            }

            meter.FullWidth = fullWidth;
            float delta = (float)(now - meter.Updated);
            meter.Updated = now;
            if (health && parentName.StartsWith("LifeBar", StringComparison.Ordinal) &&
                (fill.Name == parentName + "Green" || fill.Name == parentName + "Robot") && fullWidth > 0)
            {
                float change = (target - meter.Target) / fullWidth;
                if (Math.Abs(change) > .0001f)
                {
                    meter.Trend = MathF.CopySign(Math.Max(Math.Abs(change),
                        Math.Sign(change) == Math.Sign(meter.Trend) && now - meter.TrendAt < 1
                            ? Math.Abs(meter.Trend) * .85f : 0), change);
                    meter.TrendAt = now;
                }
                if (now - meter.TrendAt < 1.5)
                    trends[parentName] = meter.Trend;
            }
            if (meter.Target - target >= Math.Max(2, fullWidth * (health ? .025f : .12f)))
            {
                meter.Trail = Math.Max(meter.Trail, Math.Max(meter.Display, meter.Target));
                meter.LossTime = now;
            }
            meter.Target = target;
            meter.Display += (target - meter.Display) * (1 - MathF.Exp(-delta * (health ? 18 : 13)));
            if (Math.Abs(target - meter.Display) < .25f) meter.Display = target;
            var bounds = fill.Bounds with { Width = meter.Display };
            var clip = parent?.Clip ?? fill.Clip ?? (fill.Bounds with { Width = Math.Max(fullWidth, meter.Trail) });
            controls[i] = fill with { Bounds = bounds, Clip = clip };

            float age = (float)(now - meter.LossTime);
            float drain = health ? Math.Clamp((age - .24f) / .42f, 0, 1) : 0;
            float end = meter.Trail + (target - meter.Trail) * (drain * drain * (3 - 2 * drain));
            float fade = health ? 1 - drain * .55f : Math.Clamp((.48f - age) / .38f, 0, 1);
            if (drain >= 1) fade = 0;
            if (fade <= 0) meter.Trail = meter.Display;
            else if (end > meter.Display + .25f &&
                (fill.Name.EndsWith("Green", StringComparison.Ordinal) || fill.Name.EndsWith("Robot", StringComparison.Ordinal) ||
                 fill.Name.StartsWith(AvatarPrefix, StringComparison.Ordinal) || fill.Name.EndsWith("@track", StringComparison.Ordinal)))
            {
                var trail = new UiRect(bounds.X + bounds.Width, bounds.Y, end - meter.Display, bounds.Height);
                var trailClip = trail.Intersect(clip);
                var tint = health ? Vector3.Lerp(new(1, .34f, .24f), new(1, .97f, .86f),
                    Math.Clamp(1 - age / .20f, 0, 1)) : new Vector3(1, .64f, .34f);
                if (trailClip.Width > 0 && trailClip.Height > 0)
                    controls.Insert(i + 1, new(fill.Name + "-loss", "Widget", trail, "", "", "", true,
                        Empty, new Vector4(tint, fade * (health ? .94f : .60f)), Pickable: false, Clip: trailClip));
            }
        }
        AnimateArrows(controls, trends, now);
    }

    private static void AnimateArrows(List<UiControl> controls, Dictionary<string, float> trends, double now)
    {
        const string suffix = "-arrows";
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var arrow = controls[i];
            if (!arrow.Name.StartsWith("LifeBar", StringComparison.Ordinal) ||
                !arrow.Name.EndsWith(suffix, StringComparison.Ordinal)) continue;
            string caption = arrow.Caption.Trim();
            if (caption.Length == 0 || caption[0] is not ('<' or '>')) continue;
            char direction = caption[0];
            int nativeCount = caption.Count(c => c == direction);
            float magnitude = Math.Abs(trends.GetValueOrDefault(arrow.Name[..^suffix.Length]));
            int extra = Math.Clamp(Math.Max(nativeCount - 1, (int)(magnitude * 100)), 0, 4);
            if (caption.Contains('!')) extra = Math.Max(3, extra);
            int count = 3 + extra;
            float step = .12f - .015f * extra;
            float light = .26f - .023f * extra;
            float pause = 1.40f - .28f * extra;
            float phase = (float)(now % ((count - 1) * step + light + pause));
            var area = arrow.Bounds;
            var clip = area.Intersect(arrow.Clip ?? area);
            float stride = Math.Min(area.Height * .45f, area.Width * .28f / count);
            if (stride <= 0 || clip.Width <= 0 || clip.Height <= 0) continue;
            controls.RemoveAt(i);
            int insertion = i;
            for (int order = 0; order < count; order++)
            {
                float t = (phase - order * step) / light;
                if (t < 0 || t >= 1) continue;
                int slot = direction == '<' ? count - 1 - order : order;
                float alpha = Math.Min(1, t * 8 + .25f) * (1 - t);
                var properties = new Dictionary<string, string>(arrow.Properties)
                {
                    ["TextAlign"] = "Center VCenter",
                    ["FontPixels"] = Math.Max(1, (int)MathF.Round(Math.Min(area.Height * .9f, stride * 1.7f)))
                        .ToString(CultureInfo.InvariantCulture),
                    ["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture)
                };
                var bounds = new UiRect(area.X + area.Width - (count - slot) * stride, area.Y, stride, area.Height);
                controls.Insert(insertion++, arrow with { Name = $"{arrow.Name}-{order}", Caption = direction.ToString(),
                    Bounds = bounds, Clip = clip, Properties = properties, Pickable = false });
            }
        }
    }
}
