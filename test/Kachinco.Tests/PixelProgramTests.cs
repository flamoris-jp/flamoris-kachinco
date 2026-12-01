using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flamoris.Mcp.Core;
using Kachinco.Core;
using Kachinco.Cli;
using Kachinco.Infrastructure;
using Kachinco.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kachinco.Tests;

[TestClass]
public sealed class PixelProgramTests
{
    internal static string Identity => """
        {"format":"kachinco-pixel","version":1,"source":"identity","seed":138,"inputs":[],"code":[[1,0,0,0,0,0,0,0],[4,0,0,0,0,0,0,0]],"output":1}
        """;
    private static string Constant => """
        {"format":"kachinco-pixel","version":1,"source":"constant","seed":138,"inputs":[],"code":[[0,0,0,0,0.2,0.4,0.6,1]],"output":0}
        """;
    private static string InputProgram(Guid id)
    {
        var p = JsonNode.Parse(Identity)!; p["inputs"]!.AsArray().Add(id.ToString());
        p["code"]![1]![2] = 1; return p.ToJsonString();
    }

    [TestMethod]
    public void ProgramDeviceFailureRecoversTheSameFrameAndStaysOnCpu()
    {
        using var program = new NativePixelProgram(Identity);
        byte[] source = new byte[8 * 4 * 4]; new Random(23).NextBytes(source);
        var device = new FailedPixelDevice(); int calls = 0;
        using (var backend = new FrameWarpBackend(FrameWarpPreference.Auto, (out IFrameWarpDevice? found, out string reason) =>
            { calls++; found = device; reason = "fixture"; return true; }))
        {
            CollectionAssert.AreEqual(source, backend.RenderProgram(program, source, [], [], 8, 4, 0, default));
            CollectionAssert.AreEqual(source, backend.RenderProgram(program, source, [], [], 8, 4, Fixture.T, default));
            Assert.AreEqual(1, calls); Assert.AreEqual(1, device.Attempts);
            Assert.AreEqual(2L, backend.Statistics.CpuEvaluations); Assert.AreEqual(0L, backend.Statistics.GpuEvaluations);
            Assert.AreEqual("fixture compute failure", backend.Statistics.FallbackReason);
            Assert.IsFalse(device.Disposed);
            Assert.ThrowsExactly<OperationCanceledException>(() => backend.RenderProgram(program, source, [], [], 8, 4, 0, new(true)));
        }
        Assert.IsTrue(device.Disposed);
        using var strict = new FrameWarpBackend(FrameWarpPreference.Gpu, (out IFrameWarpDevice? found, out string reason) =>
            { found = new FailedPixelDevice(); reason = "fixture"; return true; });
        Assert.ThrowsExactly<InvalidOperationException>(() => strict.RenderProgram(program, source, [], [], 8, 4, 0, default));
        Assert.AreEqual(0L, strict.Statistics.CpuEvaluations);
    }

    private sealed class FailedPixelDevice : IFrameWarpDevice
    {
        public int Attempts; public bool Disposed;
        public string DeviceName => "injected fixture, not a GPU";
        public ulong AllocatedBytes => 4096;
        public byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
            int width, int height, NativeWarpParameters parameters, long tick, CancellationToken token) => throw new NotSupportedException();
        public byte[] RenderProgram(NativePixelProgram program, ReadOnlySpan<byte> source, ReadOnlySpan<byte> one, ReadOnlySpan<byte> two,
            int width, int height, long tick, CancellationToken token)
        { Attempts++; throw new NativeWarpGpuException("fixture compute failure"); }
        public void Dispose() => Disposed = true;
    }

    [TestMethod]
    public void NativePixelPixelsValidateIdentityAlphaInstructionsInputsAndCancellation()
    {
        using var p = new NativePixelProgram(Identity);
        byte[] source = new byte[8 * 4 * 4]; new Random(138).NextBytes(source);
        source[3] = 0;
        CollectionAssert.AreEqual(source, p.Render(source, [], [], 8, 4, 0));
        using var constant = new NativePixelProgram(Constant);
        var result = constant.Render(source, [], [], 8, 4, Fixture.T);
        CollectionAssert.AreEqual(new byte[] { 51, 102, 153, 255 }, result[..4]);
        using var input = new NativePixelProgram(InputProgram(Fixture.Id(510)));
        Assert.ThrowsExactly<InvalidDataException>(() => input.Render(source, [], [], 8, 4, 0));
        CollectionAssert.AreEqual(source, input.Render(source, source, [], 8, 4, 0));
        Assert.ThrowsExactly<InvalidDataException>(() => new NativePixelProgram(Identity.Replace("\"output\":1", "\"output\":99")));
        Assert.ThrowsExactly<InvalidDataException>(() => p.Render(source, [], [], 8, 4, -1));
        Assert.ThrowsExactly<OperationCanceledException>(() => p.Render(source, [], [], 8, 4, 0, new(true)));
    }

    [TestMethod]
    public void NativeProgramCommandsAreConditionalAtomicPersistentAndProtectReferences()
    {
        var f = new Fixture(); using var session = f.Session;
        string baseline = ProjectJson.Serialize(f.Project).Value!;
        Assert.IsTrue(f.Edit(new SetClipPixelProgram(f.SequenceId, f.ClipId, Identity)).Success);
        string saved = ProjectJson.Serialize(f.Project).Value!;
        Assert.AreEqual(11, JsonNode.Parse(saved)!["schemaVersion"]!.GetValue<int>());
        Assert.AreEqual(saved, ProjectJson.Serialize(ProjectJson.Deserialize(saved).Value!).Value);
        Assert.IsFalse(f.Edit(new SetClipPixelProgram(f.SequenceId, f.AudioClipId, Identity)).Success);
        Assert.IsFalse(f.Edit(new SetClipPixelProgram(f.SequenceId, f.ClipId, "{}")).Success);
        Assert.AreEqual(saved, ProjectJson.Serialize(f.Project).Value);
        Assert.IsTrue(session.Undo().Success); Assert.AreEqual(baseline, ProjectJson.Serialize(f.Project).Value);
        Assert.IsTrue(session.Redo().Success); Assert.AreEqual(saved, ProjectJson.Serialize(f.Project).Value);
        Guid image = Fixture.Id(511);
        Assert.IsFalse(f.Edit(new SetClipPixelProgram(f.SequenceId, f.ClipId, InputProgram(image))).Success);
        Assert.IsTrue(f.Edit(new RegisterMedia(new(image, "input", "input.png", MediaKind.Image, Fixture.T)),
            new SetClipPixelProgram(f.SequenceId, f.ClipId, InputProgram(image))).Success);
        Assert.IsFalse(f.Edit(new UnregisterMedia(image)).Success);
        Assert.IsTrue(f.Edit(new SetClipPixelProgram(f.SequenceId, f.ClipId, null), new UnregisterMedia(image)).Success);
        Assert.AreEqual(baseline, ProjectJson.Serialize(f.Project).Value);
        var old = JsonNode.Parse(saved)!; old["schemaVersion"] = 10;
        Assert.IsFalse(ProjectJson.Deserialize(old.ToJsonString()).Success);
    }

    [TestMethod]
    public void ProgramUsesNativeSourceTimeAcrossSplitTrimAndSpeed()
    {
        var f = new Fixture(); using var session = f.Session;
        Assert.IsTrue(f.Edit(new SetClipPixelProgram(f.SequenceId, f.ClipId, Identity)).Success);
        long Tick(long at) { using var e = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!; return e.Evaluate(at).Value!.VideoLayers[0].WarpSourceTicks; }
        Assert.AreEqual(5 * Fixture.T, Tick(4 * Fixture.T));
        Assert.IsTrue(f.Edit(new SplitClip(f.SequenceId, f.ClipId, 3 * Fixture.T, Fixture.Id(512))).Success);
        Assert.AreEqual(5 * Fixture.T, Tick(4 * Fixture.T)); Assert.IsTrue(session.Undo().Success);
        Assert.IsTrue(f.Edit(new TrimClip(f.SequenceId, f.ClipId, Fixture.T, 2 * Fixture.T, 7 * Fixture.T)).Success);
        Assert.AreEqual(5 * Fixture.T, Tick(4 * Fixture.T)); Assert.IsTrue(session.Undo().Success);
        Assert.IsTrue(f.Edit(new SetClipSpeed(f.SequenceId, f.ClipId, 2)).Success);
        Assert.AreEqual(5 * Fixture.T, Tick(2 * Fixture.T));
    }

    [TestMethod]
    public async Task GuardedMcpProgramCommandUsesTheSharedHistory()
    {
        using var h = new McpCoreHarness(); using var grant = await h.Boundary.EnableAsync(McpPermission.Edit);
        var f = h.Fixture; var old = h.Guard();
        object Request(string? program) => new { commands = new[] { new { type = "SetClipPixelProgram", sequenceId = f.SequenceId, clipId = f.ClipId, pixelProgram = program } } };
        Assert.IsFalse((await h.Call(grant, "edit_batch", Request(Identity), old)).IsError);
        Assert.AreEqual(Identity, f.VideoClip.PixelProgram);
        Assert.IsTrue((await h.Call(grant, "edit_batch", Request(null), old)).IsError);
        Assert.IsFalse((await h.Call(grant, "undo", guard: h.Guard())).IsError);
        Assert.IsNull(f.VideoClip.PixelProgram);
    }

    [TestMethod]
    public async Task RealWasiAuthoringBuildsDifferentAlgorithmsWithoutRuntimeChanges()
    {
        string? runtime = Environment.GetEnvironmentVariable("KACHINCO_SCRIPT_TEST_RUNTIME");
        if (runtime is null) Assert.Inconclusive("Pinned WASI runtime not installed.");
        var runner = new ScriptAuthoring(runtime!);
        const string source = """
            def build(inputs):
                p = pixels()
                color = 0
                for x in range(-1, 2):
                    color = color + p.sample(p.uv + p.rgba(x / p.size.x, 0, 0, 0))
                wave = p.sin(p.time + p.uv.y * 12) * 0.02
                return p.program(p.mix(color / 3, p.rgba(wave, 0.5, 1, 1), 0.2))
            """;
        var document = await runner.RunAsync("pixel", source, new JsonObject(), 138);
        Assert.IsTrue(JsonNode.DeepEquals(document, ScriptAuthoring.Open(document.ToJsonString())));
        Assert.AreEqual(source, document["result"]!["source"]!.GetValue<string>());
        using var program = new NativePixelProgram(document["result"]!.ToJsonString());
        var path = Path.Combine(Path.GetTempPath(), "pixel-source-" + Guid.NewGuid().ToString("N") + ".png");
        var pixels = new PixelDecoder();
        var rgba = await pixels.VideoAsync(path, 0, 16, 8, default);
        var bytes = await new FfmpegImageEncoder().EncodeAsync(new(0, 0, 16, 8, rgba), 16, 8, "png", 100, default);
        await File.WriteAllBytesAsync(path, bytes);
        try
        {
            var f = new Fixture(); using var session = f.Session;
            var id = Fixture.Id(513);
            Assert.IsTrue(f.Edit(new RegisterMedia(new(id, "pixel", path, MediaKind.Image, Fixture.T)),
                new DeleteClip(f.SequenceId, f.ClipId), new DeleteCaption(f.SequenceId, f.CaptionId),
                new InsertClip(f.SequenceId, f.VideoTrackId, Fixture.Clip(f.ClipId, id, 0, Fixture.T, 8 * Fixture.T))).Success);
            var plan = ScriptAuthoringAdapters.Plan(session.GetProject(), f.SequenceId, f.ClipId, null, document);
            Assert.IsTrue(plan.Success); Assert.IsTrue(session.Execute(plan.Value!).Success);
            using var capture = new ExportFrameRenderer(pixels, preference: PreviewBackendPreference.Cpu, warpPreference: FrameWarpPreference.Cpu);
            using var e = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!;
            var frame = e.Evaluate(0).Value! with { Settings = new(16, 8, new(30, 1)) };
            var a = await capture.RenderAsync(f.Project, frame, 0, default);
            Assert.IsTrue(a.Success, string.Join(";", a.Diagnostics));
            Assert.AreEqual(1L, capture.Statistics.PixelProgram!.CpuEvaluations);
        }
        finally { File.Delete(path); }
    }

    private sealed class PixelDecoder : IMediaDecoder
    {
        public Task<ImmutableArray<byte>> VideoAsync(string path, long ticks, int width, int height, CancellationToken token)
        {
            var data = Enumerable.Repeat((byte)128, width * height * 4).ToArray();
            for (int i = 3; i < data.Length; i += 4) data[i] = 255;
            return Task.FromResult(ImmutableArray.CreateRange(data));
        }
        public Task<ImmutableArray<float>> AudioAsync(string path, long first, int frames, int rate, int channels, CancellationToken token) =>
            Task.FromResult(ImmutableArray.CreateRange(new float[frames * channels]));
    }
}
