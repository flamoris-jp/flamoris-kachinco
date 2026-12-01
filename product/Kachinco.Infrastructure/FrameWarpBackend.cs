using System.Diagnostics;
using Kachinco.Native;

namespace Kachinco.Infrastructure;

public enum FrameWarpPreference { Auto, Cpu, Gpu }
public sealed record FrameWarpStatistics(FrameWarpPreference Requested, string ActiveBackend, string? DeviceName,
    long CpuEvaluations, long GpuEvaluations, ulong PeakPayloadBytes, double InitializationMilliseconds,
    double CpuRenderMilliseconds, double GpuRenderMilliseconds, string? FallbackReason);

// Injectable device boundary permits recovery/lifetime tests without pretending a
// software device is a physical GPU. The production factory always excludes it.
public interface IFrameWarpDevice : IDisposable
{
    byte[] RenderProgram(NativePixelProgram program, ReadOnlySpan<byte> source, ReadOnlySpan<byte> one, ReadOnlySpan<byte> two,
        int width, int height, long tick, CancellationToken token) => throw new NativeWarpGpuException("Pixel compute is unavailable on this device adapter.");
    string DeviceName { get; }
    ulong AllocatedBytes { get; }
    byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
        int width, int height, NativeWarpParameters parameters, long sourceTick, CancellationToken token);
}
public delegate bool FrameWarpDeviceFactory(out IFrameWarpDevice? device, out string reason);

public sealed class FrameWarpBackend : IDisposable
{
    private readonly object gate = new();
    private readonly FrameWarpDeviceFactory factory;
    private FrameWarpPreference preference;
    private IFrameWarpDevice? gpu;
    private bool disabled, disposed;
    private string? fallback, name;
    private long cpuCount, gpuCount;
    private ulong peak;
    private double initialization, cpuTime, gpuTime;
    private string active = "CPU";
    public FrameWarpBackend(FrameWarpPreference preference = FrameWarpPreference.Auto, FrameWarpDeviceFactory? factory = null)
    {
        if (!Enum.IsDefined(preference)) throw new ArgumentOutOfRangeException(nameof(preference));
        this.preference = preference; this.factory = factory ?? Create;
    }
    public FrameWarpStatistics Statistics { get { lock (gate) return new(preference, active, name, cpuCount, gpuCount, peak, initialization, cpuTime, gpuTime, fallback); } }
    public byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
        int width, int height, NativeWarpParameters parameters, long sourceTick, CancellationToken token)
        => RenderCore(null, source, depth, mask, width, height, parameters, sourceTick, token);
    public byte[] RenderProgram(NativePixelProgram program, ReadOnlySpan<byte> source, ReadOnlySpan<byte> one, ReadOnlySpan<byte> two,
        int width, int height, long tick, CancellationToken token) => RenderCore(program, source, one, two, width, height, default, tick, token);
    private byte[] RenderCore(NativePixelProgram? program, ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
        int width, int height, NativeWarpParameters parameters, long sourceTick, CancellationToken token)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested();
            if (preference != FrameWarpPreference.Cpu && !disabled)
            {
                if (gpu is null)
                {
                    long begin = Stopwatch.GetTimestamp();
                    try
                    {
                        if (factory(out var created, out var reason)) { gpu = created ?? throw new InvalidOperationException("Warp factory returned no device."); name = gpu.DeviceName; peak = Math.Max(peak, gpu.AllocatedBytes); }
                        else { created?.Dispose(); disabled = true; fallback = reason; }
                    }
                    finally { initialization += Stopwatch.GetElapsedTime(begin).TotalMilliseconds; }
                }
                if (gpu is not null && !disabled)
                {
                    long begin = Stopwatch.GetTimestamp();
                    try
                    {
                        var output = program is null ? gpu.Render(source, depth, mask, width, height, parameters, sourceTick, token) :
                            gpu.RenderProgram(program, source, depth, mask, width, height, sourceTick, token);
                        token.ThrowIfCancellationRequested();
                        if (output.Length != source.Length) throw new NativeWarpGpuException("GPU warp returned an incomplete frame.");
                        peak = Math.Max(peak, gpu.AllocatedBytes); gpuCount++; active = OperatingSystem.IsWindows() ? "D3D11" : "Vulkan";
                        return output;
                    }
                    catch (NativeWarpGpuException e)
                    {
                        token.ThrowIfCancellationRequested(); disabled = true; fallback = e.Message;
                        // Retain a failed device until owner disposal; driver cleanup
                        // must not free resources still referenced by submitted work.
                    }
                    finally { gpuTime += Stopwatch.GetElapsedTime(begin).TotalMilliseconds; peak = Math.Max(peak, gpu.AllocatedBytes); }
                }
            }
            token.ThrowIfCancellationRequested();
            if (preference == FrameWarpPreference.Gpu)
                throw new InvalidOperationException("GPU warp required: " + (fallback ?? "GPU unavailable."));
            long cpuBegin = Stopwatch.GetTimestamp();
            try
            {
                var output = program is null ? NativeFrameWarp.Render(source, depth, mask, width, height, parameters, sourceTick, token) :
                    program.Render(source, depth, mask, width, height, sourceTick, token);
                token.ThrowIfCancellationRequested(); cpuCount++; active = "CPU"; return output;
            }
            finally { cpuTime += Stopwatch.GetElapsedTime(cpuBegin).TotalMilliseconds; }
        }
    }
    public void Select(FrameWarpPreference value)
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            gpu?.Dispose(); gpu = null; preference = value; disabled = false; fallback = null; name = null; active = "CPU";
        }
    }
    private static bool Create(out IFrameWarpDevice? device, out string reason)
    {
        bool success = NativeGpuFrameWarp.TryCreate(out var native, out reason);
        if (success)
        {
            var probe = FrameWarpGpuProbe.Validate(native!);
            if (!probe.Available) { native!.Dispose(); device = null; reason = probe.Reason ?? "GPU parity probe failed."; return false; }
        }
        device = success ? new NativeDevice(native!) : null; return success;
    }
    private sealed class NativeDevice(NativeGpuFrameWarp native) : IFrameWarpDevice
    {
        public string DeviceName => native.DeviceName;
        public ulong AllocatedBytes => native.AllocatedBytes;
        public byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
            int width, int height, NativeWarpParameters parameters, long sourceTick, CancellationToken token) =>
            native.Render(source, depth, mask, width, height, parameters, sourceTick, token);
        public byte[] RenderProgram(NativePixelProgram program, ReadOnlySpan<byte> source, ReadOnlySpan<byte> one, ReadOnlySpan<byte> two,
            int width, int height, long tick, CancellationToken token) => native.RenderProgram(program, source, one, two, width, height, tick, token);
        public void Dispose() => native.Dispose();
    }
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; gpu?.Dispose(); gpu = null; } }
}
