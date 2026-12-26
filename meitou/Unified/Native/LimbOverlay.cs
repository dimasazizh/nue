using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static class LimbInput
    {
        internal static readonly FieldInfo Held=AccessTools.Field(Inventory.PropertyType,"Held");
        internal static readonly MethodInfo Toggle=AccessTools.Method(Inventory.PropertyType,"ToggleLimbs");
        internal static readonly MethodInfo Spot=AccessTools.Method(Inventory.PropertyType,"Spot");
        internal static readonly PropertyInfo Shows=AccessTools.Property(Spot.ReturnType,"Shows");
        internal static readonly PropertyInfo Textures=AccessTools.Property(PlayerType,"UiTextures");
        private static readonly Type Windows = NativeHud.Ui("Hud.MeitouInventoryWindows");
        private static readonly Type Canvas = NativeHud.Ui("Kit.KitCanvas");
        private static readonly List<(UiRect, float, float)> NoGrids = new();
        internal static readonly MethodInfo Icon = ResolveIcon();
        private static readonly bool UsesSlotGrids = Icon.GetParameters().Length == 6;

        private static MethodInfo ResolveIcon()
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.ExactBinding;
            var method = Windows.GetMethod("DrawItemIcon", flags, null,
                [Canvas, PlayerType, Textures.PropertyType, typeof(UiControl), NoGrids.GetType(), typeof(float)], null)
                ?? Windows.GetMethod("DrawItemIcon", flags, null,
                    [Canvas, Textures.PropertyType, typeof(UiControl)], null);
            return method?.ReturnType == typeof(void) ? method :
                throw new MissingMethodException(Windows.FullName, "DrawItemIcon");
        }

        // NUE paints individual icons outside the native slot grid pass.
        internal static void DrawIcon(object canvas, object player, object? textures, UiControl icon, float scale) =>
            Icon.Invoke(null, UsesSlotGrids
                ? [canvas, player, textures, icon, NoGrids, scale]
                : [canvas, textures, icon]);
    }

    private static void DrawLimbs(object canvas,object player,CharacterSnapshot owner,IReadOnlyList<UiControl> controls,float s)
    {
        var windows=Inventory.GetValue(player);
        var held=LimbInput.Held.GetValue(windows);
        var painter=Renderer.GetValue(canvas);
        for(int i=0;i<4;i++)
        {
            string key=EquipmentLayout.Limbs[i];
            if (controls.FirstOrDefault(c=>c.Name==key) is not {} slot) continue;
            var rect=slot.Bounds;
            bool enabled=slot.Properties.GetValueOrDefault("State")!="disabled";
            bool compatible=enabled && held!=null && LimbInput.Shows.GetValue(
                LimbInput.Spot.Invoke(windows,[ItemOwner.Of(owner.Id),key,slot,new Vector2(rect.X,rect.Y),held])) is true;
            var border=compatible ? new Vector4(.58f,1,.38f,1) : enabled ?
                new Vector4(1,.76f,.34f,1) : new Vector4(.65f,.62f,.56f,.8f);
            var fill=compatible ? new Vector4(.18f,.45f,.14f,.52f) : new Vector4(.08f,.065f,.045f,.56f);
            Meter.Invoke(painter,[rect,fill,3*s,border,(compatible?3:1.5f)*s,0f]);
            if (compatible && GearFx) eligibleSlots.Add((rect,s));
            else if (HoverFx)
            {
                var pointer=(Vector2)Pointer.GetValue(Input.GetValue(canvas))!;
                Glow(canvas,rect,Gold,Fade("limb/"+key,rect.Contains(pointer.X,pointer.Y)?1:0,140),s);
            }
            var label=rect with {X=rect.X-5*s,Y=rect.Y-17*s,Width=rect.Width+10*s,Height=16*s};
            Meter.Invoke(painter,[label,new Vector4(.05f,.04f,.03f,.86f),2*s,null,1f,0f]);
            Caption(canvas,i switch {0=>"L Arm",1=>"R Arm",2=>"L Leg",_=>"R Leg"},label,13*s);
        }
        foreach(var c in controls)
            if (c.Name.EndsWith("-icon",StringComparison.Ordinal) && !flights.ContainsKey(c.Name[..^5]))
                LimbInput.DrawIcon(canvas,player,LimbInput.Textures.GetValue(player),c,s);
    }
}
