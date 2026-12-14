using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal static class NativeSubject
{
    private static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
    private static readonly PropertyInfo Current = AccessTools.Property(Player, "Session");
    private static readonly PropertyInfo Pointer = AccessTools.Property(Player, "PointerPanel");
    private static readonly MethodInfo Point = AccessTools.Method(Pointer.PropertyType, "Point");

    internal static WorldSession? Session(object player) => Current.GetValue(player) as WorldSession;

    internal static CharacterSnapshot? Hover(object player)
    {
        if (Point.Invoke(Pointer.GetValue(player), null) is not ITuple { Length: >= 6 } hit ||
            hit[5] is not CharacterId id || Session(player) is not {} session) return null;
        foreach (var character in session.CurrentSnapshot.Characters)
            if (character.Id == id && (character.Body != null || character.Hud != null)) return character;
        return null;
    }
}
