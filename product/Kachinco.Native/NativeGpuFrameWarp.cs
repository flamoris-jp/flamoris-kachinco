using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Kachinco.Native;

public sealed class NativeWarpGpuException(string message) : IOException(message);

// Optional native warp device. Software mode is only for explicit parity validation.
public sealed class NativeGpuFrameWarp : IDisposable
{
    private readonly object gate = new();
    private readonly WarpHandle handle;
    private bool disposed;
    public string DeviceName { get; }
    public bool SoftwareValidation { get; }
    private NativeGpuFrameWarp(WarpHandle handle, bool software)
    {
        this.handle = handle; SoftwareValidation = software;
        DeviceName = Marshal.PtrToStringUTF8(Methods.Device(handle)) ?? "Unknown warp device";
    }
    public static bool TryCreate(out NativeGpuFrameWarp? device, out string reason,
        ulong budget = 256UL * 1024 * 1024, bool softwareValidation = false)
    {
        device = null;
        try
        {
            var status = Methods.Create(budget, softwareValidation ? 1 : 0, out var handle);
            if (status != 0) { handle.Dispose(); reason = Detail(status); return false; }
            device = new(handle, softwareValidation); reason = device.DeviceName; return true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { reason = e.Message; return false; }
    }
    public ulong AllocatedBytes { get { lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); return Methods.Bytes(handle); } } }
    public unsafe byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> depth, ReadOnlySpan<byte> mask,
        int width, int height, NativeWarpParameters parameters, long sourceTick, CancellationToken token = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (width <= 0 || height <= 0 || (long)width * height > 64 * 1024 * 1024 ||
                source.Length != (long)width * height * 4 || !depth.IsEmpty && depth.Length != source.Length ||
                !mask.IsEmpty && mask.Length != source.Length) throw new InvalidDataException("Invalid GPU warp RGBA dimensions.");
            token.ThrowIfCancellationRequested();
            var output = new byte[source.Length];
            fixed (byte* src = source, d = depth, m = mask, dst = output)
            {
                int status = Methods.Render(handle, (IntPtr)src, (IntPtr)d, (IntPtr)m, (uint)source.Length,
                    width, height, in parameters, sourceTick, (IntPtr)dst);
                token.ThrowIfCancellationRequested();
                if (status == 1) throw new ArgumentOutOfRangeException(nameof(parameters), "Invalid native GPU warp parameters.");
                if (status != 0) throw new NativeWarpGpuException(Detail(status));
            }
            return output;
        }
    }
    public unsafe byte[] RenderProgram(NativePixelProgram program, ReadOnlySpan<byte> source,
        ReadOnlySpan<byte> one, ReadOnlySpan<byte> two, int width, int height, long tick, CancellationToken token = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            NativePixelProgram.ValidateBuffers(source, one, two, width, height);
            token.ThrowIfCancellationRequested(); var output = new byte[source.Length];
            fixed (byte* src = source, a = one, b = two, dst = output)
            {
                int status = Methods.Program(handle, program.Handle, (nint)src, (nint)a, (nint)b,
                    (uint)source.Length, width, height, tick, (nint)dst);
                token.ThrowIfCancellationRequested();
                if (status == 1) throw new InvalidDataException("PIXEL_RENDER_INVALID: input/work budget.");
                if (status != 0) throw new NativeWarpGpuException(Detail(status));
            }
            return output;
        }
    }
    private static string Detail(int status) => $"GPU warp status {status}: {Marshal.PtrToStringUTF8(Methods.Diagnostic())}";
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; handle.Dispose(); } }
    private sealed class WarpHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public WarpHandle() : base(true) { }
        protected override bool ReleaseHandle() { Methods.Destroy(handle); return true; }
    }
    private static class Methods
    {
        [DllImport("Kachinco.Native.Runtime", EntryPoint = "kn_pixel_program_gpu_render", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Program(WarpHandle gpu, NativePixelProgram.ProgramHandle program, nint source, nint one, nint two,
            uint size, int width, int height, long tick, nint output);
        private const string Library = "Kachinco.Native.Runtime";
        [DllImport(Library, EntryPoint = "kn_frame_warp_gpu_create", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Create(ulong budget, int software, out WarpHandle handle);
        [DllImport(Library, EntryPoint = "kn_frame_warp_gpu_destroy", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void Destroy(IntPtr handle);
        [DllImport(Library, EntryPoint = "kn_frame_warp_gpu_diagnostic", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Diagnostic();
        [DllImport(Library, EntryPoint = "kn_frame_warp_gpu_device", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Device(WarpHandle handle);
        [DllImport(Library, EntryPoint = "kn_frame_warp_gpu_bytes", CallingConvention = CallingConvention.Cdecl)]
        internal static extern ulong Bytes(WarpHandle handle);
        [DllImport(Library, EntryPoint = "kn_frame_warp_gpu_render", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Render(WarpHandle handle, IntPtr source, IntPtr depth, IntPtr mask, uint size,
            int width, int height, in NativeWarpParameters parameters, long sourceTick, IntPtr output);
    }
}
