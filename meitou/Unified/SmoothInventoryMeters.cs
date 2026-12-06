using System.Collections;
using System.Diagnostics;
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
        public float Display = value, Target = value, Trail = value;
        public double Updated = now, LossTime = double.NegativeInfinity;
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
        if (lead is null || medicalRows.GetValue(__instance) is not IDictionary rows) return;
        foreach (string name in b.Progress.Keys)
        {
            if (ParentName(name) is not string row || !row.StartsWith("LifeBar", StringComparison.Ordinal) ||
                rows[row] is not ITuple details || details[0] is not string part) continue;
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
        if (!b.Progress.ContainsKey(name)) return;
        var properties = new Dictionary<string, string>(b.Properties.GetValueOrDefault(name) ?? Empty)
            { [OwnerProperty] = owner };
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
            int parentIndex = controls.FindLastIndex(i, i + 1, c => c.Name == parentName);
            if (parentIndex < 0) continue;
            var parent = controls[parentIndex];
            if (parent.Bounds.Width <= 0) continue;
            string? owner = fill.Properties.GetValueOrDefault(OwnerProperty) ?? parent.Properties.GetValueOrDefault(OwnerProperty);
            if (owner is null) continue;
            var key = (owner, fill.Name);
            float target = Math.Clamp(fill.Bounds.Width / parent.Bounds.Width, 0, 1);
            if (!set.Meters.TryGetValue(key, out var meter) || now - meter.Updated > .35)
            {
                set.Meters[key] = new(target, now);
                continue;
            }

            float delta = (float)(now - meter.Updated);
            meter.Updated = now;
            if (meter.Target - target >= .12f)
            {
                meter.Trail = Math.Max(meter.Trail, Math.Max(meter.Display, meter.Target));
                meter.LossTime = now;
            }
            meter.Target = target;
            meter.Display += (target - meter.Display) * (1 - MathF.Exp(-delta * 13));
            if (Math.Abs(target - meter.Display) * parent.Bounds.Width < .25f) meter.Display = target;
            var bounds = fill.Bounds with { Width = parent.Bounds.Width * meter.Display };
            controls[i] = fill with { Bounds = bounds, Clip = bounds.Intersect(parent.Clip ?? parent.Bounds) };

            float fade = (float)Math.Clamp((.48 - (now - meter.LossTime)) / .38, 0, 1);
            if (fade <= 0) meter.Trail = meter.Display;
            else if (meter.Trail > meter.Display &&
                (fill.Name.EndsWith("Green", StringComparison.Ordinal) || fill.Name.EndsWith("Robot", StringComparison.Ordinal) ||
                 fill.Name.StartsWith(AvatarPrefix, StringComparison.Ordinal) || fill.Name.EndsWith("@track", StringComparison.Ordinal)))
            {
                var trail = new UiRect(bounds.X + bounds.Width, bounds.Y,
                    parent.Bounds.Width * (meter.Trail - meter.Display), bounds.Height);
                var clip = trail.Intersect(parent.Clip ?? parent.Bounds).Intersect(parent.Bounds);
                if (clip.Width > 0 && clip.Height > 0)
                    controls.Insert(i + 1, new(fill.Name + "-loss", "Widget", trail, "", "", "", true,
                        Empty, new Vector4(1, .64f, .34f, fade * .60f), Pickable: false, Clip: clip));
            }
        }
    }
}
