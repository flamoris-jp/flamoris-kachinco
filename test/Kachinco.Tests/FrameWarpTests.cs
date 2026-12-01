using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flamoris.Mcp.Core;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Kachinco.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kachinco.Tests;

[TestClass]
public sealed class FrameWarpTests
{
    private static readonly Guid ImageId = Fixture.Id(210), DepthId = Fixture.Id(211), MaskId = Fixture.Id(212);
    private static FrameWarp Warp => new(DepthId, MaskId, .5, .08, .03, .02, .01, 1, 2, .37, .1);
    private static NativeWarpParameters Parameters(FrameWarp w) => new(w.DepthOrigin, w.DepthX, w.DepthY,
        w.LocalX, w.LocalY, w.SpatialX, w.SpatialY, w.FrequencyHz, w.PhaseTurns);
    private static void Images(Fixture f, string directory = "")
    {
        var result = f.Edit(new RegisterMedia(new(ImageId, "source", Path.Combine(directory, "source.png"), MediaKind.Image, Fixture.T)),
            new RegisterMedia(new(DepthId, "depth", Path.Combine(directory, "depth.png"), MediaKind.Image, Fixture.T)),
            new RegisterMedia(new(MaskId, "mask", Path.Combine(directory, "mask.png"), MediaKind.Image, Fixture.T)),
            new DeleteClip(f.SequenceId, f.ClipId), new DeleteCaption(f.SequenceId, f.CaptionId),
            new InsertClip(f.SequenceId, f.VideoTrackId, Fixture.Clip(f.ClipId, ImageId, 0, Fixture.T, 8 * Fixture.T)));
        Assert.IsTrue(result.Success, string.Join(";", result.Diagnostics));
    }
    private static string Folder()
    {
        string directory = Path.Combine(Path.GetTempPath(), "kachinco-warp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (string name in new[] { "source", "depth", "mask" }) File.WriteAllText(Path.Combine(directory, name + ".png"), name);
        return directory;
    }
    private static byte[] Pattern(int width, int height, string name)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int at = (y * width + x) * 4;
            byte value = (byte)(name == "mask" ? (x < width / 2 ? 0 : 255) : name == "depth" ? x * 255 / Math.Max(1, width - 1) : x * 20);
            pixels[at] = value; pixels[at + 1] = name == "source" ? (byte)(y * 25) : value;
            pixels[at + 2] = value; pixels[at + 3] = 255;
        }
        return pixels;
    }

    [TestMethod]
    public void CpuPixelsAreDeterministicIdentityMaskDepthAndAlphaCorrect()
    {
        byte[] source = Pattern(8, 4, "source"), depth = Pattern(8, 4, "depth"), mask = Pattern(8, 4, "mask");
        var zero = new NativeWarpParameters(.5, 0, 0, 0, 0, 0, 0, 1, 0);
        CollectionAssert.AreEqual(source, NativeFrameWarp.Render(source, [], [], 8, 4, zero, 0));
        CollectionAssert.AreEqual(source, NativeFrameWarp.Render(source, depth, new byte[source.Length], 8, 4, Parameters(Warp), Fixture.T));
        byte[] moved = NativeFrameWarp.Render(source, depth, mask, 8, 4, Parameters(Warp), Fixture.T);
        CollectionAssert.AreEqual(moved, NativeFrameWarp.Render(source, depth, mask, 8, 4, Parameters(Warp), Fixture.T));
        Assert.IsFalse(source.SequenceEqual(moved));
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)
            CollectionAssert.AreEqual(source.Skip((y * 8 + x) * 4).Take(4).ToArray(), moved.Skip((y * 8 + x) * 4).Take(4).ToArray());
        byte[] alpha = [255, 0, 0, 255, 0, 0, 255, 0];
        byte[] sampled = NativeFrameWarp.Render(alpha, [], [], 2, 1, new(0, 0, 0, .25, 0, 0, 0, 0, .25), 0);
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255, 255, 0, 0, 128 }, sampled);
        Assert.ThrowsExactly<InvalidDataException>(() => NativeFrameWarp.Render(source, new byte[4], [], 8, 4, zero, 0));
        Assert.ThrowsExactly<IOException>(() => NativeFrameWarp.Render(source, [], [], 8, 4, zero with { FrequencyHz = double.NaN }, 0));
        Assert.ThrowsExactly<IOException>(() => NativeFrameWarp.Render(source, [], [], 8, 4, zero, -1));
        Assert.ThrowsExactly<OperationCanceledException>(() => NativeFrameWarp.Render(source, [], [], 8, 4, zero, 0, new(true)));
    }

    [TestMethod]
    public void NativeCommandsPersistConditionallyAndShareAtomicHistory()
    {
        var f = new Fixture(); using var session = f.Session; Images(f);
        string baseline = ProjectJson.Serialize(f.Project).Value!;
        Assert.AreEqual(4, JsonNode.Parse(baseline)!["schemaVersion"]!.GetValue<int>());
        long revision = session.GetProject().Revision;
        Assert.IsTrue(session.Execute(new([new SetClipFrameWarp(f.SequenceId, f.ClipId, Warp)], revision, true)).Success);
        Assert.AreEqual(baseline, ProjectJson.Serialize(f.Project).Value);
        Assert.IsTrue(f.Edit(new SetClipFrameWarp(f.SequenceId, f.ClipId, Warp)).Success);
        string saved = ProjectJson.Serialize(f.Project).Value!;
        Assert.AreEqual(10, JsonNode.Parse(saved)!["schemaVersion"]!.GetValue<int>());
        Assert.AreEqual(saved, ProjectJson.Serialize(ProjectJson.Deserialize(saved).Value!).Value);
        Assert.IsFalse(f.Edit(new UnregisterMedia(DepthId)).Success);
        Assert.IsFalse(f.Edit(new UnregisterMedia(MaskId)).Success);
        foreach (var invalid in new[] { Warp with { DepthX = double.NaN }, Warp with { LocalY = .251 },
            Warp with { FrequencyHz = -1 }, Warp with { DepthAssetId = null }, Warp with { MaskAssetId = f.WavId },
            Warp with { MaskAssetId = Guid.NewGuid() }, Warp with { DepthAssetId = Guid.Empty } })
            Assert.IsFalse(f.Edit(new SetClipFrameWarp(f.SequenceId, f.ClipId, invalid)).Success);
        Assert.IsFalse(f.Edit(new SetClipFrameWarp(f.SequenceId, f.AudioClipId, Warp)).Success);
        Assert.AreEqual(saved, ProjectJson.Serialize(f.Project).Value);
        Assert.IsTrue(f.Edit(new SetClipProperties(f.SequenceId, f.ClipId, true, ClipAppearance.Default with { Opacity = .5 }, AudioProperties.Default)).Success);
        Assert.AreEqual(Warp, f.VideoClip.FrameWarp);
        Assert.IsTrue(session.Undo().Success); Assert.AreEqual(saved, ProjectJson.Serialize(f.Project).Value);
        Assert.IsTrue(session.Undo().Success); Assert.AreEqual(baseline, ProjectJson.Serialize(f.Project).Value);
        Assert.IsTrue(session.Redo().Success); Assert.AreEqual(saved, ProjectJson.Serialize(f.Project).Value);
        var unknown = JsonNode.Parse(saved)!;
        unknown["project"]!["sequences"]![0]!["tracks"]![0]!["clips"]![0]!["frameWarp"]!["shader"] = "untrusted";
        Assert.IsFalse(ProjectJson.Deserialize(unknown.ToJsonString()).Success);
        unknown = JsonNode.Parse(saved)!; unknown["schemaVersion"] = 9;
        Assert.IsFalse(ProjectJson.Deserialize(unknown.ToJsonString()).Success);
        Assert.IsTrue(f.Edit(new SetClipFrameWarp(f.SequenceId, f.ClipId, null)).Success);
        Assert.AreEqual(baseline, ProjectJson.Serialize(f.Project).Value);
    }

    [TestMethod]
    public void NativeSourceClockPreservesSplitTrimAndSpeedPhase()
    {
        var f = new Fixture(); using var session = f.Session; Images(f);
        Assert.IsTrue(f.Edit(new SetClipFrameWarp(f.SequenceId, f.ClipId, Warp)).Success);
        using var before = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!;
        var initial = before.Evaluate(4 * Fixture.T).Value!.VideoLayers[0];
        Assert.AreEqual(0, initial.SourceTicks); Assert.AreEqual(5 * Fixture.T, initial.WarpSourceTicks);
        Assert.AreEqual(Warp, initial.FrameWarp);
        Assert.IsTrue(f.Edit(new SplitClip(f.SequenceId, f.ClipId, 3 * Fixture.T, Fixture.Id(213))).Success);
        using (var split = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!)
            Assert.AreEqual(initial.WarpSourceTicks, split.Evaluate(4 * Fixture.T).Value!.VideoLayers[0].WarpSourceTicks);
        Assert.IsTrue(session.Undo().Success);
        Assert.IsTrue(f.Edit(new TrimClip(f.SequenceId, f.ClipId, Fixture.T, 2 * Fixture.T, 7 * Fixture.T)).Success);
        using (var trim = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!)
            Assert.AreEqual(initial.WarpSourceTicks, trim.Evaluate(4 * Fixture.T).Value!.VideoLayers[0].WarpSourceTicks);
        Assert.IsTrue(session.Undo().Success);
        Assert.IsTrue(f.Edit(new SetClipSpeed(f.SequenceId, f.ClipId, 2)).Success);
        using var speed = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!;
        Assert.AreEqual(initial.WarpSourceTicks, speed.Evaluate(2 * Fixture.T).Value!.VideoLayers[0].WarpSourceTicks);
    }

    [TestMethod]
    public async Task TypedMcpAppliesClearsAndUndoesWithExistingGuards()
    {
        using var h = new McpCoreHarness(); Images(h.Fixture);
        using var grant = await h.Boundary.EnableAsync(McpPermission.Edit);
        var f = h.Fixture;
        var descriptor = JsonSerializer.SerializeToElement(Warp, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        object Request(object? warp) => new { commands = new[] { new { type = "SetClipFrameWarp", sequenceId = f.SequenceId, clipId = f.ClipId, frameWarp = warp } } };
        var stale = h.Guard();
        Assert.IsFalse((await h.Call(grant, "edit_batch", Request(descriptor), stale)).IsError);
        Assert.AreEqual(Warp, f.VideoClip.FrameWarp);
        Assert.IsTrue((await h.Call(grant, "edit_batch", Request(null), stale)).IsError);
        Assert.IsFalse((await h.Call(grant, "undo", guard: h.Guard())).IsError);
        Assert.IsNull(f.VideoClip.FrameWarp);
        Assert.IsFalse((await h.Call(grant, "redo", guard: h.Guard())).IsError);
        Assert.AreEqual(Warp, f.VideoClip.FrameWarp);
        Assert.IsFalse((await h.Call(grant, "edit_batch", Request(null), h.Guard())).IsError);
        Assert.IsNull(f.VideoClip.FrameWarp);
    }

    [TestMethod]
    public async Task SharedPreviewExportRejectMismatchedInputsAndCacheMapDependencies()
    {
        string directory = Folder();
        try
        {
            var f = new Fixture(); using var session = f.Session; Images(f, directory);
            Assert.IsTrue(f.Edit(new SetClipFrameWarp(f.SequenceId, f.ClipId, Warp)).Success);
            using var evaluator = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!;
            var frame = evaluator.Evaluate(Fixture.T).Value! with { Settings = new(8, 4, new(30, 1)) };
            var probe = new Probe(); var decoder = new Decoder(); var renderer = new SharedFrameRenderer(decoder, warpProbe: probe);
            var preview = await renderer.RenderPreviewAsync(f.Project, frame, PreviewQuality.Full, default);
            var export = await renderer.RenderAsync(f.Project, frame, 30, default);
            Assert.IsTrue(preview.Success, string.Join(";", preview.Diagnostics));
            Assert.IsTrue(export.Success, string.Join(";", export.Diagnostics));
            CollectionAssert.AreEqual(preview.Value!.Rgba8.ToArray(), export.Value!.Rgba8.ToArray());
            Assert.AreEqual(3, probe.Calls); // Repeated frames retain only input metadata.
            byte[] expected = NativeFrameWarp.Render(Pattern(8, 4, "source"), Pattern(8, 4, "depth"), Pattern(8, 4, "mask"),
                8, 4, Parameters(Warp), 2 * Fixture.T);
            CollectionAssert.AreEqual(expected, export.Value.Rgba8.ToArray());
            var context = PreviewContext.Create(session.GetProject(), f.SequenceId).Value!;
            using var contextEvaluator = context.Evaluator;
            string key = context.VideoKey(Fixture.T, PreviewQuality.Full);
            File.AppendAllText(Path.Combine(directory, "mask.png"), "new");
            Assert.AreNotEqual(key, context.VideoKey(Fixture.T, PreviewQuality.Full));
            string beforeRelink = context.WindowKey(0, 4 * Fixture.T);
            Assert.IsTrue(f.Edit(new RelinkMedia(MaskId, Path.Combine(directory, "depth.png"), Fixture.T)).Success);
            var relink = PreviewContext.Create(session.GetProject(), f.SequenceId).Value!;
            using var relinkEvaluator = relink.Evaluator;
            Assert.AreNotEqual(beforeRelink, relink.WindowKey(0, 4 * Fixture.T));
            var mismatch = await new SharedFrameRenderer(decoder, warpProbe: new Probe { Mismatch = true })
                .RenderAsync(f.Project, frame, 30, default);
            Assert.IsFalse(mismatch.Success); Assert.IsTrue(mismatch.Diagnostics[0].Message.Contains("WARP_DIMENSION_MISMATCH"));
            File.Delete(Path.Combine(directory, "depth.png"));
            var missing = await renderer.RenderAsync(f.Project, frame, 30, default);
            Assert.IsFalse(missing.Success); Assert.IsTrue(missing.Diagnostics[0].Message.Contains("WARP_INPUT_MISSING"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public async Task RealImagePreviewExportAndClipDownloadUseTheSameWarpInputs()
    {
        string directory = Folder();
        try
        {
            foreach (string name in new[] { "source", "depth", "mask" }) File.Delete(Path.Combine(directory, name + ".png"));
            await StillImageTests.Run(["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=32x32", "-frames:v", "1", "-threads", "1", Path.Combine(directory, "source.png")]);
            foreach (string name in new[] { "depth", "mask" })
                await StillImageTests.Run(["-v", "error", "-f", "lavfi", "-i", "color=white:s=32x32", "-frames:v", "1", "-threads", "1", Path.Combine(directory, name + ".png")]);
            var f = new Fixture(); using var session = f.Session; Images(f, directory);
            Assert.IsTrue(f.Edit(new DeleteClip(f.SequenceId, f.AudioClipId),
                new TrimClip(f.SequenceId, f.ClipId, 0, 0, Fixture.T / 10), new SetSequenceDuration(f.SequenceId, Fixture.T / 10),
                new SetClipFrameWarp(f.SequenceId, f.ClipId, Warp)).Success);
            string saved = ProjectJson.Serialize(f.Project).Value!;
            Assert.IsTrue(session.ReplaceProject(ProjectJson.Deserialize(saved).Value).Success);
            using var evaluation = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!;
            var middle = evaluation.Evaluate(Fixture.T / 30).Value!;
            using var decoder = new FfmpegMediaDecoder();
            var renderer = new SharedFrameRenderer(decoder);
            using var exportRenderer = new ExportFrameRenderer(decoder, preference: PreviewBackendPreference.Cpu);
            var preview = await renderer.RenderPreviewAsync(f.Project, middle, PreviewQuality.Full, default);
            var exportFrame = await exportRenderer.RenderAsync(f.Project, middle, 1, default);
            Assert.IsTrue(preview.Success); Assert.IsTrue(exportFrame.Success);
            CollectionAssert.AreEqual(preview.Value!.Rgba8.ToArray(), exportFrame.Value!.Rgba8.ToArray());
            long priorFrames = exportRenderer.Statistics.CpuFrames;
            var result = await new SnapshotExportService(exportRenderer, new SharedAudioRenderer(decoder), new FfmpegEncodingBackend(),
                new(null, VideoEncoderPreference.Cpu)).ExportAsync(session.GetProject(),
                new(Guid.NewGuid(), f.SequenceId, Path.Combine(directory, "warp.mp4"), ExportPreset.YoutubeH264AacMp4), null, default);
            Assert.AreEqual(ExportStage.Completed, result.Stage, string.Join(";", result.Diagnostics));
            Assert.AreEqual(3, result.Metrics!.Composition!.CpuFrames - priorFrames);
            using var admission = new SemaphoreSlim(1, 1);
            using var download = new ClipDownloadStore(admission);
            var started = JsonSerializer.SerializeToElement(download.Begin(session.GetProject(), session.DocumentToken, null,
                new(f.SequenceId, f.ClipId, DurationTicks: Fixture.T / 30, Quality: PreviewQuality.Quarter)));
            Guid id = started.GetProperty("downloadId").GetGuid();
            await download.Completion;
            var ready = JsonSerializer.SerializeToElement(download.Status(id, session.GetProject(), session.DocumentToken, null));
            Assert.AreEqual("ready", ready.GetProperty("state").GetString(), ready.ToString());
            File.AppendAllText(Path.Combine(directory, "mask.png"), "changed");
            var changed = Assert.ThrowsExactly<McpFault>(() => download.Status(id, session.GetProject(), session.DocumentToken, null));
            Assert.IsTrue(changed.Message.Contains("source_changed"));
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class Decoder : IMediaDecoder
    {
        public Task<ImmutableArray<byte>> VideoAsync(string path, long tick, int width, int height, CancellationToken token) =>
            Task.FromResult(ImmutableArray.CreateRange(Pattern(width, height, Path.GetFileNameWithoutExtension(path))));
        public Task<ImmutableArray<float>> AudioAsync(string path, long tick, int count, int rate, int channels, CancellationToken token) =>
            throw new AssertFailedException("Frame-only test.");
    }
    private sealed class Probe : IMediaProbe
    {
        public bool Mismatch { get; init; }
        public int Calls { get; private set; }
        public Task<Result<MediaProbeInfo>> ProbeAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Result<MediaProbeInfo>.Ok(new(path, MediaKind.Image, Fixture.T, null, null,
                Mismatch && path.EndsWith("depth.png", StringComparison.Ordinal) ? 4 : 8, 4, null, [])));
        }
    }
}
