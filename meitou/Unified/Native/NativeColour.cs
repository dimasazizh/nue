using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class NativeColour
{
    private static readonly MethodInfo Picker = AccessTools.Method(NativeHud.Ui("Kit.KitColorPicker"), "Draw");
    private static readonly PropertyInfo Rgb = AccessTools.Property(Picker.ReturnType, "Rgb");
    private enum Target { Closed, Item, Active, Inactive, Hover }
    private static Target target;

    internal static void Install(ModContext context)
    {
        void Pick(Target key, string label, string hint)
        {
            context.MeitouUi.AddHudDockOption(key == Target.Item ? "left-inspector" : "right-command",
                MeitouDockOption.Toggle("nue-colour-" + key, label, hint, () => target == key,
                    value => target = value ? key : Target.Closed));
        }
        Pick(Target.Item, "Item colour", "Choose inventory item background colour");
        Pick(Target.Active, "Active colour", "Tint active command buttons");
        Pick(Target.Inactive, "Inactive colour", "Tint inactive command buttons");
        Pick(Target.Hover, "Hover colour", "Tint command buttons on hover");
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Hud.HudEditOverlay"), "Draw"),
            postfix: new HarmonyMethod(typeof(NativeColour), nameof(Draw)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Hud.MeitouInventoryWindows"), "DrawItemBackground"),
            transpiler: new HarmonyMethod(typeof(NativeColour), nameof(ReplaceFill)));
    }

    private static void Draw(object __instance, object canvas, float viewportW, float viewportH, float baseScale)
    {
        if (target == Target.Closed) return;
        if (AccessTools.Property(__instance.GetType(), "Active").GetValue(__instance) is not true)
        {
            target = Target.Closed;
            return;
        }
        float s = Math.Min(baseScale, Math.Min(viewportW/340, viewportH/390));
        var box = new UiRect(viewportW/2 - 160*s, viewportH/2 - 150*s, 320*s, 310*s);
        NativeHud.Panel(canvas, box);
        var picker = new UiRect(box.X + 12*s, box.Y + 12*s, 296*s, 246*s);
        var prefs = Preferences.Current;
        void Set(int? colour)
        {
            switch (target)
            {
                case Target.Item: prefs.ItemRgb = colour; break;
                case Target.Active: prefs.ActiveRgb = colour; break;
                case Target.Inactive: prefs.InactiveRgb = colour; break;
                case Target.Hover: prefs.HoverRgb = colour; break;
            }
        }
        int current = (target switch
        {
            Target.Active => prefs.ActiveRgb,
            Target.Inactive => prefs.InactiveRgb,
            Target.Hover => prefs.HoverRgb,
            _ => prefs.ItemRgb
        }) ?? 0x403629;
        var result = Picker.Invoke(null, [canvas, 0x4e554505UL, picker, current, true]);
        if (Rgb.GetValue(result) is int rgb && rgb != current) Set(rgb);
        var button = new UiRect(picker.X, box.Y + 265*s, 145*s, 32*s);
        if (NativeHud.Tab(canvas, 0x4e554506, button, "Native", false)) Set(null);
        if (NativeHud.Tab(canvas, 0x4e554507, button with { X = button.X + 151*s }, "Done", false)) target = Target.Closed;
    }

    private static IEnumerable<CodeInstruction> ReplaceFill(IEnumerable<CodeInstruction> instructions)
    {
        bool found = false;
        foreach (var op in instructions)
        {
            // Only the base fill uses the first four-float constructor. Preserve grade borders.
            if (!found && op.opcode == OpCodes.Call && op.operand is ConstructorInfo ctor &&
                ctor.DeclaringType == typeof(Vector4) && ctor.GetParameters().Length == 4)
            {
                op.operand = AccessTools.Method(typeof(NativeColour), nameof(Fill));
                found = true;
            }
            yield return op;
        }
    }

    private static void Fill(out Vector4 target, float red, float green, float blue, float alpha)
    {
        if (Preferences.Current.ItemRgb is not int rgb)
        {
            target = new(red, green, blue, alpha);
            return;
        }
        target = new((rgb >> 16 & 255)/255f, (rgb >> 8 & 255)/255f, (rgb & 255)/255f, alpha * 2);
    }
}
