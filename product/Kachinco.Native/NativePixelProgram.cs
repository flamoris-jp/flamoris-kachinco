using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Kachinco.Native;

public sealed class NativePixelProgram : IDisposable
{
    internal ProgramHandle Handle { get; }
    public NativePixelProgram(string document)
    {
        var bytes = Encoding.UTF8.GetBytes(document);
        if (bytes.Length is 0 or > 131072) throw new InvalidDataException("PIXEL_PROGRAM_LIMIT");
        int status = Create(bytes, (uint)bytes.Length, out var handle);
        if (status != 0) { handle.Dispose(); throw new InvalidDataException("PIXEL_PROGRAM_INVALID: invalid numeric instructions, references or budget."); }
        Handle = handle;
    }
    public unsafe byte[] Render(ReadOnlySpan<byte> source, ReadOnlySpan<byte> one, ReadOnlySpan<byte> two,
        int width, int height, long tick, CancellationToken token = default)
    {
        ValidateBuffers(source, one, two, width, height);
        token.ThrowIfCancellationRequested(); var output = new byte[source.Length];
        fixed (byte* s = source, a = one, b = two, d = output)
            for (int y = 0; y < height; y += 8)
            {
                token.ThrowIfCancellationRequested();
                int status = Rows(Handle, (nint)d, (nint)s, (nint)a, (nint)b, (uint)source.Length,
                    width, height, tick, y, Math.Min(8, height - y));
                if (status != 0) throw new InvalidDataException("PIXEL_RENDER_INVALID: input/work budget.");
            }
        return output;
    }
    internal static void ValidateBuffers(ReadOnlySpan<byte> source, ReadOnlySpan<byte> one, ReadOnlySpan<byte> two, int width, int height)
    {
        if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || source.Length != (long)width * height * 4 ||
            !one.IsEmpty && one.Length != source.Length || !two.IsEmpty && two.Length != source.Length)
            throw new InvalidDataException("PIXEL_DIMENSIONS: equal RGBA buffers are required.");
    }
    public void Dispose() => Handle.Dispose();
    internal sealed class ProgramHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ProgramHandle() : base(true) { }
        protected override bool ReleaseHandle() { Destroy(handle); return true; }
    }
    [DllImport("Kachinco.Native.Runtime", EntryPoint = "kn_pixel_program_create", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Create(byte[] document, uint length, out ProgramHandle handle);
    [DllImport("Kachinco.Native.Runtime", EntryPoint = "kn_pixel_program_destroy", CallingConvention = CallingConvention.Cdecl)]
    private static extern void Destroy(nint handle);
    [DllImport("Kachinco.Native.Runtime", EntryPoint = "kn_pixel_program_rows", CallingConvention = CallingConvention.Cdecl)]
    private static extern int Rows(ProgramHandle program, nint output, nint source, nint one, nint two,
        uint size, int width, int height, long tick, int firstRow, int rowCount);
}
