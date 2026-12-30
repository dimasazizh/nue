using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Modding;

namespace Nue.Unified;

internal static class CharacterNameReveal
{
    private static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
    private static readonly MethodInfo ShowNames = AccessTools.PropertyGetter(Player, "ShowNames");
    private static readonly PropertyInfo Session = AccessTools.Property(Player, "Session");
    private static UnifiedMod.Options? options;

    internal static void Install(ModContext context, UnifiedMod.Options settings)
    {
        options = settings;
        var view = typeof(IMod).Assembly.GetType("Meitou.Game.Ui.StealthView", true)!;
        // 0.34 moved the visibility decision into ResolveTag. Keep the native
        // visibility override and stealth checks, changing only ShowNames reads.
        var visibility = new HarmonyMethod(typeof(CharacterNameReveal), nameof(OverrideVisibility));
        foreach (var method in AccessTools.GetDeclaredMethods(view))
            if (method.Name is "AddNameTags" or "GatherTags" or "AddTag" or "TagClearance" or "Subtitles" or "ResolveTag")
                context.Harmony.Patch(method, transpiler: visibility);
    }

    private static IEnumerable<CodeInstruction> OverrideVisibility(IEnumerable<CodeInstruction> instructions)
    {
        var revealed = AccessTools.Method(typeof(CharacterNameReveal), nameof(NamesVisible));
        foreach (var instruction in instructions)
        {
            // Use the native name renderer and keep the saved preference intact.
            if (instruction.Calls(ShowNames))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = revealed;
            }
            yield return instruction;
        }
    }

    internal static void InstallHighlights(ModContext context)
    {
        var loop = typeof(IMod).Assembly.GetType("Meitou.Game.Host.GameLoop", true)!;
        foreach (string method in new[] { "Highlight", "Outline" })
            context.Harmony.Patch(AccessTools.Method(loop, method),
                transpiler: new HarmonyMethod(typeof(CharacterNameReveal), nameof(HighlightWhileHeld)));
    }

    // Keep the client's focus, menu, screenshot and visibility checks intact.
    private static IEnumerable<CodeInstruction> HighlightWhileHeld(IEnumerable<CodeInstruction> instructions,
        MethodBase __originalMethod)
    {
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.operand is not MethodInfo { Name: "get_HoverOutline" }) continue;
            if (__originalMethod.Name == "Highlight")
                yield return new(OpCodes.Ldc_I4_1); // already gated by the native highlight action
            else
                yield return new(OpCodes.Ldarg_2); // Outline(takeFile, highlighting, pointerWorld)
            yield return new(OpCodes.Or);
        }
    }

    private static bool NamesVisible(object player)
    {
        if (ShowNames.Invoke(player, null) is true) return true;
        return options?.AltCharacterNames == true && Session.GetValue(player) is ClientSession session &&
            (session.Input.IsHeld(Binding.Of(Key.LeftAlt)) || session.Input.IsHeld(Binding.Of(Key.RightAlt)));
    }
}
