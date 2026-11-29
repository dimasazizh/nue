using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;

namespace Nue.Unified;

internal sealed class TimelightTerrainCache
{
    private const int Grid = 64, TilePixels = 384, Thumb = 24, AtlasSide = Grid * Thumb;
    private const int ByteCount = TilePixels * TilePixels * 4, DetailLimit = 96;
    private static readonly PixelRect CopyRegion = new(0, 0, TilePixels, TilePixels);
    internal delegate bool TileRequest(Vector4 bounds, int resolution);
    internal delegate bool TileRead(Vector4 bounds, out GpuTexture texture, out bool flipV);

    private readonly FieldInfo hostSession, hostGpu, playerSession, gpuTerrain;
    private readonly MethodInfo postChain, context, fineRect, fine;
    private readonly float extent, span;
    private readonly Dictionary<int, byte[]> tiles = [];
    private readonly HashSet<int> detailed = [];
    private readonly byte[] atlas = new byte[AtlasSide * AtlasSide * 4];
    private WorldSession? world, drawnWorld;
    private UiPainter? painter;
    private IGpuContext? copyContext;
    private IGpuReadback? staging;
    private int copying = -1, requested = -1, revision, uploaded = -1;
    private long copyFrame, requestedAt, nextRequest;
    private bool flipCopy;

    internal TimelightTerrainCache(Type host, Type player, float mapExtent)
    {
        extent = mapExtent;
        span = 2 * extent / Grid;
        hostSession = AccessTools.Field(host, "Session");
        hostGpu = AccessTools.Field(host, "Gpu");
        playerSession = AccessTools.Field(player, "Session");
        gpuTerrain = AccessTools.Field(hostGpu.FieldType, "Terrain");
        postChain = AccessTools.PropertyGetter(hostGpu.FieldType, "PostChain");
        context = AccessTools.PropertyGetter(postChain.ReturnType, "Context");
        fineRect = AccessTools.PropertyGetter(gpuTerrain.FieldType, "FineRect");
        fine = AccessTools.PropertyGetter(gpuTerrain.FieldType, "Fine");
    }

    internal void Capture(object host, TileRequest request, TileRead read, Action release)
    {
        var active = hostSession.GetValue(host) as WorldSession;
        if (copying >= 0)
        {
            if (!copyContext!.FrameCompleted(copyFrame)) return;
            if (ReferenceEquals(active, world)) Store(copying, staging!.Read(0, ByteCount).ToArray(), flipCopy);
            copying = -1;
            release();
            nextRequest = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 8;
        }

        if (!ReferenceEquals(active, world))
        {
            release();
            world = active;
            tiles.Clear();
            Array.Clear(atlas);
            revision++;
            requested = -1;
            nextRequest = 0;
            staging?.Dispose();
            staging = null;
            copyContext = null;
        }
        if (active is null || hostGpu.GetValue(host) is not {} gpu ||
            gpuTerrain.GetValue(gpu) is not {} terrain || fine.Invoke(terrain, null) is null ||
            postChain.Invoke(gpu, null) is not {} post || context.Invoke(post, null) is not IGpuContext ctx ||
            ctx.PassOpen || !ctx.Frame.Open) return;

        if (!ReferenceEquals(copyContext, ctx))
        {
            staging?.Dispose();
            staging = null;
            copyContext = ctx;
            requested = -1;
            release();
        }

        long now = Stopwatch.GetTimestamp();
        if (requested >= 0)
        {
            if (read(Bounds(requested), out var texture, out flipCopy))
            {
                staging ??= ctx.CreateReadback(ByteCount, "NUE world map tile");
                var commands = ctx.BeginNative("NUE world map snapshot");
                try
                {
                    commands.Order();
                    commands.CopyTextureToBuffer(texture, 0, 0, CopyRegion, staging.Handle, 0);
                    commands.Order();
                }
                finally { ctx.EndNative(commands); }
                copyFrame = ctx.Frame.Number;
                copying = requested;
                requested = -1;
            }
            else if (now - requestedAt >= Stopwatch.Frequency)
            {
                release();
                requested = -1;
                nextRequest = now + Stopwatch.Frequency / 2;
            }
            return;
        }

        if (now < nextRequest || fineRect.Invoke(terrain, null) is not Vector4 resident) return;
        int tile = NextTile(resident);
        if (tile < 0) return;
        if (request(Bounds(tile), TilePixels))
        {
            requested = tile;
            requestedAt = now;
        }
        else nextRequest = now + Stopwatch.Frequency / 2;
    }

    private int NextTile(Vector4 resident)
    {
        int left = Math.Clamp((int)MathF.Ceiling((resident.X + extent) / span), 0, Grid);
        int top = Math.Clamp((int)MathF.Ceiling((resident.Y + extent) / span), 0, Grid);
        int right = Math.Clamp((int)MathF.Floor((resident.Z + extent) / span), 0, Grid);
        int bottom = Math.Clamp((int)MathF.Floor((resident.W + extent) / span), 0, Grid);
        float centreX = (left + right - 1) * .5f, centreY = (top + bottom - 1) * .5f;
        float best = float.MaxValue;
        int next = -1;
        for (int y = top; y < bottom; y++)
        for (int x = left; x < right; x++)
        {
            int tile = y * Grid + x;
            float dx = x - centreX, dy = y - centreY;
            float distance = dx * dx + dy * dy;
            if (distance >= best || tiles.ContainsKey(tile)) continue;
            next = tile;
            best = distance;
        }
        return next;
    }

    private Vector4 Bounds(int tile)
    {
        float x = tile % Grid * span - extent, z = tile / Grid * span - extent;
        return new(x, z, x + span, z + span);
    }

    private void Store(int tile, byte[] pixels, bool flip)
    {
        if (flip)
        {
            int stride = TilePixels * 4;
            var row = new byte[stride];
            for (int y = 0; y < TilePixels / 2; y++)
            {
                int a = y * stride, b = (TilePixels - 1 - y) * stride;
                Buffer.BlockCopy(pixels, a, row, 0, stride);
                Buffer.BlockCopy(pixels, b, pixels, a, stride);
                Buffer.BlockCopy(row, 0, pixels, b, stride);
            }
        }
        using var buffer = new MemoryStream();
        using (var zip = new DeflateStream(buffer, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(pixels);
        tiles.Add(tile, buffer.ToArray());

        int left = tile % Grid * Thumb, top = tile / Grid * Thumb;
        for (int y = 0; y < Thumb; y++)
        for (int x = 0; x < Thumb; x++)
        {
            int source = ((y * TilePixels / Thumb + TilePixels / Thumb / 2) * TilePixels +
                x * TilePixels / Thumb + TilePixels / Thumb / 2) * 4;
            int dest = ((top + y) * AtlasSide + left + x) * 4;
            Buffer.BlockCopy(pixels, source, atlas, dest, 3);
            atlas[dest + 3] = 255;
        }
        revision++;
    }

    internal void Draw(object player, UiPainter ui, List<UiControl> controls, int index, UiRect map, UiRect clip, string name)
    {
        if (!ReferenceEquals(playerSession.GetValue(player), world)) return;
        if (!ReferenceEquals(painter, ui) || !ReferenceEquals(drawnWorld, world))
        {
            if (ReferenceEquals(painter, ui))
            {
                foreach (int tile in detailed) ui.Forget(TileName(tile));
                if (uploaded >= 0) ui.Forget(name);
            }
            painter = ui;
            drawnWorld = world;
            detailed.Clear();
            uploaded = -1;
        }
        if (tiles.Count == 0) return;
        if (uploaded != revision)
        {
            ui.SetImage(name, new RgbaImage(AtlasSide, AtlasSide, (byte[])atlas.Clone()), true);
            uploaded = revision;
        }
        Add(name, map, clip);
        float tileWidth = map.Width / Grid, tileHeight = map.Height / Grid;
        if (tileWidth < 60 || tileHeight < 60) return;

        int minX = Math.Clamp((int)MathF.Floor((clip.X - map.X) / tileWidth), 0, Grid - 1);
        int minY = Math.Clamp((int)MathF.Floor((clip.Y - map.Y) / tileHeight), 0, Grid - 1);
        int maxX = Math.Clamp((int)MathF.Floor((clip.X + clip.Width - map.X) / tileWidth), 0, Grid - 1);
        int maxY = Math.Clamp((int)MathF.Floor((clip.Y + clip.Height - map.Y) / tileHeight), 0, Grid - 1);
        var wanted = new HashSet<int>();
        for (int y = minY; y <= maxY && wanted.Count < DetailLimit; y++)
        for (int x = minX; x <= maxX && wanted.Count < DetailLimit; x++)
            if (tiles.ContainsKey(y * Grid + x)) wanted.Add(y * Grid + x);
        foreach (int tile in detailed.Where(tile => !wanted.Contains(tile)).ToArray())
        {
            ui.Forget(TileName(tile));
            detailed.Remove(tile);
        }
        int uploads = 0;
        foreach (int tile in wanted)
        {
            if (!detailed.Contains(tile))
            {
                if (uploads >= 4) continue;
                var pixels = new byte[ByteCount];
                using var compressed = new MemoryStream(tiles[tile], writable: false);
                using var zip = new DeflateStream(compressed, CompressionMode.Decompress);
                zip.ReadExactly(pixels);
                ui.SetImage(TileName(tile), new RgbaImage(TilePixels, TilePixels, pixels), true);
                detailed.Add(tile);
                uploads++;
            }
            var bounds = new UiRect(map.X + tile % Grid * tileWidth, map.Y + tile / Grid * tileHeight, tileWidth, tileHeight);
            Add(TileName(tile), bounds, bounds.Intersect(clip));
        }

        string TileName(int tile) => name + ":" + tile;
        void Add(string texture, UiRect bounds, UiRect visible)
        {
            if (visible.Width <= 0 || visible.Height <= 0) return;
            controls.Insert(index++, new(texture, "ImageBox", bounds, "", "", "", true,
                new Dictionary<string, string> { ["ImageTexture"] = texture }, default, Pickable: false, Clip: visible));
        }
    }
}
