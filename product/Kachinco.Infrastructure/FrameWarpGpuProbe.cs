using Kachinco.Native;

namespace Kachinco.Infrastructure;

public sealed record FrameWarpGpuProbeResult(bool Available, string Backend, string? Device,
    bool ExecutedOnGpu, int MaximumChannelError, string? Reason);

// Bounded, repository-owned synthetic diagnostic. It has no project/file or user
// code inputs. Availability requires actual physical-device compute and parity.
public static class FrameWarpGpuProbe
{
    public static FrameWarpGpuProbeResult Run(CancellationToken token = default)
    {
        string backend = OperatingSystem.IsWindows() ? "D3D11" : "Vulkan";
        token.ThrowIfCancellationRequested();
        if (!NativeGpuFrameWarp.TryCreate(out var created, out string reason))
            return new(false, backend, null, false, 0, reason);
        using var gpu = created!;
        return Validate(gpu, token);
    }
    internal static FrameWarpGpuProbeResult Validate(NativeGpuFrameWarp gpu, CancellationToken token = default)
    {
        string backend = OperatingSystem.IsWindows() ? "D3D11" : "Vulkan";
        try
        {
            const int w = 32, h = 24;
            var source = new byte[w * h * 4]; var depth = new byte[source.Length]; var mask = new byte[source.Length];
            new Random(138).NextBytes(source); new Random(139).NextBytes(depth); new Random(140).NextBytes(mask);
            int maximum = 0;
            foreach (var p in new[] { new NativeWarpParameters(.5, 0, 0, 0, 0, 0, 0, 1, 0),
                new NativeWarpParameters(.5, .04, -.02, .03, .01, .7, 1.3, .37, .1) })
            {
                var cpu = NativeFrameWarp.Render(source, depth, mask, w, h, p, 35280000, token);
                var actual = gpu.Render(source, depth, mask, w, h, p, 35280000, token);
                for (int i = 0; i < cpu.Length; i++) maximum = Math.Max(maximum, Math.Abs(cpu[i] - actual[i]));
            }
            return maximum <= 1
                ? new(true, backend, gpu.DeviceName, true, maximum, null)
                : new(false, backend, gpu.DeviceName, true, maximum, "GPU warp parity probe exceeded one-byte tolerance.");
        }
        catch (NativeWarpGpuException e) { return new(false, backend, gpu.DeviceName, false, 0, e.Message); }
    }
}
