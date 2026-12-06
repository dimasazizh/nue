using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.InventoryAvatar;

public sealed partial class AvatarMod
{
    private const string StackPocketPrefix = "NuePrimaryPocket-";

    private sealed record PrimaryStackPreview(string Name, UiRect Slot, UiControl Cell, UiControl Icon, int Quantity)
    {
        public bool Matches(string name) => name == "NueRackback" || name == Name ||
            name.StartsWith(Name + "-", StringComparison.Ordinal);
    }

    private static readonly FieldInfo StackMouse = AccessTools.Field(Player, "Mouse");
    private static readonly FieldInfo StackSession = AccessTools.Field(Player, "Session");
    private static readonly FieldInfo StackUiInput = AccessTools.Field(Player, "UiInput");
    private static readonly Type StackInventoryWindows = GameType("Ui.InventoryWindows");

    private static void InstallPrimaryStackPocket(ModContext context)
    {
        context.Harmony.Patch(AccessTools.Method(StackInventoryWindows, "LiftAt"),
            transpiler: new HarmonyMethod(typeof(AvatarMod), nameof(LiftOnePocketWeapon)));
        context.Harmony.Patch(AccessTools.Method(StackInventoryWindows, "DropAt"),
            prefix: new HarmonyMethod(typeof(AvatarMod), nameof(RoutePocketDrop)));
    }

    private static IEnumerable<CodeInstruction> LiftOnePocketWeapon(IEnumerable<CodeInstruction> instructions)
    {
        var liftCount = AccessTools.Method(StackInventoryWindows, "LiftCount");
        var pocketCount = AccessTools.Method(typeof(AvatarMod), nameof(PocketLiftCount));
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (!instruction.Calls(liftCount)) continue;
            yield return new CodeInstruction(OpCodes.Ldarg_2); // LiftAt's UiControl.
            yield return new CodeInstruction(OpCodes.Call, pocketCount);
        }
    }

    private static int PocketLiftCount(int nativeCount, UiControl control) =>
        control.Name.StartsWith(StackPocketPrefix, StringComparison.Ordinal) ? 1 : nativeCount;

    private static void RoutePocketDrop(object __instance, ref Vector2 p)
    {
        var player = InventoryPlayer.GetValue(__instance);
        if (Screens.GetValue(player) is not MyGuiScreenHost host ||
            host.HitTest(p) is not { Screen: "inventory" or "loot" } hit ||
            !hit.Control.Name.StartsWith(StackPocketPrefix, StringComparison.Ordinal)) return;
        var view = hit.Screen == "loot" ? other : own;
        if (view.primaryStack is not {} stack) return;
        p = new(stack.Slot.X + stack.Slot.Width / 2, stack.Slot.Y + stack.Slot.Height / 2);
    }

    private static void ClearPrimaryStack(PreviewState view)
    {
        view.primaryStack = null;
        view.pinnedPrimaryStack = null;
        view.primaryStackPopup = null;
        view.suppressStackHover = view.primaryStackHovered = false;
    }

    private static bool ClickPrimaryStack(object __instance, MouseButton button, Vector2 p, ref bool __result)
    {
        if (button == MouseButton.Left && Screens.GetValue(__instance) is MyGuiScreenHost pocketHost &&
            pocketHost.HitTest(p) is { Screen: "inventory" or "loot" } pocket &&
            pocket.Control.Name.StartsWith(StackPocketPrefix, StringComparison.Ordinal))
        {
            var pocketView = pocket.Screen == "loot" ? other : own;
            pocketView.pinnedPrimaryStack = pocketView.primaryStack?.Name;
            return true;
        }

        bool wasPinned = own.pinnedPrimaryStack is not null || other.pinnedPrimaryStack is not null;
        own.pinnedPrimaryStack = other.pinnedPrimaryStack = null;
        if (wasPinned)
        {
            own.suppressStackHover = OverStack(own, p);
            other.suppressStackHover = OverStack(other, p);
            return true;
        }

        if (button != MouseButton.Left ||
            StackSession.GetValue(__instance) is WorldSession { CurrentSnapshot.Held: not null } ||
            Screens.GetValue(__instance) is not MyGuiScreenHost host ||
            host.HitTest(p) is not { Screen: "inventory" or "loot" } hit) return true;

        var view = hit.Screen == "loot" ? other : own;
        if (view.primaryStack is not {} stack || !OverStack(view, p) || !stack.Matches(hit.Control.Name)) return true;
        view.pinnedPrimaryStack = stack.Name;
        view.suppressStackHover = false;
        StackMouse.SetValue(__instance, p);
        InvalidateStackPreview(__instance);
        __result = true;
        return false;
    }

    private static void RefreshPrimaryStackHover(object __instance, Vector2 p)
    {
        bool changed = Update(own) | Update(other);
        if (changed) InvalidateStackPreview(__instance);

        bool Update(PreviewState view)
        {
            bool hovered = OverStackPocket(view, p);
            if (!hovered) view.suppressStackHover = false;
            if (view.primaryStackHovered == hovered) return false;
            view.primaryStackHovered = hovered;
            return true;
        }
    }

    private static bool OverStack(PreviewState view, Vector2 p) =>
        view.primaryStack is {} stack && stack.Slot.Contains(p.X, p.Y);

    private static bool OverStackPocket(PreviewState view, Vector2 p) =>
        OverStack(view, p) || view.primaryStackPopup is {} popup && view.primaryStack is {} stack &&
        p.X >= popup.X && p.X < popup.X + popup.Width && p.Y >= popup.Y && p.Y < stack.Slot.Y;

    private static void InvalidateStackPreview(object player) =>
        StackUiInput.SetValue(player, unchecked((int)StackUiInput.GetValue(player)! + 1));

    private static void DrawPrimaryStack(List<UiControl> controls, object player)
    {
        var stack = active.primaryStack;
        var previousPopup = active.primaryStackPopup;
        active.primaryStackPopup = null;
        if (active.pinnedPrimaryStack != stack?.Name) active.pinnedPrimaryStack = null;
        if (stack is null || active.pinnedPrimaryStack is null &&
            (active.suppressStackHover || StackMouse.GetValue(player) is not Vector2 p ||
                !OverStack(active, p) && !(active.primaryStackHovered && previousPopup is not null)))
            return;

        var slot = stack.Slot;
        float gap = Math.Clamp(slot.Height * .1f, 2, 5);
        float available = slot.Y - 2 * gap;
        if (slot.Width <= 2 * gap || available <= 2 * gap) return;
        int columns = Math.Min(stack.Quantity, 2);
        int rows = 1 + (stack.Quantity - 1) / columns;
        float cellWidth = (slot.Width - 2 * gap) / columns;
        float cellHeight = Math.Min(slot.Height * .75f, (available - 2 * gap) / rows);
        if (cellHeight <= 0) return;
        float height = rows * cellHeight + 2 * gap;
        var popup = new UiRect(slot.X, slot.Y - gap - height, slot.Width, height);
        active.primaryStackPopup = popup;
        controls.Add(new(stack.Name + "-preview", "Widget", popup, "", "", "Kenshi_FloatingPanelSkin", true,
            new Dictionary<string, string>(), new(.12f, .10f, .08f, 1), Pickable: false, Clip: popup));

        var size = stack.Icon.Bounds;
        if (size.Width <= 0 || size.Height <= 0) return;
        // The copied icon retains any rotation already applied by the compact weapon tile.
        bool turned = stack.Icon.Properties.ContainsKey("ImageAngle");
        float scale = Math.Min((cellWidth - gap) / (turned ? size.Height : size.Width),
            cellHeight * .8f / (turned ? size.Width : size.Height));
        if (scale <= 0) return;
        float width = size.Width * scale, iconHeight = size.Height * scale;
        for (int i = 0; i < stack.Quantity; i++)
        {
            float x = popup.X + gap + (i % columns + .5f) * cellWidth;
            float y = popup.Y + gap + (i / columns + .5f) * cellHeight;
            var pocket = new UiRect(x - cellWidth / 2, y - cellHeight / 2, cellWidth, cellHeight);
            controls.Add(stack.Cell with { Name = StackPocketPrefix + stack.Name + "-" + i,
                Bounds = pocket, Clip = popup, Pickable = true });
            var bounds = new UiRect(x - width / 2, y - iconHeight / 2, width, iconHeight);
            controls.Add(stack.Icon with { Name = stack.Name + "-preview-" + i, Bounds = bounds, Clip = popup,
                Action = "", Pickable = false });
        }
    }
}
