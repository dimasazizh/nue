using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class CharacterWindowReveal
{
    private static readonly ConditionalWeakTable<MyGuiScreenHost, Dictionary<string, RevealTiming>> Opened = new();
    private static FieldInfo screens = null!;

    private sealed class RevealTiming(long opened)
    {
        public readonly long Opened = opened;
        public long? AvatarStarted;
    }

    internal static void Install(ModContext context)
    {
        var player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        screens = AccessTools.Field(player, "FaithfulScreens");
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            prefix: new HarmonyMethod(typeof(CharacterWindowReveal), nameof(Reveal)) { priority = Priority.First });
        context.Harmony.Patch(AccessTools.Method(typeof(MyGuiScreenHost), "Close", [typeof(string)]),
            postfix: new HarmonyMethod(typeof(CharacterWindowReveal), nameof(Closed)));
    }

    private static void Closed(MyGuiScreenHost __instance, string __0)
    {
        if (Opened.TryGetValue(__instance, out var opened)) opened.Remove(__0);
    }

    private static bool HasReveal(string id) =>
        id is "stats" or "inventory" or "loot" or "bag" or "loot-bag" or "limbs" ||
        id.StartsWith("inventory-pin-", StringComparison.Ordinal) || id.StartsWith("bag-pin-", StringComparison.Ordinal);

    private static void Reveal(object __instance, List<UiControl> controls)
    {
        if (screens.GetValue(__instance) is not MyGuiScreenHost host || host.LastFrame.Count == 0) return;
        var opened = Opened.GetOrCreateValue(host);
        long now = Stopwatch.GetTimestamp();
        foreach (var frame in host.LastFrame)
        {
            if (!HasReveal(frame.Id) || !host.IsOpen(frame.Id)) continue;
            if (!opened.TryGetValue(frame.Id, out var timing))
                opened[frame.Id] = timing = new(now);

            if (frame.Controls.FirstOrDefault(c => c.Name == "NueAvatar") is {} avatar)
            {
                timing.AvatarStarted ??= now;
                float avatarTime = (float)Stopwatch.GetElapsedTime(timing.AvatarStarted.Value, now).TotalSeconds;
                const float mosaicDuration = .54f;
                if (avatarTime < mosaicDuration)
                    RevealAvatar(controls, avatar, avatarTime / mosaicDuration);
            }

            float elapsed = (float)Stopwatch.GetElapsedTime(timing.Opened, now).TotalSeconds;
            if (elapsed >= .43f || frame.Controls.FirstOrDefault(c => c.Type == "Window") is not {} root) continue;

            float panelTime = Math.Clamp(elapsed / .24f, 0, 1);
            float panelAlpha = panelTime * panelTime * (3 - 2 * panelTime);
            float lift = Math.Min(18, root.Bounds.Height * .10f) * (1 - panelAlpha);
            var keys = frame.Controls.Select(Key).ToHashSet();
            for (int i = 0; i < controls.Count; i++)
            {
                var control = controls[i];
                if (control.Name == "NueAvatar" || !keys.Contains(Key(control))) continue;
                bool backdrop = control.Type == "Window" ||
                    control.Skin.EndsWith("WindowSkin", StringComparison.Ordinal) ||
                    control.Skin.EndsWith("WindowHeaderSkin", StringComparison.Ordinal);
                float row = root.Bounds.Height > 0
                    ? Math.Clamp((control.Bounds.Y - root.Bounds.Y) / root.Bounds.Height, 0, 1) : 0;
                float delay = .045f + MathF.Floor(row * 8) * .022f;
                float alpha = backdrop ? panelAlpha : Math.Clamp((elapsed - delay) / .2f, 0, 1);
                if (alpha >= 1) continue;
                var properties = new Dictionary<string, string>(control.Properties);
                if (properties.TryGetValue("Alpha", out var original) &&
                    float.TryParse(original, NumberStyles.Float, CultureInfo.InvariantCulture, out var opacity))
                    alpha *= opacity;
                properties["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture);
                var bounds = backdrop ? control.Bounds with { Y = control.Bounds.Y + lift } : control.Bounds;
                controls[i] = control with { Bounds = bounds, Clip = control.Clip ?? control.Bounds, Properties = properties };
            }
        }
    }

    private static (string Name, string Type, UiRect Bounds) Key(UiControl control) =>
        (control.Name, control.Type, control.Bounds);

    private static void RevealAvatar(List<UiControl> controls, UiControl avatar, float progress)
    {
        int index = controls.FindIndex(c => c.Name == avatar.Name && c.Bounds == avatar.Bounds && c.Type == avatar.Type);
        if (index < 0) return;
        avatar = controls[index];
        var area = avatar.Bounds;
        var clip = area.Intersect(avatar.Clip ?? area);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        float side = Math.Clamp(MathF.Round(area.Width / 30), 6, 24);
        int columns = (int)MathF.Ceiling(area.Width / side);
        int rows = (int)MathF.Ceiling(area.Height / side);
        // Keep the hit target while the visible texture is drawn in clipped runs.
        controls[index++] = avatar with { Type = "Widget", Properties = new Dictionary<string, string>() };
        var revealed = new List<UiControl>();
        for (int y = 0; y < rows; y++)
        {
            int first = -1;
            for (int x = 0; x <= columns; x++)
            {
                if (x < columns && progress >= MosaicTime(x, y, rows))
                {
                    if (first < 0) first = x;
                    continue;
                }
                if (first < 0) continue;
                var run = new UiRect(area.X + first * side, area.Y + y * side, (x - first) * side, side).Intersect(clip);
                if (run.Width > 0 && run.Height > 0)
                    revealed.Add(avatar with { Name = $"NueAvatarMosaic-{y}-{first}", Clip = run, Pickable = false });
                first = -1;
            }
        }
        controls.InsertRange(index, revealed);
    }

    private static float MosaicTime(int x, int y, int rows)
    {
        // Neighboring squares reveal in loose clusters, with a little delay inside each cluster.
        float cluster = TileNoise(x / 3, y / 3, 0xa53c91u);
        float tile = TileNoise(x, y, 0xc264afu);
        return .08f + .45f * cluster + .20f * tile + .22f * y / Math.Max(1, rows - 1);
    }

    private static float TileNoise(int x, int y, uint seed)
    {
        uint bits = unchecked((uint)x * 0x9e3779b9u ^ (uint)y * 0x85ebca6bu ^ seed);
        bits = unchecked((bits ^ (bits >> 16)) * 0x7feb352du);
        return (bits & 0xffff) / 65535f;
    }
}
