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
    private static readonly PropertyInfo Portraits = AccessTools.Property(Player, "PortraitBar");
    private static readonly MethodInfo PortraitAt = AccessTools.Method(Portraits.PropertyType, "PortraitMemberAt");
    private static readonly FieldInfo Mouse = AccessTools.Field(Player, "Mouse");

    // World normally fills these rows only for selected or inspected characters.
    // Use its normal detail builder on a private copy, including while paused.
    private static readonly MethodInfo Copy = AccessTools.Method(typeof(CharacterSnapshot), "Copy");
    private static readonly MethodInfo Facts = AccessTools.Method(typeof(World), "SharedFacts");
    private static readonly MethodInfo Viewed = AccessTools.Method(typeof(World), "Viewed");
    private static readonly ParameterInfo[] ViewParameters = Viewed.GetParameters();
    private static readonly MethodInfo Fill = AccessTools.Method(typeof(World), "FillDetails");
    private static readonly PropertyInfo PublishedId = AccessTools.Property(Viewed.ReturnType, "Id");
    private static readonly object Inspection = Activator.CreateInstance(
        AccessTools.Inner(typeof(World),"ViewedCharacter"), false, true, true, true, false)!;
    private static WorldSnapshot? cachedFrame;
    private static CharacterSnapshot? cachedPreview;

    internal static ClientSession? Session(object player) => Current.GetValue(player) as ClientSession;

    internal static CharacterSnapshot? Hover(object player)
    {
        if (Session(player) is not {} session) return null;
        if (PortraitAt.Invoke(Portraits.GetValue(player),[Mouse.GetValue(player)]) is not CharacterId id)
        {
            if (Point.Invoke(Pointer.GetValue(player), null) is not ITuple { Length: >= 6 } hit ||
                hit[5] is not CharacterId target) return null;
            id=target;
        }
        var frame=session.CurrentSnapshot;
        if (ReferenceEquals(cachedFrame,frame) && cachedPreview?.Id==id) return cachedPreview;
        foreach (var character in frame.Characters)
        {
            if (character.Id!=id) continue;
            if (character.HealthParts.Count>0 && character.Hud!=null) return character;
            if (character.Body==null && character.Hud==null) return null;
            // Remote inspection is limited to the details published by the server.
            if (session is not WorldSession local) return character;
            var world=local.World;
            var facts=Facts.Invoke(world,null);
            // Reflection requires the optional computeFought argument added in 0.43.2.
            // Keep the published snapshot if a future client changes the contract again.
            object?[] args;
            if (ViewParameters.Length==2) args=[id.Slot,facts];
            else if (ViewParameters.Length==3 && ViewParameters[2].ParameterType==typeof(bool))
                args=[id.Slot,facts,true];
            else return character;
            var subject=Viewed.Invoke(world,args);
            if (PublishedId.GetValue(subject) is not CharacterId current || current!=id) return null;
            var detail=(CharacterSnapshot)Copy.Invoke(character,null)!;
            Fill.Invoke(world,[detail,id.Slot,subject,Inspection,facts,frame.Viewer.Faction]);
            cachedFrame=frame;
            return cachedPreview=detail;
        }
        return null;
    }
}
