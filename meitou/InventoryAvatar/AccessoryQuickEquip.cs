using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private static readonly Func<ItemInstance, CharacterCold, string, bool>? AccessoryWearableForSection =
        AccessTools.Method(typeof(InventoryCommands), "WearableBy", [typeof(ItemInstance), typeof(CharacterCold), typeof(string)])
            ?.CreateDelegate<Func<ItemInstance, CharacterCold, string, bool>>();
    private static readonly Func<ItemInstance, CharacterCold, bool>? LegacyAccessoryWearable =
        AccessoryWearableForSection is null
            ? AccessTools.Method(typeof(InventoryCommands), "WearableBy", [typeof(ItemInstance), typeof(CharacterCold)])
                ?.CreateDelegate<Func<ItemInstance, CharacterCold, bool>>()
            : null;

    private static void InstallAccessoryQuickEquip(ModContext context)
    {
        var quickMoves = typeof(InventoryCommands).Assembly.GetType("Meitou.Simulation.Player.QuickMoves", true)!;
        context.Harmony.Patch(AccessTools.Method(quickMoves, "Step"),
            transpiler: new HarmonyMethod(typeof(AvatarMod), nameof(RouteQuickEquip)));
    }

    private static IEnumerable<CodeInstruction> RouteQuickEquip(IEnumerable<CodeInstruction> instructions)
    {
        var native = AccessTools.Method(typeof(InventoryCommands), nameof(InventoryCommands.TryEquip));
        var alternate = AccessTools.Method(typeof(AvatarMod), nameof(TryEquipAccessory));
        foreach (var instruction in instructions)
        {
            if (!instruction.Calls(native))
            {
                yield return instruction;
                continue;
            }
            // QuickMoves.Step passes the source section as its sixth argument.
            instruction.opcode = OpCodes.Ldarg_S;
            instruction.operand = (byte)6;
            yield return instruction;
            yield return new CodeInstruction(OpCodes.Call, alternate);
        }
    }

    private static bool TryEquipAccessory(Inventory root, ItemInstance item, CharacterCold wearer, string from)
    {
        var (primary, extra) = item.AttachSlot switch
        {
            3 when !tallEyeSlot => ("head", "eyes_hats"),
            14 => ("belt", "eyes_belts"),
            _ => ("", "")
        };
        if (from != "main" || extra.Length == 0 || wearer is null || item.Quantity != 1 ||
            !root.Items.Any(worn => worn.Section == primary) || root.Items.Any(worn => worn.Section == extra) ||
            InventoryCommands.SectionClosed(wearer, extra) ||
            !(AccessoryWearableForSection?.Invoke(item, wearer, extra) ??
                LegacyAccessoryWearable?.Invoke(item, wearer) ?? false) ||
            InventoryCommands.SlotRefusal(extra, item, wearable: true) is not null)
            return InventoryCommands.TryEquip(root, item, wearer);

        bool rotated = item.Rotated;
        item.Rotated = false;
        if (item.Width <= 0 || item.Height <= 0 || !root.FindCell(extra, item.Width, item.Height, out int x, out int y))
        {
            item.Rotated = rotated;
            return InventoryCommands.TryEquip(root, item, wearer);
        }
        item.Section = extra;
        item.X = x;
        item.Y = y;
        root.Items.Add(item);
        return true;
    }
}
