using System.Reflection;
using System.Reflection.Emit;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Nue.InventoryAvatar;

namespace Nue.Unified;

internal static class ItemBackgroundPreview
{
    internal const string Red = "Item Background Red", Green = "Item Background Green", Blue = "Item Background Blue";
    private static readonly Assembly Game = typeof(IMod).Assembly;
    private static readonly Type Canvas = Game.GetType("Meitou.Game.Settings.SettingsCanvas", true)!;
    private static readonly Type Menu = Game.GetType("Meitou.Game.SettingsMenu", true)!;
    private static readonly MethodInfo DrawSlider = AccessTools.Method(Canvas, "DrawSliderRow"),
        Rectangle = AccessTools.Method(Canvas, "R", [typeof(float), typeof(float), typeof(float), typeof(float)]),
        EntryLabel = AccessTools.PropertyGetter(DrawSlider.GetParameters()[0].ParameterType, "Label");
    private static readonly FieldInfo CanvasMenu = AccessTools.Field(Canvas, "<menu>P"),
        Controls = AccessTools.Field(Menu, "Controls"), Viewport = AccessTools.Field(Menu, "Viewport");
    private static Func<string, string>? translate;
    private static (object Menu, UiRect Bounds)? preview;

    internal static void Install(ModContext context)
    {
        translate = context.Tr;
        context.Harmony.Patch(DrawSlider,
            transpiler: new HarmonyMethod(typeof(ItemBackgroundPreview), nameof(ResizeSlider)),
            postfix: new HarmonyMethod(typeof(ItemBackgroundPreview), nameof(QueuePreview)));
        context.Harmony.Patch(AccessTools.Method(Canvas, "DrawSliderValue"),
            transpiler: new HarmonyMethod(typeof(ItemBackgroundPreview), nameof(AlignSliderValue)));
        context.Harmony.Patch(AccessTools.Method(Menu, "DrawPage"),
            postfix: new HarmonyMethod(typeof(ItemBackgroundPreview), nameof(DrawPreview)));
    }

    private static IEnumerable<CodeInstruction> ResizeSlider(IEnumerable<CodeInstruction> instructions)
    {
        var adjust = AccessTools.Method(typeof(ItemBackgroundPreview), nameof(SliderDimension));
        var number = AccessTools.Method(typeof(ItemBackgroundPreview), nameof(NumberRectangle));
        bool firstRectangle = true;
        foreach (var instruction in instructions)
        {
            if (firstRectangle && instruction.Calls(Rectangle))
            {
                firstRectangle = false;
                instruction.opcode = OpCodes.Ldarg_1;
                instruction.operand = null;
                yield return instruction;
                yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4);
                yield return new CodeInstruction(OpCodes.Call, number);
                continue;
            }
            yield return instruction;
            // The same track rectangle is used for the fill, thumb and drag mapping.
            if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float value &&
                value is 396f or 412f)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, adjust);
            }
        }
    }

    private static bool IsChannel(string? label, string key) => label == key || label == translate?.Invoke(key);

    private static bool IsRgbEntry(object entry)
    {
        string? label = EntryLabel.Invoke(entry, null) as string;
        return IsChannel(label, Red) || IsChannel(label, Green) || IsChannel(label, Blue);
    }

    private static float SliderDimension(float value, object entry)
    {
        if (!IsRgbEntry(entry)) return value;
        return value == 396f ? 198f : 214f;
    }

    private static UiRect NumberRectangle(object canvas, float x, float y, float width, float height, object entry, float row) =>
        IsRgbEntry(entry) ? Rect(canvas, 899, y + row - 17.5f, 32, height) : Rect(canvas, x, y, width, height);

    private static IEnumerable<CodeInstruction> AlignSliderValue(IEnumerable<CodeInstruction> instructions)
    {
        var align = AccessTools.Method(typeof(ItemBackgroundPreview), nameof(ValueRectangle));
        foreach (var instruction in instructions)
        {
            if (!instruction.Calls(Rectangle))
            {
                yield return instruction;
                continue;
            }
            instruction.opcode = OpCodes.Ldarg_1;
            instruction.operand = null;
            yield return instruction;
            yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4);
            yield return new CodeInstruction(OpCodes.Call, align);
        }
    }

    private static UiRect ValueRectangle(object canvas, float x, float y, float width, float height, object entry, UiRect number) =>
        IsRgbEntry(entry) ? number : Rect(canvas, x, y, width, height);

    private static UiRect Rect(object canvas, float x, float y, float width, float height) =>
        (UiRect)Rectangle.Invoke(canvas, [x, y, width, height])!;

    private static void QueuePreview(object __instance, object entry, float y, float row)
    {
        if (!IsChannel(EntryLabel.Invoke(entry, null) as string, Red)) return;
        var menu = CanvasMenu.GetValue(__instance)!;
        float size = Math.Min(130, row * 3 - 8);
        if (size > 0) preview = (menu, Rect(__instance, 952f + (144f - size) / 2, y + 4, size, size));
    }

    private static void DrawPreview(object __instance)
    {
        if (preview is not {} sample || !ReferenceEquals(sample.Menu, __instance)) return;
        preview = null;
        if (Controls.GetValue(__instance) is not List<UiControl> controls || Viewport.GetValue(__instance) is not UiRect viewport) return;
        var bounds = sample.Bounds;
        var clip = bounds.Intersect(viewport);
        if (clip.Width <= 0 || clip.Height <= 0) return;
        controls.Add(new("NueItemPreviewBacking", "Widget", bounds, "", "", "", true,
            new Dictionary<string, string>(), new(.12f, .10f, .08f, 1), Pickable: false, Clip: clip));
        float cell = bounds.Width / 5;
        for (int r = 0; r < 5; r++)
            for (int c = 0; c < 5; c++)
                controls.Add(new($"NueItemPreviewCell-{r}-{c}", "Widget",
                    new(bounds.X + c * cell, bounds.Y + r * cell, cell, cell),
                    "", "", "Kenshi_InventorySlotSkin", true, new Dictionary<string, string>(),
                    default, Pickable: false, Clip: clip));

        var item = new UiRect(bounds.X + cell, bounds.Y + cell, 3 * cell, 3 * cell);
        Vector4 fill = AvatarMod.ItemBackgroundColour();
        controls.Add(new("NueItemPreviewBackground", "Widget", item, "", "", "", true,
            new Dictionary<string, string>(), fill, Pickable: false, Clip: clip));
    }
}
