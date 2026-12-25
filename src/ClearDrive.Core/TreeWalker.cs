using System.Runtime.InteropServices;

namespace ClearDrive.Core;

public struct FileHit
{
    public string Path;
    public long Allocated;
    public long Logical;
    public long LastWriteFileTime;
    public uint Attributes;
    public uint Volume;
    public ulong FileId;
}

/// <summary>Iterative directory walker built on the same single-stream enumeration as FastMeasure.</summary>
public static class TreeWalker
{
    /// <summary>
    /// Visits every regular file under <paramref name="root"/> (recursively).
    /// Symlinks/junctions and cloud-only placeholders are skipped.
    /// </summary>
    public static void Walk(string root, long minBytes, CancellationToken ct, Action<FileHit> onFile, Action<string>? onDir = null)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        IntPtr buf = Marshal.AllocHGlobal(Native.BufferSize);
        try
        {
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                onDir?.Invoke(dir);
                using var h = Native.CreateFileW(Native.ToExtended(dir), Native.FILE_LIST_DIRECTORY,
                    Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
                if (h.IsInvalid) continue;
                if (!Native.GetFileInformationByHandle(h, out var bh)) continue;
                uint vol = bh.VolumeSerialNumber;

                while (Native.GetFileInformationByHandleEx(h, Native.FileIdBothDirectoryInfo, buf, Native.BufferSize))
                {
                    int off = 0;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int next = Marshal.ReadInt32(buf, off);
                        int nameLen = Marshal.ReadInt32(buf, off + 60);
                        long alloc = Marshal.ReadInt64(buf, off + 48);
                        long eof = Marshal.ReadInt64(buf, off + 40);
                        uint attrs = (uint)Marshal.ReadInt32(buf, off + 56);

                        if (nameLen > 0 && nameLen <= 1024)
                        {
                            string name = Marshal.PtrToStringUni(buf + off + 104, nameLen / 2) ?? "";
                            if (name != "." && name != "..")
                            {
                                bool isDir = (attrs & Native.ATTR_DIRECTORY) != 0;
                                bool link = (attrs & Native.ATTR_REPARSE_POINT) != 0;
                                bool cloud = (attrs & Native.ATTR_CLOUD_MASK) != 0;
                                if (isDir)
                                {
                                    if (!link && !cloud) stack.Push(System.IO.Path.Combine(dir, name));
                                }
                                else if (!link && !cloud && eof >= minBytes)
                                {
                                    onFile(new FileHit
                                    {
                                        Path = System.IO.Path.Combine(dir, name),
                                        Allocated = alloc,
                                        Logical = eof,
                                        LastWriteFileTime = Marshal.ReadInt64(buf, off + 24),
                                        Attributes = attrs,
                                        Volume = vol,
                                        FileId = (ulong)Marshal.ReadInt64(buf, off + 96),
                                    });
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

    /// <summary>Direct children of root: subdirectories (no links/cloud) and regular files.</summary>
    public static (List<string> dirs, List<FileHit> files) TopLevel(string root, long minBytes, CancellationToken ct)
    {
        var dirs = new List<string>();
        var files = new List<FileHit>();
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(root, "*",
                new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false });
        }
        catch { return (dirs, files); }

        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (Directory.Exists(e))
                {
                    if (Probe(e, out _, wantDirectory: true)) dirs.Add(e);
                }
                else if (Probe(e, out var hit) && hit.Logical >= minBytes)
                {
                    files.Add(hit);
                }
            }
            catch { }
        }
        return (dirs, files);
    }

    /// <summary>Reads basic info for one entry with a single attribute-only open.</summary>
    public static bool Probe(string path, out FileHit hit, bool wantDirectory = false)
    {
        hit = default;
        using var h = Native.CreateFileW(Native.ToExtended(path), Native.FILE_READ_ATTRIBUTES,
            Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid) return false;
        IntPtr buf = Marshal.AllocHGlobal(64);
        try
        {
            if (!Native.GetFileInformationByHandleEx(h, Native.FileStandardInfo, buf, 24)) return false;
            long alloc = Marshal.ReadInt64(buf, 0), eof = Marshal.ReadInt64(buf, 8);
            bool isDir = Marshal.ReadByte(buf, 21) != 0;
            if (isDir)
            {
                if (!wantDirectory) return false;
                if (!Native.GetFileInformationByHandleEx(h, Native.FileBasicInfo, buf, 40)) return true;
                uint a = (uint)Marshal.ReadInt32(buf, 32);
                return (a & (Native.ATTR_REPARSE_POINT | Native.ATTR_CLOUD_MASK)) == 0;
            }
            if (wantDirectory) return false;

            long lw = 0; uint attrs = 0;
            if (Native.GetFileInformationByHandleEx(h, Native.FileBasicInfo, buf, 40))
            {
                lw = Marshal.ReadInt64(buf, 16);
                attrs = (uint)Marshal.ReadInt32(buf, 32);
            }
            if ((attrs & Native.ATTR_REPARSE_POINT) != 0) return false;
            if ((attrs & Native.ATTR_CLOUD_MASK) != 0) return false;
            if (!Native.GetFileInformationByHandle(h, out var bh)) return false;
            hit = new FileHit
            {
                Path = path, Allocated = alloc, Logical = eof, LastWriteFileTime = lw, Attributes = attrs,
                Volume = bh.VolumeSerialNumber,
                FileId = ((ulong)bh.FileIndexHigh << 32) | bh.FileIndexLow,
            };
            return true;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static DateTime FromFileTime(long ft)
    {
        try { return DateTime.FromFileTimeUtc(ft).ToLocalTime(); }
        catch { return DateTime.MinValue; }
    }
}
