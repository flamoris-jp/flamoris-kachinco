using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Flamoris.Mcp.Core;
using Microsoft.Win32.SafeHandles;

namespace Kachinco.Infrastructure;

// A file lease, never an editor authority. The operator's write-once publication
// contract remains required after these handles are released (including Redo).
public sealed class WorkspaceMediaSource : IDisposable
{
    private readonly List<SafeFileHandle> directories = [];
    private readonly string root;
    private readonly string name;
    private readonly string stamp;
    public FileStream Stream { get; private set; } = null!;
    public string FullPath { get; }
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));

    private WorkspaceMediaSource(string root, string name)
    {
        this.root = Path.GetFullPath(root); this.name = name;
        FullPath = Path.Combine(this.root, name.Replace('/', Path.DirectorySeparatorChar));
        try
        {
            SafeFileHandle file;
            string rootStamp;
            if (OperatingSystem.IsLinux())
            {
                var parent = Own(Open("/", 0x10000 | 0x80000));
                foreach (string component in this.root.Split('/', StringSplitOptions.RemoveEmptyEntries))
                    parent = Own(OpenAt(parent, component, 0x10000 | 0x20000 | 0x80000));
                rootStamp = LinuxStamp(parent, false);
                var rootMount = Stat(parent).Mount;
                string[] parts = name.Split('/');
                foreach (string component in parts[..^1])
                {
                    parent = Own(OpenAt(parent, component, 0x10000 | 0x20000 | 0x80000));
                    if (Stat(parent).Mount != rootMount) throw new McpFault("workspace_changed");
                    rootStamp += ":" + LinuxStamp(parent, false);
                }
                file = OpenAt(parent, parts[^1], 0x20000 | 0x80000 | 0x800); // nofollow, cloexec, nonblock
                try { if (Stat(file).Mount != rootMount) throw new McpFault("workspace_changed"); }
                catch { file.Dispose(); throw; }
            }
            else if (OperatingSystem.IsWindows())
            {
                // Each checked parent is pinned without DELETE sharing BEFORE a
                // child is opened. An attribute check followed by an unpinned open
                // would permit junction/parent replacement.
                string current = Path.GetPathRoot(this.root)!;
                Own(WindowsOpen(current, directory: true));
                foreach (string component in this.root[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                { current = Path.Combine(current, component); Own(WindowsOpen(current, directory: true)); }
                rootStamp = WindowsStamp(directories[^1], false);
                string[] parts = name.Split('/');
                foreach (string component in parts[..^1])
                { current = Path.Combine(current, component); Own(WindowsOpen(current, directory: true)); rootStamp += ":" + WindowsStamp(directories[^1], false); }
                file = WindowsOpen(Path.Combine(current, parts[^1]), directory: false);
            }
            else throw new McpFault("source_identity_unavailable");
            try
            {
                stamp = rootStamp + "|" + Stamp(file, true);
                Stream = new FileStream(file, FileAccess.Read, 1024 * 1024, isAsync: false);
            }
            catch { file.Dispose(); throw; }
        }
        catch { Dispose(); throw; }
    }
    public static WorkspaceMediaSource Open(string root, string name)
    {
        ValidateName(name);
        try { return new(root, name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or EntryPointNotFoundException)
        { throw new McpFault("source_identity_unavailable"); }
    }
    public void Verify()
    {
        // Check both the retained handle and a fresh safe root-relative resolution.
        if (stamp[(stamp.IndexOf('|') + 1)..] != Stamp(Stream.SafeFileHandle, true)) throw new McpFault("source_changed");
        using var current = Open(root, name);
        if (current.stamp != stamp) throw new McpFault("source_changed");
    }
    public static void ValidateName(string name, bool requireMediaFormat = true)
    {
        if (string.IsNullOrWhiteSpace(name) || Encoding.UTF8.GetByteCount(name) > 1024 || name != name.Normalize(NormalizationForm.FormC) ||
            name.Any(char.IsControl) || name.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) >= 0) throw new McpFault("invalid_import_name");
        string[] parts = name.Split('/');
        if (parts.Length > 8 || parts.Any(p => p.Length is < 1 or > 180 || Encoding.UTF8.GetByteCount(p) > 255 ||
            p != p.Trim() || p.StartsWith('.') || p.EndsWith('.') || Reserved(p.Split('.')[0]))) throw new McpFault("invalid_import_name");
        if (requireMediaFormat && !Kachinco.Core.MediaSourceFormats.TryGetKind(name, out _)) throw new McpFault("invalid_import_name");
    }
    private static bool Reserved(string name) => new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³" }.Contains(name, StringComparer.OrdinalIgnoreCase);
    private SafeFileHandle Own(SafeFileHandle handle) { directories.Add(handle); return handle; }
    private static string Stamp(SafeFileHandle handle, bool file) => OperatingSystem.IsWindows() ? WindowsStamp(handle, file) : LinuxStamp(handle, file);
    private static SafeFileHandle Open(string path, int flags) => Checked(open(path, flags));
    private static SafeFileHandle OpenAt(SafeFileHandle parent, string name, int flags) => Checked(openat(parent, name, flags));
    private static SafeFileHandle Checked(int fd) => fd < 0 ? throw new IOException("Cannot safely open source.") : new((IntPtr)fd, true);
    private static LinuxStat Stat(SafeFileHandle handle)
    {
        if (statx(handle, "", 0x1000 | 0x2000, 0x17ff, out var info) != 0 || (info.Mask & 0x17c7) != 0x17c7)
            throw new McpFault("source_identity_unavailable");
        return info;
    }
    private static string LinuxStamp(SafeFileHandle handle, bool file)
    {
        var s = Stat(handle);
        if ((s.Mode & 0xf000) != (file ? 0x8000 : 0x4000) || (file && s.Links != 1)) throw new McpFault("source_identity_unavailable");
        string identity = $"{s.DeviceMajor}:{s.DeviceMinor}:{s.Mount}:{s.Inode}";
        return file ? identity + $":{s.Size}:{s.ModifiedSeconds}:{s.ModifiedNanos}:{s.ChangedSeconds}:{s.ChangedNanos}:{s.Links}" : identity;
    }
    private static SafeFileHandle WindowsOpen(string path, bool directory)
    {
        var h = CreateFileW(path, directory ? 0x80u : 0x80000000u, directory ? 3u : 1u, IntPtr.Zero, 3,
            0x00200000u | (directory ? 0x02000000u : 0x08000000u), IntPtr.Zero);
        if (h.IsInvalid) { h.Dispose(); throw new IOException("Cannot safely open source."); }
        try
        {
            if (!GetBasic(h, 0, out var b, 40) || (b.Attributes & 0x400) != 0 || ((b.Attributes & 0x10) != 0) != directory)
                throw new McpFault("source_identity_unavailable");
            return h;
        }
        catch { h.Dispose(); throw; }
    }
    private static string WindowsStamp(SafeFileHandle handle, bool file)
    {
        if (!GetIdentity(handle, 18, out var id, 24) || !GetBasic(handle, 0, out var b, 40) || !GetStandard(handle, 1, out var s, 24) ||
            (b.Attributes & 0x400) != 0 || s.DeletePending != 0 || (s.Directory != 0) == file || (file && s.Links != 1))
            throw new McpFault("source_identity_unavailable");
        string identity = $"{id.Volume}:{id.Low}:{id.High}";
        return file ? identity + $":{s.Size}:{b.Modified}:{b.Changed}:{s.Links}" : identity;
    }
    public void Dispose()
    {
        Stream?.Dispose();
        for (int i = directories.Count - 1; i >= 0; i--) directories[i].Dispose();
        directories.Clear();
    }
    internal static void FlushDirectory(string path)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var h = Open(path, 0x10000 | 0x80000 | 0x20000);
        if (fsync(h) != 0) throw new IOException("Control directory flush failed.");
    }
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(96)] public long ChangedSeconds;
        [FieldOffset(104)] public uint ChangedNanos;
        [FieldOffset(112)] public long ModifiedSeconds;
        [FieldOffset(120)] public uint ModifiedNanos;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
        [FieldOffset(144)] public ulong Mount;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileIdentity { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)] private struct FileBasic { public long Created, Accessed, Modified, Changed; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct FileStandard { public long Allocation, Size; public uint Links; public byte DeletePending, Directory; }
    [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int openat(SafeFileHandle parent, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int statx(SafeFileHandle fd, string path, int flags, uint mask, out LinuxStat info);
    [DllImport("libc", SetLastError = true)] private static extern int fsync(SafeFileHandle fd);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIdentity(SafeFileHandle handle, int kind, out FileIdentity value, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetBasic(SafeFileHandle handle, int kind, out FileBasic value, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetStandard(SafeFileHandle handle, int kind, out FileStandard value, uint size);
}
