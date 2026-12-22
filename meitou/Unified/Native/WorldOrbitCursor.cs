using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host.Input;
using Meitou.Modding;

namespace Nue.Unified;

internal static class WorldOrbitCursor
{
    private static readonly Type GameLoop = typeof(IMod).Assembly.GetType("Meitou.Game.Host.GameLoop", true)!;
    private static readonly MethodInfo DrawPointer = AccessTools.Method(GameLoop, "DrawPointer");
    private static readonly Type FramePointer = DrawPointer.GetParameters()[1].ParameterType;
    private static readonly PropertyInfo OverWorld = AccessTools.Property(FramePointer, "OverWorld"),
        FreeLook = AccessTools.Property(FramePointer, "FreeLook");
    private static readonly FieldInfo Host = AccessTools.Field(GameLoop, "<host>P"),
        Photo = AccessTools.Field(GameLoop, "_photo");
    private static readonly FieldInfo Input = AccessTools.Field(Host.FieldType, "Input"),
        Player = AccessTools.Field(Host.FieldType, "Player");
    private static readonly MethodInfo OrbitHeld = AccessTools.Method(Input.FieldType, "OrbitHeld");
    private static readonly PropertyInfo PhotoActive = AccessTools.Property(Photo.FieldType, "Active"),
        CapturesPointer = AccessTools.Property(Player.FieldType, "UiCapturesPointer"),
        ModalOpen = AccessTools.Property(Player.FieldType, "ModalOpen"),
        TitleOpen = AccessTools.Property(Player.FieldType, "TitleOpen");

    internal static void Install(ModContext context) => context.Harmony.Patch(DrawPointer,
        prefix: new HarmonyMethod(typeof(WorldOrbitCursor), nameof(HideDuringOrbit)));

    private static void HideDuringOrbit(object __instance, object[] __args)
    {
        object pointer = __args[1];
        if (OverWorld.GetValue(pointer) is not true || FreeLook.GetValue(pointer) is true ||
            Photo.GetValue(__instance) is object photo && PhotoActive.GetValue(photo) is true) return;
        if (Host.GetValue(__instance) is not object host || Player.GetValue(host) is not object player ||
            CapturesPointer.GetValue(player) is true || ModalOpen.GetValue(player) is true ||
            TitleOpen.GetValue(player) is true || Input.GetValue(host) is not object input ||
            NativeSubject.Session(player) is not {} session) return;
        var bindings = session.Bindings;
        bool rotating = OrbitHeld.Invoke(input, null) is true ||
            bindings.IsHeld(InputAction.RotateLeft, session.Input) || bindings.IsHeld(InputAction.RotateRight, session.Input) ||
            bindings.IsHeld(InputAction.PitchUp, session.Input) || bindings.IsHeld(InputAction.PitchDown, session.Input);
        if (!rotating) return;

        // Reuse the native free-look cursor rules for this draw only. Camera mode,
        // pointer position and the normal cursor restoration remain native.
        FreeLook.SetValue(pointer, true);
        __args[1] = pointer;
    }
}
