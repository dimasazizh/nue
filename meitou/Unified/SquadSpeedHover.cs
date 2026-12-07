using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class SquadSpeedHover
{
    private const int FrameSize = 64, Frames = 16;
    private static readonly ConditionalWeakTable<object, Hover> Hovers = new();
    private static FieldInfo mouse = null!;
    private static string texture = "";

    private sealed class Hover
    {
        public int Mode = -1;
        public long Started;
    }

    internal static void Install(ModContext context)
    {
        const string atlas = "nue_squad_speed_hover.png";
        texture = UiPainter.IconTexture(UiThemes.Asset(atlas, Path.Combine(context.Folder, "gui", "gfx", "Skimsands", atlas)));
        var player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", true)!;
        mouse = AccessTools.Field(player, "Mouse");
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(typeof(SquadSpeedHover), nameof(Animate)));
    }

    private static void Animate(object __instance, List<UiControl> controls)
    {
        var hover = Hovers.GetOrCreateValue(__instance);
        int buttonIndex = controls.FindIndex(control => control.Name == "SpeedArrowRight" && control.Action == "meitou:runspeed.1");
        int iconIndex = controls.FindIndex(control => control.Name == "SpeedPanel");
        if (buttonIndex < 0 || iconIndex < 0 || mouse.GetValue(__instance) is not Vector2 pointer ||
            MyGuiPresentation.HitTest(controls, pointer.X, pointer.Y) is not { Name: "SpeedArrowRight" })
        {
            hover.Mode = -1;
            return;
        }

        var icon = controls[iconIndex];
        var (mode, caption, cycle) = icon.Properties.GetValueOrDefault("ImageName", "Run") switch
        {
            "Walk" => (0, "Walk", 1.50),
            "Jog" => (1, "Jog", 1.02),
            "Group" => (3, "Match squad speed", .94),
            _ => (2, "Run", .74)
        };
        if (hover.Mode != mode)
        {
            hover.Mode = mode;
            hover.Started = Stopwatch.GetTimestamp();
        }
        int frame = (int)(Stopwatch.GetElapsedTime(hover.Started).TotalSeconds % cycle / cycle * Frames);
        controls[iconIndex] = icon with
        {
            Skin = "",
            Type = "ImageBox",
            Pickable = false,
            Properties = new Dictionary<string, string>
            {
                ["ImageTexture"] = texture,
                ["ImageRect"] = FormattableString.Invariant($"{frame * FrameSize} {mode * FrameSize} {FrameSize} {FrameSize}")
            }
        };
        var button = controls[buttonIndex];
        controls[buttonIndex] = button with
        {
            Properties = new Dictionary<string, string>(button.Properties)
            {
                ["tooltip_type"] = "0",
                ["tooltip_text"] = NueText.Get(caption) + "\n" + NueText.Get("Left-click for the next speed. Right-click for the previous speed.")
            }
        };
    }
}
