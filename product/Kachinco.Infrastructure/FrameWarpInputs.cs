using System.Collections.Immutable;
using Kachinco.Core;
using Kachinco.Native;

namespace Kachinco.Infrastructure;

// Metadata only; pixels stay in existing native decoder caches. Stamp changes
// invalidate dimensions as well as pixels. No decoded-pixel cache is added here.
internal sealed class FrameWarpInputs(IMediaProbe probe)
{
    private readonly object gate = new();
    private readonly Dictionary<string, MediaProbeInfo> metadata = [];

    public async Task<ImmutableArray<byte>> RenderAsync(IMediaDecoder decoder, Project project,
        IReadOnlyDictionary<Guid, MediaAvailability> paths, EvaluatedVideoLayer layer,
        ImmutableArray<byte> source, int width, int height, CancellationToken token, FrameWarpBackend? backend = null)
    {
        var warp = layer.FrameWarp!;
        var original = await InspectAsync(layer.MediaAssetId, project, paths, token);
        var depth = await MapAsync(warp.DepthAssetId);
        var mask = await MapAsync(warp.MaskAssetId);
        token.ThrowIfCancellationRequested();
        var parameters = new NativeWarpParameters(warp.DepthOrigin, warp.DepthX, warp.DepthY, warp.LocalX, warp.LocalY,
            warp.SpatialX, warp.SpatialY, warp.FrequencyHz, warp.PhaseTurns);
        var pixels = backend is null
            ? NativeFrameWarp.Render(source.AsSpan(), depth.AsSpan(), mask.AsSpan(), width, height, parameters, layer.WarpSourceTicks, token)
            : backend.Render(source.AsSpan(), depth.AsSpan(), mask.AsSpan(), width, height, parameters, layer.WarpSourceTicks, token);
        return System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(pixels);

        async Task<ImmutableArray<byte>> MapAsync(Guid? id)
        {
            if (id is null) return [];
            var info = await InspectAsync(id.Value, project, paths, token);
            if (info.Width != original.Width || info.Height != original.Height)
                throw new InvalidDataException("WARP_DIMENSION_MISMATCH: source, depth and mask must have equal original dimensions.");
            return await decoder.VideoAsync(paths[id.Value].ResolvedPath!, 0, width, height, token);
        }
    }

    private async Task<MediaProbeInfo> InspectAsync(Guid id, Project project,
        IReadOnlyDictionary<Guid, MediaAvailability> paths, CancellationToken token)
    {
        if (!paths.TryGetValue(id, out var path) || !path.IsAvailable || path.ResolvedPath is null ||
            project.Assets.First(a => a.Id == id).Kind != MediaKind.Image)
            throw new InvalidDataException("WARP_INPUT_MISSING: a registered Image input is unavailable.");
        string key = path.ResolvedPath + "|" + PreviewContext.FileStamp(path.ResolvedPath);
        lock (gate) if (metadata.TryGetValue(key, out var cached)) return cached;
        var result = await probe.ProbeAsync(path.ResolvedPath, token);
        token.ThrowIfCancellationRequested();
        if (!result.Success || result.Value is not { Kind: MediaKind.Image, Width: > 0, Height: > 0 } info)
            throw new InvalidDataException("WARP_INPUT_INVALID: cannot inspect original Image dimensions.");
        lock (gate)
        {
            if (metadata.Count >= 16) metadata.Clear();
            metadata[key] = info;
        }
        return info;
    }
}
