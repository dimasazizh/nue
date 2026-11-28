using System.Reflection;
using System.Reflection.Emit;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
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
        Controls = AccessTools.Field(Menu, "Controls"), Viewport = AccessTools.Field(Menu, "Viewport"),
        Player = AccessTools.Field(Menu, "Player");
    private static readonly MethodInfo SettingsPainter = AccessTools.PropertyGetter(Player.FieldType, "SettingsPainter");
    private static Func<string, string>? translate;
    private static string? greenfruitIcon;

    internal static void Install(ModContext context)
    {
        translate = context.Tr;
        greenfruitIcon = context.Data.OfType(FcsRecordType.Item)
            .Select(record => record.GetPath("icon", ""))
            .FirstOrDefault(path => Path.GetFileName(path).Equals("Greenfruit.png", StringComparison.OrdinalIgnoreCase));
        context.Harmony.Patch(DrawSlider,
            transpiler: new HarmonyMethod(typeof(ItemBackgroundPreview), nameof(ResizeSlider)),
            postfix: new HarmonyMethod(typeof(ItemBackgroundPreview), nameof(DrawPreview)));
    }

    private static IEnumerable<CodeInstruction> ResizeSlider(IEnumerable<CodeInstruction> instructions)
    {
        var adjust = AccessTools.Method(typeof(ItemBackgroundPreview), nameof(SliderDimension));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            // The same track rectangle is used for the fill, thumb and drag mapping.
            if (instruction.opcode == OpCodes.Ldc_R4 && instruction.operand is float value &&
                value is 396f or 412f or 908f or 192f)
            {
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, adjust);
            }
        }
    }

    private static bool IsChannel(string? label, string key) => label == key || label == translate?.Invoke(key);

    private static float SliderDimension(float value, object entry)
    {
        string? label = EntryLabel.Invoke(entry, null) as string;
        if (!IsChannel(label, Red) && !IsChannel(label, Green) && !IsChannel(label, Blue)) return value;
        return value switch
        {
            396f => 198f,
            412f => 214f,
            908f => 902f,
            192f => 40f,
            _ => value
        };
    }

    private static void DrawPreview(object __instance, object entry, float y, float row)
    {
        if (!IsChannel(EntryLabel.Invoke(entry, null) as string, Red)) return;
        var menu = CanvasMenu.GetValue(__instance)!;
        if (Controls.GetValue(menu) is not List<UiControl> controls || Viewport.GetValue(menu) is not UiRect viewport) return;
        float size = Math.Min(130, row * 3 - 8);
        if (size <= 0) return;
        var bounds = (UiRect)Rectangle.Invoke(__instance, [952f + (144f - size) / 2, y + 4, size, size])!;
        var clip = bounds.Intersect(viewport);
        if (clip.Width <= 0 || clip.Height <= 0) return;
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
        if (greenfruitIcon is not { Length: > 0 } path ||
            SettingsPainter.Invoke(Player.GetValue(menu), null) is not UiPainter painter || !painter.IconReady(path)) return;
        controls.Add(new("NueItemPreviewGreenfruit", "ImageBox", item, "", "", "", true,
            new Dictionary<string, string> { ["ImageTexture"] = UiPainter.IconTexture(path) },
            default, Pickable: false, Clip: clip));
    }
}
