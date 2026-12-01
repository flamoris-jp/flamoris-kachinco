using System.Runtime.InteropServices;

namespace Kachinco.Native;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct NativeWarpParameters(double DepthOrigin, double DepthX, double DepthY,
    double LocalX, double LocalY, double SpatialX, double SpatialY, double FrequencyHz, double PhaseTurns);

// Native owns sampling, bounds and time evaluation; the adapter only owns buffers.
public static class NativeFrameWarp
{
    public static unsafe byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
        int width, int height, NativeWarpParameters parameters, long sourceTick, CancellationToken token = default)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 64 * 1024 * 1024 ||
            source.Length != (long)width * height * 4 ||
            !depth.IsEmpty && depth.Length != source.Length || !mask.IsEmpty && mask.Length != source.Length)
            throw new InvalidDataException("Invalid frame-warp RGBA dimensions.");
        token.ThrowIfCancellationRequested();
        var output = new byte[source.Length];
        fixed (byte* src = source, d = depth, m = mask, dst = output)
            for (int y = 0; y < height; y += 16)
            {
                token.ThrowIfCancellationRequested();
                NativeMediaProcess.Check(RenderRows((IntPtr)dst, (IntPtr)src, (IntPtr)d, (IntPtr)m,
                    (uint)source.Length, width, height, in parameters, sourceTick, y, Math.Min(16, height - y)));
            }
        return output;
    }

    [DllImport("Kachinco.Native.Runtime", EntryPoint = "kn_frame_warp_rows", CallingConvention = CallingConvention.Cdecl)]
    private static extern NativeStatus RenderRows(IntPtr output, IntPtr source, IntPtr depth, IntPtr mask,
        uint size, int width, int height, in NativeWarpParameters parameters, long sourceTick, int firstRow, int rowCount);
}
