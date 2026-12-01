using System.Collections.Immutable;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Kachinco.Native;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kachinco.Tests;

[TestClass]
public sealed class FrameWarpGpuTests
{
    private static readonly NativeWarpParameters P = new(.5, 0, 0, .03, -.01, .7, 1.3, .37, .1);
    private static byte[] Pixels(int w = 31, int h = 17)
    {
        var data = new byte[w * h * 4]; new Random(138).NextBytes(data); return data;
    }
    [TestMethod]
    public void ActualSoftwareComputeMatchesCpuAndHonorsBufferAndLifetimeContracts()
    {
        if (!NativeGpuFrameWarp.TryCreate(out var gpu, out string reason, softwareValidation: true))
        {
            if (Environment.GetEnvironmentVariable("KACHINCO_REQUIRE_WARP_GPU_TESTS") == "1") Assert.Fail(reason);
            Assert.Inconclusive(reason); return;
        }
        using var device = gpu!;
        Assert.IsTrue(device.SoftwareValidation); Assert.IsTrue(device.DeviceName.Contains("software validation"));
        byte[] source = Pixels(), depth = Pixels(), mask = Pixels();
        var p = P with { DepthX = .04, DepthY = .01 };
        foreach (long tick in new[] { 0, Fixture.T / 3, 9 * Fixture.T, long.MaxValue })
        {
            byte[] expected = NativeFrameWarp.Render(source, depth, mask, 31, 17, p, tick);
            byte[] actual = device.Render(source, depth, mask, 31, 17, p, tick);
            for (int i = 0; i < actual.Length; i++) Assert.IsTrue(Math.Abs(expected[i] - actual[i]) <= 1, $"Channel {i}");
            CollectionAssert.AreEqual(actual, device.Render(source, depth, mask, 31, 17, p, tick));
        }
        CollectionAssert.AreEqual(source, device.Render(source, depth, new byte[source.Length], 31, 17, p, 0));
        CollectionAssert.AreEqual(source, device.Render(source, [], [], 31, 17, P with { LocalX = 0, LocalY = 0 }, 0));
        Assert.ThrowsExactly<InvalidDataException>(() => device.Render(source, [], [1, 2], 31, 17, P, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => device.Render(source, [], [], 31, 17, P with { LocalX = double.NaN }, 0));
        Assert.ThrowsExactly<OperationCanceledException>(() => device.Render(source, [], [], 31, 17, P, 0, new(true)));
        Assert.IsTrue(device.AllocatedBytes <= 256UL * 1024 * 1024);
        device.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => device.Render(source, [], [], 31, 17, P, 0));
    }
    [TestMethod]
    public void AutoRecoversSameFrameAndStaysOnCpuWhileGpuRequiresSuccess()
    {
        byte[] source = Pixels(); byte[] expected = NativeFrameWarp.Render(source, [], [], 31, 17, P, Fixture.T);
        var fake = new Device { Fail = true }; int factories = 0;
        bool Create(out IFrameWarpDevice? device, out string reason) { factories++; device = fake; reason = ""; return true; }
        using var backend = new FrameWarpBackend(factory: Create);
        CollectionAssert.AreEqual(expected, backend.Render(source, [], [], 31, 17, P, Fixture.T, default));
        CollectionAssert.AreEqual(expected, backend.Render(source, [], [], 31, 17, P, Fixture.T, default));
        Assert.AreEqual(1, factories); Assert.AreEqual(1, fake.Calls);
        Assert.AreEqual(2, backend.Statistics.CpuEvaluations); Assert.AreEqual(0, backend.Statistics.GpuEvaluations);
        Assert.IsTrue(backend.Statistics.FallbackReason!.Contains("injected failure"));
        Assert.AreEqual(fake.AllocatedBytes, backend.Statistics.PeakPayloadBytes);
        backend.Select(FrameWarpPreference.Gpu); Assert.IsTrue(fake.Disposed);
        Assert.ThrowsExactly<InvalidOperationException>(() => backend.Render(source, [], [], 31, 17, P, Fixture.T, default));
    }
    [TestMethod]
    public void CancellationIsNotFallbackAndSuccessMetricsCountOnlyCompletedEvaluations()
    {
        using var cancel = new CancellationTokenSource(); var fake = new Device { Cancel = cancel };
        bool Create(out IFrameWarpDevice? device, out string reason) { device = fake; reason = ""; return true; }
        using var backend = new FrameWarpBackend(factory: Create); byte[] source = Pixels();
        Assert.ThrowsExactly<OperationCanceledException>(() => backend.Render(source, [], [], 31, 17, P, 0, cancel.Token));
        Assert.AreEqual(0, backend.Statistics.CpuEvaluations); Assert.AreEqual(0, backend.Statistics.GpuEvaluations);
        Assert.IsNull(backend.Statistics.FallbackReason);
        fake.Cancel = null;
        CollectionAssert.AreEqual(NativeFrameWarp.Render(source, [], [], 31, 17, P, 0), backend.Render(source, [], [], 31, 17, P, 0, default));
        Assert.AreEqual(1, backend.Statistics.GpuEvaluations); Assert.AreEqual("test compute device", backend.Statistics.DeviceName);
        backend.Select(FrameWarpPreference.Cpu);
        backend.Render(source, [], [], 31, 17, P, 0, default);
        Assert.AreEqual(1, backend.Statistics.CpuEvaluations); Assert.IsTrue(fake.Disposed);
    }
    [TestMethod]
    public void UnavailableGpuIsExplicitAndCpuPreferenceNeverCreatesADevice()
    {
        int attempts = 0;
        bool Missing(out IFrameWarpDevice? device, out string reason) { attempts++; device = null; reason = "no hardware"; return false; }
        byte[] source = Pixels();
        using var backend = new FrameWarpBackend(FrameWarpPreference.Cpu, Missing);
        backend.Render(source, [], [], 31, 17, P, 0, default); Assert.AreEqual(0, attempts);
        backend.Select(FrameWarpPreference.Gpu);
        Assert.ThrowsExactly<InvalidOperationException>(() => backend.Render(source, [], [], 31, 17, P, 0, default));
        Assert.AreEqual(1, attempts); Assert.AreEqual(0, backend.Statistics.GpuEvaluations);
        backend.Select(FrameWarpPreference.Auto);
        backend.Render(source, [], [], 31, 17, P, 0, default); backend.Render(source, [], [], 31, 17, P, 0, default);
        Assert.AreEqual(2, attempts); Assert.AreEqual("CPU", backend.Statistics.ActiveBackend);
    }
    [TestMethod]
    public async Task SharedPreviewAndExportOwnWarpRecoveryAndReportItSeparatelyFromComposition()
    {
        string path = Path.Combine(Path.GetTempPath(), "warp-gpu-" + Guid.NewGuid() + ".png"); await File.WriteAllTextAsync(path, "test");
        try
        {
            var f = new Fixture(); using var session = f.Session; var image = Fixture.Id(301);
            Assert.IsTrue(f.Edit(new DeleteClip(f.SequenceId, f.ClipId), new DeleteCaption(f.SequenceId, f.CaptionId),
                new RegisterMedia(new(image, "image", path, MediaKind.Image, Fixture.T)),
                new InsertClip(f.SequenceId, f.VideoTrackId, Fixture.Clip(f.ClipId, image, 0, 0, Fixture.T)),
                new SetClipFrameWarp(f.SequenceId, f.ClipId, new(null, null, .5, 0, 0, P.LocalX, P.LocalY, P.SpatialX, P.SpatialY, P.FrequencyHz, P.PhaseTurns))).Success);
            using var evaluation = TimelineEvaluator.Create(f.Project, f.SequenceId).Value!;
            var frame = evaluation.Evaluate(0).Value! with { Settings = new(31, 17, new(30, 1)) };
            var decoder = new Decoder(); var fake = new Device { Fail = true };
            bool Create(out IFrameWarpDevice? device, out string reason) { device = fake; reason = ""; return true; }
            using var warp = new FrameWarpBackend(factory: Create);
            var rendered = await new SharedFrameRenderer(decoder, warpProbe: new Probe(), warpBackend: warp).RenderAsync(f.Project, frame, 0, default);
            var cpu = await new SharedFrameRenderer(decoder, warpProbe: new Probe()).RenderAsync(f.Project, frame, 0, default);
            Assert.IsTrue(rendered.Success); Assert.IsTrue(cpu.Success);
            CollectionAssert.AreEqual(cpu.Value!.Rgba8.ToArray(), rendered.Value!.Rgba8.ToArray());
            Assert.AreEqual(1, warp.Statistics.CpuEvaluations); Assert.AreEqual(0, warp.Statistics.GpuEvaluations);
        }
        finally { File.Delete(path); }
    }
    private sealed class Device : IFrameWarpDevice
    {
        public bool Fail { get; init; }
        public CancellationTokenSource? Cancel { get; set; }
        public bool Disposed { get; private set; }
        public int Calls { get; private set; }
        public string DeviceName => "test compute device";
        public ulong AllocatedBytes => 65536;
        public byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask, int width, int height,
            NativeWarpParameters parameters, long sourceTick, CancellationToken token)
        {
            Calls++; if (Fail) throw new NativeWarpGpuException("injected failure");
            Cancel?.Cancel(); return NativeFrameWarp.Render(source, depth, mask, width, height, parameters, sourceTick);
        }
        public void Dispose() => Disposed = true;
    }
    private sealed class Decoder : IMediaDecoder
    {
        public Task<ImmutableArray<byte>> VideoAsync(string path, long tick, int width, int height, CancellationToken token) => Task.FromResult(ImmutableArray.CreateRange(Pixels(width, height)));
        public Task<ImmutableArray<float>> AudioAsync(string path, long tick, int count, int rate, int channels, CancellationToken token) => throw new AssertFailedException();
    }
    private sealed class Probe : IMediaProbe
    {
        public Task<Result<MediaProbeInfo>> ProbeAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Result<MediaProbeInfo>.Ok(new(path, MediaKind.Image, Fixture.T, null, null, 31, 17, null, [])));
    }
}
