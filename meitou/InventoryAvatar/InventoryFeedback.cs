using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private static readonly Vector3 FullInk = new(1, .03f, .03f);
    private const double FullFlashDuration = .18, FullFlashInterval = .25;
    private static readonly ConditionalWeakTable<World, ConcurrentDictionary<CharacterId, long>> Notices = new();
    private static MethodInfo feedbackWindow = null!, feedbackFlush = null!;
    private static PropertyInfo feedbackSession = null!;
    private static FieldInfo feedbackOverlay = null!;
    private static Func<CharacterCold, CharacterId> feedbackCharacterId = null!;
    private sealed class Borders(IReadOnlyList<UiRect> rectangles, Vector4 colour, float thickness)
        : Dictionary<string, string>
    {
        public readonly IReadOnlyList<UiRect> Rectangles = rectangles;
        public readonly Vector4 Colour = colour;
        public readonly float Thickness = thickness;
    }

    private static void InstallInventoryFeedback(ModContext context)
    {
        var windows = GameType("Ui.InventoryWindows");
        feedbackWindow = AccessTools.Method(windows, "WindowOf");
        feedbackSession = AccessTools.Property(Player, "Session");
        feedbackOverlay = AccessTools.Field(typeof(UiPainter), "_overlay");
        feedbackCharacterId = AccessTools.PropertyGetter(typeof(CharacterCold), "Id")
            .CreateDelegate<Func<CharacterCold, CharacterId>>();
        var paint = AccessTools.Method(typeof(UiPainter), "PaintControl");
        feedbackFlush = AccessTools.Method(typeof(DebugOverlay), "Flush",
            [typeof(int), typeof(int), typeof(UiRect?), paint.GetParameters()[6].ParameterType]);

        HarmonyMethod Hook(string name) => new(typeof(AvatarMod), name);
        context.Harmony.Patch(AccessTools.Method(Player, "AddFrameControls"),
            postfix: Hook(nameof(DrawInventoryFeedback)));
        context.Harmony.Patch(paint, prefix: Hook(nameof(PaintInventoryBorders)));

        var simulation = typeof(World).Assembly;
        var pickup = simulation.GetType("Meitou.Simulation.Items.PickUps", true)!;
        context.Harmony.Patch(AccessTools.Method(pickup, "PickUpWorkers"),
            transpiler: Hook(nameof(ObserveFullPickup)));
    }

    private static IEnumerable<CodeInstruction> ObserveFullPickup(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var notice = AccessTools.Method(typeof(AvatarMod), nameof(PickupBagFull));
        for (int i = 0; i < code.Count; i++)
        {
            if (i >= 3 && code[i].opcode == OpCodes.Ldstr &&
                Equals(code[i].operand, ": Not enough room in my inventory") &&
                code[i - 1].operand is MethodInfo { Name: "ShownName" } && code[i - 3].IsLdloc())
            {
                // Reuse the character loaded for the native capacity warning.
                yield return new(OpCodes.Ldarg_0);
                yield return new(code[i - 3].opcode, code[i - 3].operand);
                yield return new(OpCodes.Call, notice);
            }
            yield return code[i];
        }
    }

    private static void PickupBagFull(World world, CharacterCold character) =>
        Notices.GetOrCreateValue(world)[feedbackCharacterId(character)] = Stopwatch.GetTimestamp();

    private static void DrawInventoryFeedback(object __instance, List<UiControl> controls)
    {
        if (feedbackSession.GetValue(__instance) is not WorldSession session ||
            !Notices.TryGetValue(session.World, out var notices) ||
            GetInventory.Invoke(__instance, null) is not {} windows) return;

        if (Screens.GetValue(__instance) is not MyGuiScreenHost host) return;
        foreach (var pair in notices)
            if (Stopwatch.GetElapsedTime(pair.Value).TotalSeconds >= FullFlashInterval + FullFlashDuration)
                notices.TryRemove(pair);
        if (notices.IsEmpty) return;

        var fullBorders = new Dictionary<CharacterId, (UiControl Control, int Priority, float Alpha)>();
        foreach (var frame in host.LastFrame)
        {
            var main = frame.Controls.FirstOrDefault(control => control.Name == "main");
            var bag = frame.Controls.FirstOrDefault(control => control.Name == "backpack_content");
            if (main is null && bag is null &&
                !frame.Controls.Any(control => control.Name is "backpack_attach" or "NueTile-backpack_attach")) continue;
            if (feedbackWindow.Invoke(windows, [frame.Id]) is not ItemOwner owner) continue;
            if (session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == owner.Character)?.ItemGrid is not {} grid)
                continue;

            if (!notices.TryGetValue(owner.Character, out long full)) continue;
            float alpha = FullFlashAlpha(full);
            if (alpha <= 0) continue;
            var attachment = frame.Controls.FirstOrDefault(c => c.Name is "NueTile-backpack_attach" or "backpack_attach");
            var border = bag ?? (grid.BagWidth > 0 ? attachment : null) ?? main;
            int priority = bag is not null ? 3 : ReferenceEquals(border, attachment) ? 2 : 1;
            if (border is not null &&
                (!fullBorders.TryGetValue(owner.Character, out var previous) || previous.Priority < priority))
                fullBorders[owner.Character] = (border, priority, alpha);
        }
        foreach (var (character, pulse) in fullBorders)
        {
            var bounds = pulse.Control.Bounds;
            controls.Add(BorderControl("nue-bag-full-" + character, pulse.Control.Clip ?? bounds,
                [bounds], FullInk, pulse.Alpha, 2.5f));
        }
    }

    private static float FullFlashAlpha(long started)
    {
        double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
        double phase = elapsed < FullFlashInterval ? elapsed : elapsed - FullFlashInterval;
        return (float)(1 - Math.Clamp((phase - .035) / (FullFlashDuration - .035), 0, 1));
    }

    private static UiControl BorderControl(string name, UiRect clip, IReadOnlyList<UiRect> rectangles,
        Vector3 colour, float alpha, float thickness) =>
        new(name, "Widget", clip, "", "", "", true, new Borders(rectangles, new Vector4(colour, alpha), thickness),
            default, Pickable: false, Clip: clip);

    private static bool PaintInventoryBorders(UiPainter __instance, UiControl c, int width, int height, object? pass)
    {
        if (c.Properties is not Borders borders) return true;
        if (feedbackOverlay.GetValue(__instance) is not DebugOverlay overlay ||
            c.Clip is not {} clip || clip.Width <= 0 || clip.Height <= 0) return false;
        float line = borders.Thickness;
        foreach (var bounds in borders.Rectangles)
        {
            if (bounds.Width <= line * 2 || bounds.Height <= line * 2) continue;
            float left = bounds.X + line, top = bounds.Y + line;
            float right = bounds.X + bounds.Width - line, bottom = bounds.Y + bounds.Height - line;
            overlay.Line(left, top, right, top, line, borders.Colour);
            overlay.Line(right, top, right, bottom, line, borders.Colour);
            overlay.Line(right, bottom, left, bottom, line, borders.Colour);
            overlay.Line(left, bottom, left, top, line, borders.Colour);
        }
        feedbackFlush.Invoke(overlay, [width, height, clip, pass]);
        return false;
    }
}
