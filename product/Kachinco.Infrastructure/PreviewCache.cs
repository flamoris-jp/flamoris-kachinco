using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Flamoris.Logging;
using Kachinco.Core;

namespace Kachinco.Infrastructure;

public enum PreviewQuality { Full = 1, Half = 2, Quarter = 4 }
public sealed record CacheStatistics(long Bytes, int Entries, long Hits, long Misses, long Evictions);

// WPF-owned immutable presentation objects only; decoded frame/PCM authority is native.
// Entry and byte bounds both apply, including zero-size values.
public sealed class PresentationObjectCache<T>(long byteLimit, int entryLimit = 256)
{
    private readonly object gate = byteLimit >= 0 && entryLimit >= 0 ? new() : throw new ArgumentOutOfRangeException(nameof(byteLimit));
    private readonly Dictionary<string, LinkedListNode<(string Key, T Value, long Size)>> entries = [];
    private readonly LinkedList<(string Key, T Value, long Size)> lru = new();
    private long bytes, hits, misses, evictions;
    public CacheStatistics Statistics { get { lock (gate) return new(bytes, entries.Count, hits, misses, evictions); } }
    public bool TryGet(string key, out T value)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(key, out var node)) { misses++; value = default!; return false; }
            hits++; lru.Remove(node); lru.AddFirst(node); value = node.Value.Value; return true;
        }
    }
    public void Put(string key, T value, long size)
    {
        if (size < 0) throw new ArgumentOutOfRangeException(nameof(size));
        lock (gate)
        {
            if (entries.Remove(key, out var old)) { bytes -= old.Value.Size; lru.Remove(old); }
            if (size > byteLimit || entryLimit <= 0) return;
            while (entries.Count >= entryLimit || bytes > byteLimit - size)
            {
                var last = lru.Last!; bytes -= last.Value.Size; entries.Remove(last.Value.Key); lru.RemoveLast(); evictions++;
            }
            entries.Add(key, lru.AddFirst((key, value, size))); bytes += size;
        }
    }
    public void Clear() { lock (gate) { entries.Clear(); lru.Clear(); bytes = 0; } }
}

public sealed class PreviewContext
{
    public ProjectSnapshot Snapshot { get; }
    public TimelineEvaluator Evaluator { get; }
    public Project Project => Evaluator.Project;
    public Sequence Sequence => Evaluator.Sequence;
    public string? ProjectPath { get; }
    private readonly Dictionary<Guid, MediaAsset> assets;
    private readonly Dictionary<Guid, string?> paths;
    private readonly Dictionary<Guid, string> initialMediaKeys;
    private PreviewContext(ProjectSnapshot snapshot, TimelineEvaluator evaluator, string? path)
    {
        Snapshot = snapshot; Evaluator = evaluator; ProjectPath = path;
        assets = Project.Assets.ToDictionary(a => a.Id);
        paths = MediaReferenceResolver.Inspect(Project, path).ToDictionary(p => p.MediaAssetId, p => p.ResolvedPath);
        initialMediaKeys = assets.Keys.ToDictionary(id => id, MediaKey);
    }
    public static Result<PreviewContext> Create(ProjectSnapshot snapshot, Guid sequenceId, string? projectPath = null)
    {
        if (snapshot.Project is null) return Result<PreviewContext>.Fail(Diagnostic.Error("PROJECT_REQUIRED", "Create a project first."));
        var evaluator = TimelineEvaluator.Create(snapshot.Project, sequenceId);
        return evaluator.Success ? Result<PreviewContext>.Ok(new(snapshot, evaluator.Value!, projectPath)) : new(null, evaluator.Diagnostics);
    }
    public string MediaKey(Guid id) => Hash(new { Asset = assets[id], Path = paths[id], Stamp = FileStamp(paths[id]), MaskStamp = FileStamp(ResolveMaskPath(assets[id])) });
    private string? ResolveMaskPath(MediaAsset asset) => asset.MaskSourcePath is null ? null : Path.IsPathFullyQualified(asset.MaskSourcePath)
        ? asset.MaskSourcePath : ProjectPath is null ? null : Path.GetFullPath(asset.MaskSourcePath, Path.GetDirectoryName(Path.GetFullPath(ProjectPath))!);
    public static string FileStamp(string? path)
    {
        if (path is null) return "unresolved";
        try { var f = new FileInfo(path); return f.Exists ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : "missing"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "unavailable"; }
    }
    public string VideoKey(long tick, PreviewQuality quality)
    {
        var f = Evaluator.Evaluate(tick);
        if (!f.Success) throw new ArgumentOutOfRangeException(nameof(tick));
        return Hash(new { Sequence.Id, f.Value!.Tick, f.Value.Settings, quality,
            f.Value.VideoLayers, f.Value.Captions, Media = f.Value.VideoLayers
                .SelectMany(l => VideoMediaIds(l.MediaAssetId, l.FrameWarp, l.PixelProgram)).Distinct().Select(MediaKey).ToArray() });
    }
    public string AudioKey(long first, int count)
    {
        long start = TimelineTime.SampleToTicks(first, 48000);
        long end = Math.Min(Sequence.DurationTicks, TimelineTime.SampleToTicks(first + count, 48000));
        var plan = Evaluator.EvaluateAudioRange(start, end - start);
        if (!plan.Success) throw new ArgumentOutOfRangeException(nameof(first));
        return Hash(new { Sequence.Id, first, count, Layers = plan.Value,
            Audio = plan.Value.Select(l => Sequence.Tracks.SelectMany(t => t.Clips).First(c => c.Id == l.ClipId).Audio).ToArray(),
            Media = plan.Value.Select(l => MediaKey(l.MediaAssetId)).ToArray() });
    }
    // Conservative intersection signature for the device queue plus in-flight forward work.
    public string WindowKey(long start, long end)
    {
        return Hash(new { ProjectId = Project.Id, SequenceId = Sequence.Id, Sequence.Settings, Sequence.DurationTicks,
            Tracks = Sequence.Tracks.Where(t => t.Enabled && (t.Clips.Any(c => c.Enabled && c.StartTicks < end && c.EndTicks > start) ||
                t.Captions.Any(c => c.Enabled && c.StartTicks < end && c.StartTicks + c.DurationTicks > start))).Select(t => new { t.Id, t.Kind,
                Clips = t.Clips.Where(c => c.Enabled && c.StartTicks < end && c.EndTicks > start)
                    .Select(c => new { Clip = c, Media = VideoMediaIds(c.MediaAssetId, c.FrameWarp, c.PixelProgram)
                        .Select(id => initialMediaKeys[id]).ToArray() }).ToArray(),
                Captions = t.Captions.Where(c => c.Enabled && c.StartTicks < end && c.StartTicks + c.DurationTicks > start).ToArray() }).ToArray() });
    }
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    internal static IEnumerable<Guid> PixelInputIds(string? program)
    {
        if (program is null) yield break;
        using var d = System.Text.Json.JsonDocument.Parse(program);
        foreach (var id in d.RootElement.GetProperty("inputs").EnumerateArray()) yield return id.GetGuid();
    }
    internal static IEnumerable<Guid> VideoMediaIds(Guid source, FrameWarp? warp, string? pixelProgram = null)
    {
        yield return source;
        foreach (var id in PixelInputIds(pixelProgram)) yield return id;
        if (warp?.DepthAssetId is { } depth) yield return depth;
        if (warp?.MaskAssetId is { } mask) yield return mask;
    }
}

public interface IInteractivePreviewSource
{
    ValueTask<Result<RenderedVideoFrame>> FrameAsync(PreviewContext context, long tick, PreviewQuality quality, bool forward, CancellationToken token);
    ValueTask<Result<RenderedAudioBlock>> AudioAsync(PreviewContext context, long firstSample, int count, CancellationToken token);
    ValueTask ResetAsync(CancellationToken token = default) => ValueTask.CompletedTask;
    ValueTask SelectBackendAsync(PreviewBackendPreference preference, CancellationToken token = default) => ValueTask.CompletedTask;
}

public sealed class InteractivePreviewSource : IInteractivePreviewSource, IDisposable
{
    private readonly FrameWarpInputs warpInputs = new(new FfprobeMediaProbe());
    private readonly FrameWarpBackend warp, pixel;
    private readonly ICaptionRasterizer? captions;
    private readonly FlamorisLogger? logger;
    private readonly IMediaDecoder random;
    private IMediaDecoder video, audio;
    private readonly bool ownsVideo, ownsAudio;
    private readonly SemaphoreSlim videoGate = new(1, 1);
    private readonly PreviewRenderBackend backend;
    private bool disposed;
    public InteractivePreviewSource(ICaptionRasterizer? captions = null,
        IMediaDecoder? randomDecoder = null, IMediaDecoder? forwardVideo = null, IMediaDecoder? forwardAudio = null,
        FlamorisLogger? logger = null, PreviewBackendPreference backendPreference = PreviewBackendPreference.Cpu,
        PreviewCompositorFactory? compositorFactory = null, FrameWarpPreference warpPreference = FrameWarpPreference.Auto)
    {
        this.captions = captions; this.logger = logger;
        warp = new(warpPreference); pixel = new(warpPreference);
        random = randomDecoder ?? new FfmpegMediaDecoder();
        ownsVideo = forwardVideo is null; ownsAudio = forwardAudio is null;
        backend = new(backendPreference, compositorFactory);
        video = forwardVideo ?? CreateForwardVideo();
        audio = forwardAudio ?? new FfmpegForwardDecoder(logger: logger, role: "audio");
    }
    private FfmpegForwardDecoder CreateForwardVideo() => new(logger: logger, role: "video",
        decodePreference: backend.Diagnostics.Requested == PreviewBackendPreference.Cpu ? PreviewDecodePreference.Software : PreviewDecodePreference.D3D11);
    public PreviewBackendDiagnostics BackendDiagnostics => backend.Diagnostics;
    public PreviewDecodeDiagnostics? DecodeDiagnostics => (video as FfmpegForwardDecoder)?.DecodeDiagnostics;
    public FrameWarpStatistics WarpDiagnostics => warp.Statistics;
    public async ValueTask SelectWarpBackendAsync(FrameWarpPreference preference, CancellationToken token = default)
    {
        await videoGate.WaitAsync(token).ConfigureAwait(false);
        try { ObjectDisposedException.ThrowIf(disposed, this); warp.Select(preference); pixel.Select(preference); Frames.Clear(); }
        finally { videoGate.Release(); }
    }
    public async ValueTask SelectBackendAsync(PreviewBackendPreference preference, CancellationToken token = default)
    {
        await videoGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await backend.SelectAsync(preference, token).ConfigureAwait(false);
            if (ownsVideo) { (video as IDisposable)?.Dispose(); video = CreateForwardVideo(); }
            Frames.Clear();
        }
        finally { videoGate.Release(); }
    }
    public ValueTask ResetAsync(CancellationToken token = default) => new(Task.Run(async () =>
    {
        await videoGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await backend.ResetAsync(token).ConfigureAwait(false);
            // Preserve sticky decoder downgrade across seeks; explicit backend
            // selection recreates the decoder when the user wants to retry hardware.
            if (ownsVideo && video is FfmpegForwardDecoder videoDecoder) videoDecoder.ResetStreams();
            if (ownsAudio && audio is FfmpegForwardDecoder audioDecoder) audioDecoder.ResetStreams();
        }
        finally { videoGate.Release(); }
    }, token));
    private readonly object diagnosticsGate = new();
    private CancellationToken forwardOwner;
    private ImmutableArray<Guid> forwardClipIds = [];
    public NativePreviewCache<RenderedVideoFrame> Frames { get; } = new(96 * 1024 * 1024, NativePreviewPayload.Encode, NativePreviewPayload.Video);
    public NativePreviewCache<RenderedAudioBlock> Audio { get; } = new(8 * 1024 * 1024, NativePreviewPayload.Encode, NativePreviewPayload.Audio);
    public PreviewWorkMetrics VideoPerformance { get; } = new();
    public PreviewWorkMetrics AudioPerformance { get; } = new();
    public ValueTask<Result<RenderedVideoFrame>> FrameAsync(PreviewContext context, long tick, PreviewQuality quality, bool forward, CancellationToken token) =>
        new(Task.Run(() => FrameCoreAsync(context, tick, quality, forward, token), token));
    private async Task<Result<RenderedVideoFrame>> FrameCoreAsync(PreviewContext context, long tick, PreviewQuality quality, bool forward, CancellationToken token)
    {
        await videoGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (quality is not (PreviewQuality.Full or PreviewQuality.Half or PreviewQuality.Quarter)) throw new ArgumentOutOfRangeException(nameof(quality));
            token.ThrowIfCancellationRequested();
            long started = Stopwatch.GetTimestamp();
            string key = context.VideoKey(tick, quality);
            var frame = context.Evaluator.Evaluate(tick);
            if (!frame.Success) return new(null, frame.Diagnostics);
            if (forward && video is FfmpegForwardDecoder forwardDecoder)
            {
                var paths = MediaReferenceResolver.Inspect(context.Project, context.ProjectPath).ToDictionary(x => x.MediaAssetId);
                var requests = frame.Value!.VideoLayers.Where(layer => paths[layer.MediaAssetId].IsAvailable && paths[layer.MediaAssetId].ResolvedPath is not null)
                    .Select(layer => (paths[layer.MediaAssetId].ResolvedPath!, layer.SourceTicks));
                forwardDecoder.RetainVideoStreams(requests, frame.Value.Settings.Width / (int)quality, frame.Value.Settings.Height / (int)quality, token);
            }
            bool cacheHit = Frames.TryGet(key, out var cached);
            LogContributors(frame.Value!, forward, token, cacheHit);
            if (cacheHit) { RecordVideo(); return Result<RenderedVideoFrame>.Ok(cached); }
            var renderer = new SharedFrameRenderer(forward ? video : random, context.ProjectPath, captions, logger, backend, warpBackend: warp, pixelBackend: pixel)
                { WarpInputs = warpInputs };
            var result = await renderer.RenderPreviewAsync(context.Project, frame.Value!, quality, token);
            token.ThrowIfCancellationRequested();
            if (key != context.VideoKey(tick, quality)) return Result<RenderedVideoFrame>.Fail(Diagnostic.Error("SOURCE_CHANGED", "Media changed while decoding. Retry preview."));
            if (result.Success) Frames.Put(key, result.Value!, result.Value!.Rgba8.Length);
            else logger?.Error("preview.decoder", "Preview video request returned diagnostics", properties: FrameProperties(frame.Value!, quality,
                string.Join(",", result.Diagnostics.Select(x => x.Code))));
            RecordVideo();
            return result;

            void RecordVideo()
            {
                VideoPerformance.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, cacheHit);
                if (logger is not null && VideoPerformance.ShouldReport())
                {
                    var properties = FrameProperties(frame.Value!, quality);
                    properties["videoPreparation"] = VideoPerformance.Statistics;
                    properties["cacheBytes"] = Frames.Statistics.Bytes;
                    properties["forward"] = forward;
                    properties["renderBackend"] = BackendDiagnostics;
                    properties["decodeBackend"] = DecodeDiagnostics;
                    logger.Info("preview.performance", "Preview video preparation metrics", properties);
                }
            }
        }
        finally { videoGate.Release(); }
    }
    public ValueTask<Result<RenderedAudioBlock>> AudioAsync(PreviewContext context, long firstSample, int count, CancellationToken token) =>
        new(Task.Run(() => AudioCoreAsync(context, firstSample, count, token), token));
    private async Task<Result<RenderedAudioBlock>> AudioCoreAsync(PreviewContext context, long firstSample, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long started = Stopwatch.GetTimestamp();
        string key = context.AudioKey(firstSample, count);
        bool cacheHit = Audio.TryGet(key, out var cached);
        if (cacheHit) { RecordAudio(); return Result<RenderedAudioBlock>.Ok(cached); }
        var result = await new SharedAudioRenderer(audio, context.ProjectPath)
            .RenderAsync(context.Evaluator, firstSample, count, 48000, 2, token);
        token.ThrowIfCancellationRequested();
        if (key != context.AudioKey(firstSample, count)) return Result<RenderedAudioBlock>.Fail(Diagnostic.Error("SOURCE_CHANGED", "Media changed while decoding. Retry preview."));
        if (result.Success) Audio.Put(key, result.Value!, result.Value!.Samples.Length * 4L);
        RecordAudio();
        return result;

        void RecordAudio()
        {
            AudioPerformance.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, cacheHit);
            if (logger is not null && AudioPerformance.ShouldReport())
            {
                long start = TimelineTime.SampleToTicks(firstSample, 48000);
                long end = Math.Min(context.Sequence.DurationTicks, TimelineTime.SampleToTicks(firstSample + count, 48000));
                var layers = context.Evaluator.EvaluateAudioRange(start, end - start).Value;
                logger.Info("preview.performance", "Preview audio preparation metrics", new Dictionary<string, object?>
                {
                    ["sequenceId"] = context.Sequence.Id, ["firstSample"] = firstSample, ["sampleCount"] = count,
                    ["timelineTick"] = start, ["clipIds"] = string.Join(",", layers.Select(l => l.ClipId)),
                    ["mediaAssetIds"] = string.Join(",", layers.Select(l => l.MediaAssetId)),
                    ["audioPreparation"] = AudioPerformance.Statistics, ["cacheBytes"] = Audio.Statistics.Bytes,
                });
            }
        }
    }
    private void LogContributors(EvaluatedFrame frame, bool forward, CancellationToken token, bool cacheHit)
    {
        if (!forward) return;
        var current = frame.VideoLayers.Select(x => x.ClipId).ToImmutableArray();
        ImmutableArray<Guid> previous;
        lock (diagnosticsGate)
        {
            if (forwardOwner != token) { forwardOwner = token; forwardClipIds = []; }
            previous = forwardClipIds;
            if (previous.SequenceEqual(current)) return;
            forwardClipIds = current;
        }
        var first = frame.VideoLayers.LastOrDefault();
        logger?.Info("preview.transition", "Active preview video contributors changed", new Dictionary<string, object?>
        {
            ["timelineTick"] = frame.Tick,
            ["previousClipIds"] = string.Join(",", previous), ["clipIds"] = string.Join(",", current),
            ["activeClipId"] = first?.ClipId, ["mediaAssetId"] = first?.MediaAssetId, ["sourceTick"] = first?.SourceTicks,
            ["cache"] = cacheHit ? "hit" : "miss", ["cacheHits"] = Frames.Statistics.Hits, ["cacheMisses"] = Frames.Statistics.Misses,
        });
    }
    private static Dictionary<string, object?> FrameProperties(EvaluatedFrame frame, PreviewQuality quality, string? diagnosticCodes = null)
    {
        var first = frame.VideoLayers.LastOrDefault();
        return new()
        {
            ["sequenceId"] = frame.SequenceId, ["timelineTick"] = frame.Tick, ["quality"] = quality.ToString(),
            ["activeClipId"] = first?.ClipId, ["mediaAssetId"] = first?.MediaAssetId, ["sourceTick"] = first?.SourceTicks,
            ["diagnosticCodes"] = diagnosticCodes,
        };
    }
    public void Dispose()
    {
        // Shell joins InteractivePreview.Completion before disposing this source.
        videoGate.Wait();
        try
        {
            if (disposed) return;
            disposed = true;
            backend.Dispose(); warp.Dispose(); pixel.Dispose(); Frames.Dispose(); Audio.Dispose();
            (random as IDisposable)?.Dispose(); (video as IDisposable)?.Dispose(); (audio as IDisposable)?.Dispose();
        }
        finally { videoGate.Release(); }
    }
}
