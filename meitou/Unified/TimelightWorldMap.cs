using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class TimelightWorldMap
{
    private const string Owner = "nue.unified";
    private const string TextureName = "nue:timelight-world-map";

    private delegate bool SetMode(string owner, bool enabled);
    private delegate bool RequestFrame(string owner, Vector4 worldBounds, int width, int height);
    private delegate bool GetFrame(string owner, out Vector4 worldBounds, out GpuTexture texture,
        out SampledTexture sampled, out bool flipV);

    private static RequestFrame? request;
    private static GetFrame? getFrame;
    private static Action<string>? clearRequest;
    private static SetMode? setMode;
    private static FieldInfo player = null!, painterField = null!;
    private static MethodInfo mapTabShown = null!;
    private static FieldInfo mapView = null!;
    private static PropertyInfo maxZoom = null!;
    private static MethodInfo mapScale = null!;
    private static float worldExtent;
    private static bool claimed;
    private static Action<string>? log;

    internal static void Install(ModContext context)
    {
        var api = AccessTools.TypeByName("TimeLightMap.Embedding");
        if (api is null) return;
        try
        {
            if (api.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetRawConstantValue() is not 1)
                return;
            var mode = Bind<SetMode>(api, "TrySetEmbeddedMode");
            request = Bind<RequestFrame>(api, "TryRequestFrame");
            getFrame = Bind<GetFrame>(api, "TryGetFrame");
            clearRequest = Bind<Action<string>>(api, "ClearRequest");
            if (mode is null || request is null || getFrame is null || clearRequest is null) return;

            var map = typeof(IMod).Assembly.GetType("Meitou.Game.Ui.WorldMap", true)!;
            player = AccessTools.Field(map, "<player>P");
            painterField = AccessTools.Field(player.FieldType, "UiPainter");
            mapTabShown = AccessTools.PropertyGetter(map, "MapTabShown");
            worldExtent = Convert.ToSingle(AccessTools.Field(map, "MapExtent").GetRawConstantValue());
            if (worldExtent <= 0) return;
            setMode = mode;
            log = message => context.Log(message);
            mapView = AccessTools.Field(map, "_mapView");
            maxZoom = AccessTools.Property(mapView.FieldType, "MaxZoom");
            mapScale = AccessTools.PropertyGetter(map, "MapScale");
            context.Harmony.Patch(AccessTools.Method(map, "MapScaleAt"),
                prefix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(EnableCityZoom)));
            context.Harmony.Patch(AccessTools.Method(map, "MapWheel"),
                prefix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(ScaleWheelStep)));
            context.Harmony.Patch(AccessTools.Method(map, "AddMapContent"),
                postfix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(PlaceFrame)));
            TimelightMapMarkers.InstallCustomMarkers(context, map, player, mapView);
            context.Harmony.Patch(AccessTools.Method(map, "UpdateMap"),
                postfix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(ClearOnClose)));
        }
        catch (Exception error)
        {
            Stop(error);
            if (log is null) context.Log($"Timelight map embedding unavailable: {error.GetBaseException().Message}");
        }
    }

    private static void EnableCityZoom(object __instance)
    {
        if (mapView.GetValue(__instance) is {} view && maxZoom.GetValue(view) is float limit && limit < 256f)
            maxZoom.SetValue(view, 256f);
    }

    private static void ScaleWheelStep(object __instance, ref float steps)
    {
        // Native wheel steps are additive. Increase the step at close zoom to keep it usable.
        if (mapScale.Invoke(__instance, null) is float scale && float.IsFinite(scale) && scale > 1f)
            steps *= scale;
    }

    private static T? Bind<T>(Type api, string name) where T : Delegate =>
        api.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?.CreateDelegate<T>();

    private static void PlaceFrame(object __instance, string id, List<UiControl> controls)
    {
        var mode = setMode;
        if (mode is null || id != "overview") return;
        try
        {
            if (mapTabShown.Invoke(__instance, null) is not true) { Release(); return; }
            int index = controls.FindIndex(control => control.Name == "MapImage");
            if (index < 0) { Release(); return; }
            var map = controls[index];
            var visible = map.Bounds.Intersect(map.Clip ?? map.Bounds);
            if (visible.Width < 16 || visible.Height < 16) { Release(); return; }
            float worldWidth = 2 * worldExtent;
            TimelightMapMarkers.Draw(player.GetValue(__instance), controls, map.Bounds, visible, worldExtent);
            float ToWorld(float point, float origin, float size) => (point - origin) / size * worldWidth - worldExtent;
            var wanted = new Vector4(ToWorld(visible.X, map.Bounds.X, map.Bounds.Width),
                ToWorld(visible.Y, map.Bounds.Y, map.Bounds.Height),
                ToWorld(visible.X + visible.Width, map.Bounds.X, map.Bounds.Width),
                ToWorld(visible.Y + visible.Height, map.Bounds.Y, map.Bounds.Height));
            // Timelight may become ready after NUE loads, or reset and revoke its claim.
            if (!mode(Owner, true)) { Release(); return; }
            claimed = true;
            if (!request!(Owner, wanted, (int)MathF.Round(visible.Width), (int)MathF.Round(visible.Height)))
            {
                Release();
                return;
            }
            if (!getFrame!(Owner, out var rendered, out var texture, out var sampled, out bool flipV) ||
                !float.IsFinite(rendered.X) || !float.IsFinite(rendered.Y) ||
                !float.IsFinite(rendered.Z) || !float.IsFinite(rendered.W) ||
                rendered.Z <= rendered.X || rendered.W <= rendered.Y) return;

            // Reposition a completed frame using its rendered bounds so panning never moves the live image away from its map markers.
            var bounds = new UiRect(
                map.Bounds.X + (rendered.X + worldExtent) / worldWidth * map.Bounds.Width,
                map.Bounds.Y + (rendered.Y + worldExtent) / worldWidth * map.Bounds.Height,
                (rendered.Z - rendered.X) / worldWidth * map.Bounds.Width,
                (rendered.W - rendered.Y) / worldWidth * map.Bounds.Height);
            var clip = visible.Intersect(bounds);
            if (clip.Width <= 0 || clip.Height <= 0 ||
                painterField.GetValue(player.GetValue(__instance)) is not UiPainter painter) return;
            painter.SetTexture(TextureName, texture, sampled);
            controls.Insert(index + 1, new(TextureName, "ImageBox", bounds, "", "", "", true,
                new Dictionary<string, string> { ["ImageTexture"] = TextureName, ["ImageFlipV"] = flipV ? "true" : "false" },
                default, Pickable: false, Clip: clip));
        }
        catch (Exception error)
        {
            Stop(error);
        }
    }

    private static void ClearOnClose(object __instance)
    {
        if (!claimed) return;
        try
        {
            if (mapTabShown.Invoke(__instance, null) is not true) Release();
        }
        catch (Exception error) { Stop(error); }
    }

    private static void Release()
    {
        if (!claimed) return;
        claimed = false;
        try { clearRequest!(Owner); }
        finally { setMode!(Owner, false); }
    }

    private static void Stop(Exception error)
    {
        try { Release(); } catch (Exception) { }
        setMode = null;
        log?.Invoke($"Timelight map embedding unavailable: {error.GetBaseException().Message}");
    }
}
