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
    private static float worldExtent;
    private static bool claimed;
    private static TimelightTerrainCache cache = null!;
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
            var host = typeof(IMod).Assembly.GetType("Meitou.Game.GameHost", true)!;
            cache = new TimelightTerrainCache(host, player.FieldType, worldExtent);
            var gpuContext = typeof(IGpuContext).Assembly.GetType("Meitou.Game.Rendering.Gpu.GpuContext", true)!;
            context.Harmony.Patch(AccessTools.Method(gpuContext, "CreateTexture", [typeof(TextureDesc)]),
                prefix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(AllowTerrainReadback)));

            context.Harmony.Patch(AccessTools.Method(map, "MapScaleAt"),
                prefix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(EnableCityZoom)));
            context.Harmony.Patch(AccessTools.Method(map, "AddMapContent"),
                postfix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(PlaceFrame)));
            context.Harmony.Patch(AccessTools.Method(host, "DrawFrame", [typeof(int), typeof(int)]),
                postfix: new HarmonyMethod(typeof(TimelightWorldMap), nameof(CaptureTerrain))
                { priority = Priority.Last, after = ["timelight-map"] });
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

    private static T? Bind<T>(Type api, string name) where T : Delegate =>
        api.GetMethod(name, BindingFlags.Public | BindingFlags.Static)?.CreateDelegate<T>();

    private static void PlaceFrame(object __instance, string id, List<UiControl> controls)
    {
        var mode = setMode;
        if (mode is null || id != "overview") return;
        try
        {
            if (mapTabShown.Invoke(__instance, null) is not true) return;
            int index = controls.FindIndex(control => control.Name == "MapImage");
            if (index < 0) return;
            var map = controls[index];
            var visible = map.Bounds.Intersect(map.Clip ?? map.Bounds);
            if (visible.Width < 16 || visible.Height < 16) return;
            var owner = player.GetValue(__instance);
            TimelightMapMarkers.Draw(owner, controls, map.Bounds, visible, worldExtent);
            if (owner is not null && painterField.GetValue(owner) is UiPainter painter)
                cache.Draw(owner, painter, controls, index + 1, map.Bounds, visible, TextureName);
        }
        catch (Exception error)
        {
            Stop(error);
        }
    }

    private static void CaptureTerrain(object __instance)
    {
        if (setMode is null) return;
        try { cache.Capture(__instance, RequestTile, ReadTile, Release); }
        catch (Exception error) { Stop(error); }
    }

    private static void AllowTerrainReadback(ref TextureDesc __0)
    {
        if (claimed && __0.Name.StartsWith("topcam embed ", StringComparison.Ordinal))
            __0 = __0 with { Use = __0.Use | TextureUse.TransferSrc };
    }

    private static bool RequestTile(Vector4 bounds, int pixels)
    {
        if (!setMode!(Owner, true)) return false;
        claimed = true;
        if (request!(Owner, bounds, pixels, pixels)) return true;
        Release();
        return false;
    }

    private static bool ReadTile(Vector4 bounds, out GpuTexture texture, out bool flipV)
    {
        if (!getFrame!(Owner, out var result, out texture, out _, out flipV) || result != bounds) return false;
        if ((texture.Desc.Use & TextureUse.TransferSrc) == 0)
            throw new InvalidOperationException("Timelight output does not support terrain readback.");
        // Keep Timelight's output alive until the recorded GPU copy has completed.
        clearRequest!(Owner);
        return true;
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
