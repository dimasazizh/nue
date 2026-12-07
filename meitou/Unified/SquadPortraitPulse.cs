using System.Diagnostics;
using System.Globalization;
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
    private static string biteTexture = "";

    internal static void Install(ModContext context)
    {
        const string atlas = "nue_portrait_bite.png";
        biteTexture = UiPainter.IconTexture(UiThemes.Asset(atlas, Path.Combine(context.Folder, "gui", "gfx", "Skimsands", atlas)));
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
        HashSet<string>? replacedEatenIcons = null;
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var cell = controls[i];
            const string memberPrefix = "member-";
            if (cell.Action != "meitou:member" || !cell.Name.StartsWith(memberPrefix, StringComparison.Ordinal)) continue;
            string portraitName = "portrait-" + cell.Name[memberPrefix.Length..];
            var portrait = controls.Find(c => c.Name == portraitName);
            if (portrait is null || memberOfCell.Invoke(bar, [portrait]) is not CharacterSnapshot { Body: {} body } member ||
                body.Dead) continue;
            if (body.BeingEaten)
            {
                if (AddBite(controls, i + 1, portrait, cell, seconds))
                    (replacedEatenIcons ??= []).Add("portrait-front-overlay-" + cell.Name[memberPrefix.Length..]);
                continue;
            }

            string? status = InventoryAvatar.AvatarMod.AvatarHealthStatus(member)?.Item1;
            bool critical = string.Equals(status, "Critical", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "Dying", StringComparison.OrdinalIgnoreCase) ||
                (body.Blood <= 0 && member.Hud is { BleedRate: > 0 });
            if (!critical && member.Asleep)
            {
                var viewport = portrait.Bounds;
                InventoryAvatar.AvatarMod.AddSleepLetters(controls, i + 1, portraitName, viewport,
                    viewport.Intersect(portrait.Clip ?? viewport).Intersect(cell.Clip ?? cell.Bounds));
                continue;
            }
            if (!critical && !member.Down && !body.Unconscious) continue;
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
        if (replacedEatenIcons is not null)
            controls.RemoveAll(c => replacedEatenIcons.Contains(c.Name) &&
                c.Properties.GetValueOrDefault("ImageName") == "Eaten");
    }

    private static bool AddBite(List<UiControl> controls, int index, UiControl portrait, UiControl cell, double seconds)
    {
        var face = portrait.Bounds;
        var clip = face.Intersect(portrait.Clip ?? face).Intersect(cell.Clip ?? cell.Bounds);
        if (clip.Width <= 0 || clip.Height <= 0) return false;
        float width = Math.Min(face.Width * .72f, face.Height * .80f);
        float jawHeight = width * .375f;
        float phase = (float)(seconds % 1.16 / 1.16);
        float open = phase < .59f ? Ease(phase / .59f)
            : phase < .83f ? 1 - Ease((phase - .59f) / .24f) : 0;
        float gap = width * (.005f + .43f * open);
        float x = face.X + (face.Width - width) / 2;
        float y = face.Y + face.Height * .49f;
        float lowerTop = y + gap * .55f;
        Add("upper", "2 2 64 24", new(x, y - gap * .45f - jawHeight, width, jawHeight));
        Add("lower", "2 30 64 24", new(x, lowerTop, width, jawHeight));
        Drip(0, .32f, .77f, .095f);
        Drip(1, .70f, .88f, .068f);
        return true;

        void Drip(int drop, float horizontal, float delay, float size)
        {
            float t = ((phase + 1 - delay) % 1) / .37f;
            if (t >= 1) return;
            float dropHeight = width * size;
            float start = lowerTop + jawHeight * .88f;
            float travel = Math.Max(0, face.Y + face.Height - dropHeight - start);
            Add("drip-" + drop, "2 58 12 18", new(x + horizontal * width, start + travel * t * t,
                dropHeight * (2f / 3), dropHeight), Ease(Math.Min(1, t * 7)) * Ease(Math.Min(1, (1 - t) * 4)));
        }

        void Add(string part, string source, UiRect bounds, float alpha = 1)
        {
            controls.Insert(index++, new($"{portrait.Name}-nue-bite-{part}", "ImageBox", bounds, "", "", "", true,
                new Dictionary<string, string>
                {
                    ["ImageTexture"] = biteTexture, ["ImageRect"] = source,
                    ["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture)
                },
                default, Pickable: false, Clip: clip));
        }

        static float Ease(float t) => t * t * (3 - 2 * t);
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
        const float traceWidth = 2.8f;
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
            overlay.Line(from.X, from.Y, to.X, to.Y, traceWidth,
                new(Vector3.Lerp(colour, Vector3.One, .20f), opacity));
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
