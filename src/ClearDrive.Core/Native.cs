using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClearDrive.Core;

internal static class Native
{
    public const uint FILE_LIST_DIRECTORY = 0x0001;
    public const uint FILE_READ_ATTRIBUTES = 0x0080;
    public const uint SHARE_ALL = 0x7;
    public const uint OPEN_EXISTING = 3;
    public const uint BACKUP_SEMANTICS = 0x02000000;

    public const int FileBasicInfo = 0;
    public const int FileStandardInfo = 1;
    public const int FileIdBothDirectoryInfo = 10;

    public const uint ATTR_DIRECTORY = 0x10;
    public const uint ATTR_REPARSE_POINT = 0x400;
    public const uint ATTR_OFFLINE = 0x1000;
    public const uint ATTR_RECALL_ON_OPEN = 0x40000;
    public const uint ATTR_RECALL_ON_DATA_ACCESS = 0x400000;
    /// <summary>Cloud-only placeholder markers: the bytes are not on this disk.</summary>
    public const uint ATTR_CLOUD_MASK = ATTR_OFFLINE | ATTR_RECALL_ON_OPEN | ATTR_RECALL_ON_DATA_ACCESS;

    internal const int BufferSize = 64 * 1024;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandleEx(SafeFileHandle hFile, int infoClass, IntPtr buffer, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation info);

    [StructLayout(LayoutKind.Sequential)]
    public struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ShQueryRbInfo
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHFileOperation(ref ShFileOpStruct op);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHQueryRecycleBinW(string? pszRootPath, ref ShQueryRbInfo info);

    /// <summary>Adds the \\?\ prefix so paths over 260 characters still work with the Win32 API.</summary>
    public static string ToExtended(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path[2..];
        return @"\\?\" + path;
    }
}

internal sealed class FileKey : IEquatable<FileKey>
{
    public readonly uint Volume;
    public readonly ulong Id;
    public FileKey(uint volume, ulong id) { Volume = volume; Id = id; }
    public bool Equals(FileKey? other) => other is not null && Volume == other.Volume && Id == other.Id;
    public override bool Equals(object? obj) => obj is FileKey k && Equals(k);
    public override int GetHashCode() => HashCode.Combine(Volume, Id);
}

/// <summary>
/// Files already counted during one scan session. Every file is counted once by its
/// (volume, file id) pair, so hardlinks — the reason WinSxS "looks" like 30 GB — and
/// overlapping rules never double count.
/// </summary>
public sealed class DedupeSet
{
    private readonly ConcurrentDictionary<FileKey, byte> _seen = new();
    public bool TryAdd(uint volume, ulong fileId) => _seen.TryAdd(new FileKey(volume, fileId), 0);
    public int Count => _seen.Count;
}

public struct MeasureResult
{
    public long Allocated;
    public long Logical;
    public long Files;
    public long CloudOnly;
    public long DirErrors;

    public void Add(in MeasureResult other)
    {
        Allocated += other.Allocated; Logical += other.Logical; Files += other.Files;
        CloudOnly += other.CloudOnly; DirErrors += other.DirErrors;
    }
}

/// <summary>
/// High-speed, accurate directory measurement.
///
/// One handle per directory; names, allocated sizes, end-of-file, timestamps, attributes
/// and NTFS file ids all come from a single buffered FileIdBothDirectoryInfo stream.
/// No per-file open, no per-file stat, no path re-parsing. Locked or unreadable folders
/// are skipped silently and never guessed.
/// </summary>
public static class FastMeasure
{
    private const int OffNext = 0;
    private const int OffLastWrite = 24;
    private const int OffEndOfFile = 40;
    private const int OffAlloc = 48;
    private const int OffAttrs = 56;
    private const int OffNameLen = 60;
    private const int OffFileId = 96;
    private const int OffFileName = 104;

    public static MeasureResult Measure(string path, int minAgeDays, DedupeSet seen, CancellationToken ct)
    {
        var r = new MeasureResult();
        try
        {
            if (Directory.Exists(path)) MeasureDirectory(path, minAgeDays, seen, ct, ref r);
            else if (File.Exists(path)) MeasureSingleFile(path, minAgeDays, seen, ref r);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* unreadable root: report nothing, never a guess */ }
        return r;
    }

    private static void MeasureDirectory(string root, int minAgeDays, DedupeSet seen, CancellationToken ct, ref MeasureResult r)
    {
        long cutoff = minAgeDays > 0 ? DateTime.UtcNow.AddDays(-minAgeDays).ToFileTimeUtc() : long.MaxValue;
        var stack = new Stack<string>();
        stack.Push(root);
        IntPtr buf = Marshal.AllocHGlobal(Native.BufferSize);
        try
        {
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                using var h = Native.CreateFileW(Native.ToExtended(dir), Native.FILE_LIST_DIRECTORY,
                    Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
                if (h.IsInvalid) { r.DirErrors++; continue; }
                if (!Native.GetFileInformationByHandle(h, out var bh)) { r.DirErrors++; continue; }
                uint vol = bh.VolumeSerialNumber;

                while (Native.GetFileInformationByHandleEx(h, Native.FileIdBothDirectoryInfo, buf, Native.BufferSize))
                {
                    int off = 0;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int next = Marshal.ReadInt32(buf, off + OffNext);
                        int nameLen = Marshal.ReadInt32(buf, off + OffNameLen);
                        long alloc = Marshal.ReadInt64(buf, off + OffAlloc);
                        long eof = Marshal.ReadInt64(buf, off + OffEndOfFile);
                        uint attrs = (uint)Marshal.ReadInt32(buf, off + OffAttrs);

                        if (nameLen > 0 && nameLen <= 1024)
                        {
                            string name = Marshal.PtrToStringUni(buf + off + OffFileName, nameLen / 2) ?? "";
                            if (name != "." && name != "..")
                            {
                                bool isDir = (attrs & Native.ATTR_DIRECTORY) != 0;
                                bool link = (attrs & Native.ATTR_REPARSE_POINT) != 0;
                                bool cloud = (attrs & Native.ATTR_CLOUD_MASK) != 0;

                                if (isDir)
                                {
                                    // Never follow junctions/symlinks (loops + double counting);
                                    // never descend into cloud placeholder folders.
                                    if (!link && !cloud) stack.Push(Path.Combine(dir, name));
                                }
                                else if (!link)
                                {
                                    long lastWrite = Marshal.ReadInt64(buf, off + OffLastWrite);
                                    if (minAgeDays > 0 && lastWrite > cutoff) { /* newer than the minimum age: skip */ }
                                    else
                                    {
                                        r.Files++;
                                        r.Logical += eof;
                                        if (cloud) r.CloudOnly += eof;
                                        ulong fileId = (ulong)Marshal.ReadInt64(buf, off + OffFileId);
                                        if (seen.TryAdd(vol, fileId)) r.Allocated += alloc;
                                    }
                                }
                            }
                        }

                        if (next == 0) break;
                        off += next;
                    }
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static void MeasureSingleFile(string path, int minAgeDays, DedupeSet seen, ref MeasureResult r)
    {
        using var h = Native.CreateFileW(Native.ToExtended(path), Native.FILE_READ_ATTRIBUTES,
            Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid) return;

        IntPtr buf = Marshal.AllocHGlobal(64);
        try
        {
            // FILE_STANDARD_INFO: AllocationSize(0) EndOfFile(8) NumberOfLinks(16) DeletePending(20) Directory(21)
            if (!Native.GetFileInformationByHandleEx(h, Native.FileStandardInfo, buf, 24)) return;
            long alloc = Marshal.ReadInt64(buf, 0);
            long eof = Marshal.ReadInt64(buf, 8);
            bool isDir = Marshal.ReadByte(buf, 21) != 0;
            if (isDir) return;

            // FILE_BASIC_INFO: 4 FILETIMEs(0..31), FileAttributes(32)
            if (Native.GetFileInformationByHandleEx(h, Native.FileBasicInfo, buf, 40))
            {
                long lastWrite = Marshal.ReadInt64(buf, 16);
                uint attrs = (uint)Marshal.ReadInt32(buf, 32);
                if ((attrs & Native.ATTR_REPARSE_POINT) != 0) return; // symlink: don't count twice
                if (minAgeDays > 0 && lastWrite > DateTime.UtcNow.AddDays(-minAgeDays).ToFileTimeUtc()) return;
                r.Files++;
                r.Logical += eof;
                if ((attrs & Native.ATTR_CLOUD_MASK) != 0) r.CloudOnly += eof;
            }
            else
            {
                r.Files++;
                r.Logical += eof;
            }

            if (Native.GetFileInformationByHandle(h, out var bh))
            {
                ulong fileId = ((ulong)bh.FileIndexHigh << 32) | bh.FileIndexLow;
                if (seen.TryAdd(bh.VolumeSerialNumber, fileId)) r.Allocated += alloc;
            }
            else r.Allocated += alloc;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
