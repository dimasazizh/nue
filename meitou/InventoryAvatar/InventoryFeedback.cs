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
    private static readonly Vector3 ReadyInk = new(.64f, .93f, .57f);
    private static readonly Vector3 DropGold = new(232 / 255f, 189 / 255f, 114 / 255f);
    private static readonly Vector3 FullInk = new(1, .03f, .03f);
    private const double FullFlashDuration = .18, FullFlashInterval = .25;
    private static readonly ConditionalWeakTable<World, InventoryNotices> Notices = new();
    private static readonly ConditionalWeakTable<object, DragFeedback> DragFeedbacks = new();
    private static MethodInfo feedbackWindow = null!, feedbackFlush = null!;
    private static FieldInfo feedbackSession = null!, feedbackOverlay = null!;
    private static Func<CharacterCold, CharacterId> feedbackCharacterId = null!;
    private static PropertyInfo dropKind = null!, dropWindow = null!, dropSection = null!, dropX = null!,
        dropY = null!, dropArea = null!, dropClip = null!;

    private sealed class InventoryNotices
    {
        public readonly ConcurrentDictionary<(CharacterId Character, bool Bag), long> Arranged = new();
        public readonly ConcurrentDictionary<CharacterId, long> Full = new();
        public DropReceipt? Drop;
    }

    private sealed record DropReceipt(long Serial, long Started);
    private sealed record PlacingFeedback(World World, long Serial);
    [ThreadStatic] private static PlacingFeedback? placingFeedback;

    private sealed record DropTarget(ItemOwner Owner, string Section, int X, int Y, UiRect Area, UiRect Clip)
    {
        public bool Matches(PlaceHeld command) =>
            Owner.Equals(command.Into) && Section == command.Section && X == command.X && Y == command.Y;

        public bool SameCell(DropTarget other) =>
            Owner.Equals(other.Owner) && Section == other.Section && X == other.X && Y == other.Y;
    }

    private sealed class DragFeedback
    {
        public DropTarget? Candidate, Preview, Pending;
        public long Serial, HoverStarted;
    }

    private sealed class Borders(IReadOnlyList<UiRect> rectangles, Vector4 colour, float thickness, float glint)
        : Dictionary<string, string>
    {
        public readonly IReadOnlyList<UiRect> Rectangles = rectangles;
        public readonly Vector4 Colour = colour;
        public readonly float Thickness = thickness;
        public readonly float Glint = glint;
    }

    private static void InstallInventoryFeedback(ModContext context)
    {
        var windows = GameType("Ui.InventoryWindows");
        var drop = AccessTools.Method(windows, "DropAt");
        var spot = drop.ReturnType;
        dropKind = AccessTools.Property(spot, "Kind");
        dropWindow = AccessTools.Property(spot, "Window");
        dropSection = AccessTools.Property(spot, "Section");
        dropX = AccessTools.Property(spot, "X");
        dropY = AccessTools.Property(spot, "Y");
        dropArea = AccessTools.Property(spot, "Area");
        dropClip = AccessTools.Property(spot, "Clip");
        feedbackWindow = AccessTools.Method(windows, "WindowOf");
        feedbackSession = AccessTools.Field(Player, "Session");
        feedbackOverlay = AccessTools.Field(typeof(UiPainter), "_overlay");
        feedbackCharacterId = AccessTools.PropertyGetter(typeof(CharacterCold), "Id")
            .CreateDelegate<Func<CharacterCold, CharacterId>>();
        var paint = AccessTools.Method(typeof(UiPainter), "PaintControl");
        feedbackFlush = AccessTools.Method(typeof(DebugOverlay), "Flush",
            [typeof(int), typeof(int), typeof(UiRect?), paint.GetParameters()[6].ParameterType]);

        HarmonyMethod Hook(string name) => new(typeof(AvatarMod), name);
        context.Harmony.Patch(drop, transpiler: Hook(nameof(ObserveDropTarget)));
        context.Harmony.Patch(AccessTools.Method(windows, "AddInventoryDrag"),
            postfix: new HarmonyMethod(typeof(AvatarMod), nameof(DrawValidDrop)) { priority = Priority.Last });
        context.Harmony.Patch(AccessTools.Method(windows, "SayHeld"), postfix: Hook(nameof(RememberDropCommand)));
        context.Harmony.Patch(AccessTools.Method(Player, "AddFrameControls"),
            postfix: Hook(nameof(DrawInventoryFeedback)));
        context.Harmony.Patch(paint, prefix: Hook(nameof(PaintInventoryBorders)));

        var simulation = typeof(World).Assembly;
        var held = simulation.GetType("Meitou.Simulation.Player.HeldItems", true)!;
        context.Harmony.Patch(AccessTools.Method(held, "Place", [typeof(World), typeof(PlaceHeld)]),
            prefix: Hook(nameof(BeginInventoryPlace)), finalizer: Hook(nameof(EndInventoryPlace)));
        context.Harmony.Patch(AccessTools.Method(held, "Touched"), postfix: Hook(nameof(PlacedInInventory)));
        var orders = simulation.GetType("Meitou.Simulation.Player.PlayerSystem", true)!;
        context.Harmony.Patch(AccessTools.Method(orders, "ApplyActionCommand"),
            transpiler: Hook(nameof(ObserveArrangeResult)));
        var pickup = simulation.GetType("Meitou.Simulation.Items.PickUps", true)!;
        context.Harmony.Patch(AccessTools.Method(pickup, "PickUpWorkers"),
            transpiler: Hook(nameof(ObserveFullPickup)));
    }

    private static IEnumerable<CodeInstruction> ObserveDropTarget(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var resultType = ((MethodInfo)original).ReturnType;
        var observe = AccessTools.Method(typeof(AvatarMod), nameof(ReadDropTarget));
        foreach (var code in instructions)
        {
            if (code.opcode == OpCodes.Ret)
            {
                // Leave the original DropSpot on the stack and pass a boxed copy to the observer.
                var duplicate = new CodeInstruction(OpCodes.Dup);
                duplicate.labels.AddRange(code.labels);
                duplicate.blocks.AddRange(code.blocks);
                code.labels.Clear();
                code.blocks.Clear();
                yield return duplicate;
                if (resultType.IsValueType) yield return new(OpCodes.Box, resultType);
                yield return new(OpCodes.Ldarg_0);
                yield return new(OpCodes.Call, observe);
            }
            yield return code;
        }
    }

    private static void ReadDropTarget(object? result, object windows)
    {
        var feedback = DragFeedbacks.GetOrCreateValue(windows);
        feedback.Candidate = result is not null && Convert.ToInt32(dropKind.GetValue(result)) == 2 &&
            dropWindow.GetValue(result) is ItemOwner owner && dropSection.GetValue(result) is string section &&
            dropX.GetValue(result) is int x && dropY.GetValue(result) is int y &&
            dropArea.GetValue(result) is UiRect area
            ? new(owner, section, x, y, area, dropClip.GetValue(result) is UiRect clip ? clip : area)
            : null;
    }

    private static void DrawValidDrop(object __instance, List<UiControl> controls)
    {
        if (!DragFeedbacks.TryGetValue(__instance, out var feedback)) return;
        int index = controls.FindLastIndex(control => control.Name == "held-target");
        if (index < 0 || feedback.Candidate is not {} candidate)
        {
            feedback.Preview = null;
            return;
        }
        var target = controls[index];
        var clip = target.Clip ?? target.Bounds;
        if (feedback.Preview is not {} preview || !candidate.SameCell(preview))
            feedback.HoverStarted = Stopwatch.GetTimestamp();
        feedback.Preview = candidate with { Area = target.Bounds, Clip = clip };
        float alpha = .90f - .45f * Fade(feedback.HoverStarted, .09);
        const double glintPeriod = 6;
        float phase = (float)(Stopwatch.GetElapsedTime(feedback.HoverStarted).TotalSeconds % glintPeriod / glintPeriod);
        controls[index] = BorderControl("held-target", clip, [target.Bounds], DropGold, alpha, 2, phase);
    }

    private static void RememberDropCommand(object __instance, HeldCommand __0)
    {
        if (__0 is not PlaceHeld command || !DragFeedbacks.TryGetValue(__instance, out var feedback) ||
            feedback.Candidate is not {} target || !target.Matches(command)) return;
        feedback.Pending = feedback.Preview is {} preview && preview.Matches(command) ? preview : target;
        feedback.Serial = command.Serial;
    }

    private static void BeginInventoryPlace(World __0, PlaceHeld __1, out PlacingFeedback? __state)
    {
        __state = placingFeedback;
        placingFeedback = new(__0, __1.Serial);
    }

    private static void EndInventoryPlace(PlacingFeedback? __state) => placingFeedback = __state;

    private static void PlacedInInventory()
    {
        if (placingFeedback is {} place)
            Volatile.Write(ref Notices.GetOrCreateValue(place.World).Drop, new(place.Serial, Stopwatch.GetTimestamp()));
    }

    private static IEnumerable<CodeInstruction> ObserveArrangeResult(IEnumerable<CodeInstruction> instructions)
    {
        var notice = AccessTools.Method(typeof(AvatarMod), nameof(InventoryArranged));
        foreach (var code in instructions)
        {
            yield return code;
            if (code.operand is not MethodInfo method || method.DeclaringType != typeof(InventoryCommands) ||
                method.Name != "Arrange" || method.ReturnType != typeof(bool)) continue;
            yield return new(OpCodes.Dup);
            yield return new(OpCodes.Ldarg_1);
            yield return new(OpCodes.Ldarg_2);
            yield return new(OpCodes.Isinst, typeof(ArrangeInventory));
            yield return new(OpCodes.Call, notice);
        }
    }

    private static void InventoryArranged(bool success, World world, ArrangeInventory? command)
    {
        if (success && command is not null)
            Notices.GetOrCreateValue(world).Arranged[(command.Character, command.Bag)] = Stopwatch.GetTimestamp();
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
        Notices.GetOrCreateValue(world).Full[feedbackCharacterId(character)] = Stopwatch.GetTimestamp();

    private static void DrawInventoryFeedback(object __instance, List<UiControl> controls)
    {
        if (feedbackSession.GetValue(__instance) is not WorldSession session ||
            !Notices.TryGetValue(session.World, out var notices) ||
            GetInventory.Invoke(__instance, null) is not {} windows) return;

        if (DragFeedbacks.TryGetValue(windows, out var drag) && drag.Pending is {} drop &&
            Volatile.Read(ref notices.Drop) is {} receipt && receipt.Serial == drag.Serial)
        {
            float alpha = Fade(receipt.Started, .23);
            if (alpha > 0)
                controls.Add(BorderControl("nue-drop-confirm", drop.Clip, [drop.Area], DropGold, alpha, 3));
            else
                drag.Pending = null;
        }

        if (Screens.GetValue(__instance) is not MyGuiScreenHost host) return;
        foreach (var pair in notices.Arranged)
            if (Fade(pair.Value, .62) <= 0)
                notices.Arranged.TryRemove(pair);
        foreach (var pair in notices.Full)
            if (Stopwatch.GetElapsedTime(pair.Value).TotalSeconds >= FullFlashInterval + FullFlashDuration)
                notices.Full.TryRemove(pair);
        if (notices.Arranged.IsEmpty && notices.Full.IsEmpty) return;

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

            if (main is not null && notices.Arranged.TryGetValue((owner.Character, false), out long arrangedMain))
                DrawFreeCells(controls, frame.Id, main, grid, false, Fade(arrangedMain, .62));
            if (bag is not null && notices.Arranged.TryGetValue((owner.Character, true), out long arrangedBag))
                DrawFreeCells(controls, frame.Id, bag, grid, true, Fade(arrangedBag, .62));

            if (!notices.Full.TryGetValue(owner.Character, out long full)) continue;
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

    private static void DrawFreeCells(List<UiControl> controls, string screen, UiControl slot, InventoryView grid,
        bool bag, float alpha)
    {
        int columns = bag ? grid.BagWidth : grid.Width;
        int rows = bag ? grid.BagHeight : grid.Height;
        if (alpha <= 0 || columns <= 0 || rows <= 0) return;
        var occupied = new bool[columns, rows];
        foreach (var item in grid.Items)
        {
            if (item.Section != slot.Name) continue;
            for (int y = Math.Max(0, item.Y); y < Math.Min(rows, item.Y + item.Height); y++)
                for (int x = Math.Max(0, item.X); x < Math.Min(columns, item.X + item.Width); x++)
                    occupied[x, y] = true;
        }
        var bounds = slot.Bounds;
        float cellWidth = bounds.Width / columns, cellHeight = bounds.Height / rows;
        var free = new List<UiRect>();
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < columns; x++)
                if (!occupied[x, y])
                    free.Add(new(bounds.X + x * cellWidth, bounds.Y + y * cellHeight, cellWidth, cellHeight));
        if (free.Count > 0)
            controls.Add(BorderControl($"nue-free-cells-{screen}-{slot.Name}", slot.Clip ?? bounds,
                free, ReadyInk, .64f * alpha, 1.15f));
    }

    private static float Fade(long started, double duration)
    {
        float remaining = (float)Math.Clamp(1 - Stopwatch.GetElapsedTime(started).TotalSeconds / duration, 0, 1);
        return remaining * remaining;
    }

    private static float FullFlashAlpha(long started)
    {
        double elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
        double phase = elapsed < FullFlashInterval ? elapsed : elapsed - FullFlashInterval;
        return (float)(1 - Math.Clamp((phase - .035) / (FullFlashDuration - .035), 0, 1));
    }

    private static UiControl BorderControl(string name, UiRect clip, IReadOnlyList<UiRect> rectangles,
        Vector3 colour, float alpha, float thickness, float glint = -1) =>
        new(name, "Widget", clip, "", "", "", true, new Borders(rectangles, new Vector4(colour, alpha), thickness, glint),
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
            if (borders.Glint >= 0)
                DrawDropGlint(overlay, left, top, right, bottom, borders);
        }
        feedbackFlush.Invoke(overlay, [width, height, clip, pass]);
        return false;
    }

    private static void DrawDropGlint(DebugOverlay overlay, float left, float top, float right, float bottom, Borders borders)
    {
        float width = right - left, height = bottom - top;
        float perimeter = 2 * (width + height);
        float head = borders.Glint * perimeter;
        DrawEdge(new(left, top), Vector2.UnitX, 0, width);
        DrawEdge(new(right, top), Vector2.UnitY, width, height);
        DrawEdge(new(right, bottom), -Vector2.UnitX, width + height, width);
        DrawEdge(new(left, bottom), -Vector2.UnitY, 2 * width + height, height);

        void DrawEdge(Vector2 origin, Vector2 direction, float offset, float length)
        {
            DrawBand(head, perimeter * .12f, 2.8f, .55f, DropGold);
            DrawBand(head, perimeter * .035f, 1.6f, 1, new(1, .96f, .76f));

            void DrawBand(float end, float span, float thickness, float alpha, Vector3 colour)
            {
                DrawSegment(end - span, end);
                if (end < span) DrawSegment(end - span + perimeter, end + perimeter);

                void DrawSegment(float start, float finish)
                {
                    float a = Math.Max(0, start - offset), b = Math.Min(length, finish - offset);
                    if (b <= a) return;
                    var from = origin + direction * a;
                    var to = origin + direction * b;
                    overlay.Line(from.X, from.Y, to.X, to.Y, thickness, new(colour, alpha * borders.Colour.W));
                }
            }
        }
    }
}
