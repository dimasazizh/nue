using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal static class SquadPortraitPulse
{
    private const int Frames = 24;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly Vector2[] Beat =
    [
        new(0, .5f), new(.20f, .5f), new(.27f, .39f), new(.34f, .5f),
        new(.41f, .5f), new(.46f, .62f), new(.53f, .03f), new(.60f, .97f),
        new(.67f, .5f), new(.74f, .5f), new(.81f, .37f), new(.90f, .5f), new(1, .5f)
    ];

    private sealed class Ink(bool critical, int frame) : Dictionary<string, string>
    {
        public readonly bool Critical = critical;
        public readonly int Frame = frame;
    }

    private static readonly Ink[][] InkFrames =
        [Enumerable.Range(0, 36).Select(frame => new Ink(false, frame)).ToArray(),
         Enumerable.Range(0, 36).Select(frame => new Ink(true, frame)).ToArray()];
    private static MethodInfo getPortraitBar = null!, memberOfCell = null!, flush = null!;
    private static FieldInfo overlayField = null!;

    internal static void Install(ModContext context)
    {
        var game = typeof(IMod).Assembly;
        var player = game.GetType("Meitou.Game.PlayerInterface", true)!;
        var portraitBar = game.GetType("Meitou.Game.Ui.PortraitBar", true)!;
        getPortraitBar = AccessTools.PropertyGetter(player, "PortraitBar");
        memberOfCell = AccessTools.Method(portraitBar, "MemberOfCell", [typeof(UiControl)]);
        overlayField = AccessTools.Field(typeof(UiPainter), "_overlay");
        var paint = AccessTools.Method(typeof(UiPainter), "PaintControl");
        var pass = paint.GetParameters()[6].ParameterType;
        flush = AccessTools.Method(typeof(DebugOverlay), "Flush", [typeof(int), typeof(int), typeof(UiRect?), pass]);
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(SquadPortraitPulse), nameof(AddStrips)));
        context.Harmony.Patch(paint, prefix: new HarmonyMethod(typeof(SquadPortraitPulse), nameof(PaintStrip)));
    }

    private static void AddStrips(object __instance, List<UiControl> controls, bool hud)
    {
        if (!hud || getPortraitBar.Invoke(__instance, null) is not {} bar) return;
        double seconds = Clock.Elapsed.TotalSeconds;
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var cell = controls[i];
            const string memberPrefix = "member-";
            if (cell.Action != "meitou:member" || !cell.Name.StartsWith(memberPrefix, StringComparison.Ordinal)) continue;
            string portraitName = "portrait-" + cell.Name[memberPrefix.Length..];
            var portrait = controls.Find(c => c.Name == portraitName);
            if (portrait is null || memberOfCell.Invoke(bar, [portrait]) is not CharacterSnapshot { Body: {} body } member ||
                body.Dead || !(member.Down || body.Unconscious)) continue;

            bool critical = body.BeingEaten || (body.Blood <= 0 && member.Hud is { BleedRate: > 0 });
            double period = critical ? 1.40 : 2.30;
            double elapsed = seconds % period;
            int frame = (int)(elapsed / (critical ? .66 : .88) * Frames);
            var frames = InkFrames[critical ? 1 : 0];
            if (frame >= frames.Length) continue;

            var face = portrait.Bounds;
            float inset = Math.Max(2, face.Width * .07f);
            var strip = new UiRect(face.X + inset, face.Y + face.Height * .25f,
                face.Width - 2 * inset, face.Height * .5f);
            var clip = strip.Intersect(portrait.Clip ?? face).Intersect(cell.Clip ?? cell.Bounds);
            if (clip.Width <= 0 || clip.Height <= 0) continue;
            controls.Insert(i + 1, new($"nue-ecg-{portraitName}-{critical}-{frame}", "Widget", strip, "", "", "", true,
                frames[frame], default, Pickable: false, Clip: clip));
        }
    }

    private static bool PaintStrip(UiPainter __instance, UiControl c, int width, int height, object? pass)
    {
        if (c.Properties is not Ink ink) return true;
        if (overlayField.GetValue(__instance) is not DebugOverlay overlay || c.Clip is not {} clip) return false;
        clip = clip.Intersect(new(0, 0, width, height));
        if (clip.Width <= 0 || clip.Height <= 0) return false;

        var strip = c.Bounds;
        float phase = (float)ink.Frame / Frames;
        float front = Math.Min(phase, 1);
        var colour = ink.Critical ? new Vector3(1, .24f, .30f) : new Vector3(.24f, .72f, 1);
        const float dotSpacing = 4;
        float distanceToDot = 0;
        for (int i = 1; i < Beat.Length; i++)
        {
            var a = Beat[i - 1];
            var b = Beat[i];
            float start = Math.Max(a.X, phase - .48f);
            float end = Math.Min(b.X, front);
            if (end <= start) continue;
            float opacity = Math.Clamp(1 - (phase - (start + end) / 2) / .48f, 0, 1);
            var from = Point(a, b, start);
            var to = Point(a, b, end);
            overlay.Line(from.X, from.Y, to.X, to.Y, 1, new(colour, opacity * .38f));

            float length = Vector2.Distance(from, to);
            if (length <= 0) continue;
            for (; distanceToDot <= length; distanceToDot += dotSpacing)
            {
                float fraction = distanceToDot / length;
                float dotAge = phase - (start + (end - start) * fraction);
                float dotOpacity = Math.Clamp(1 - dotAge / .48f, 0, 1);
                var dot = Vector2.Lerp(from, to, fraction);
                DrawDot(dot, 3.6f, colour, dotOpacity * .3f);
                DrawDot(dot, 2.1f, Vector3.Lerp(colour, Vector3.One, .30f), dotOpacity);
            }
            distanceToDot -= length;
        }
        if (phase < 1)
        {
            int next = 1;
            while (Beat[next].X < front) next++;
            var point = Point(Beat[next - 1], Beat[next], front);
            DrawDot(point, 6.5f, colour, .27f);
            DrawDot(point, 4.4f, colour, .8f);
            DrawDot(point, 2.6f, Vector3.Lerp(colour, Vector3.One, .80f), 1);
        }
        flush.Invoke(overlay, [width, height, clip, pass]);
        return false;

        Vector2 Point(Vector2 a, Vector2 b, float x) =>
            new(strip.X + x * strip.Width, strip.Y + (a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X)) * strip.Height);

        void DrawDot(Vector2 point, float size, Vector3 rgb, float alpha) =>
            overlay.Line(point.X - .5f, point.Y, point.X + .5f, point.Y, size, new(rgb, alpha));
    }
}
