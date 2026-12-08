using System.Runtime.InteropServices;
using System.Text;

namespace McFileTracker.Core;

public static class PathUtil
{
    public static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

    /// <summary>Full path without a trailing separator (except for a drive root such as "E:\").</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length) full = full.TrimEnd('\\', '/');
        return full;
    }

    /// <summary>True when <paramref name="child"/> is <paramref name="parent"/> itself or anywhere below it.</summary>
    public static bool IsSameOrInside(string child, string parent)
    {
        var c = Normalize(child);
        var p = Normalize(parent);
        if (Cmp.Equals(c, p)) return true;
        if (!p.EndsWith('\\')) p += "\\";
        return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"a\b" + "c.txt" → "a\b\c.txt"; handles empty parts.</summary>
    public static string JoinRel(string a, string b)
    {
        if (string.IsNullOrEmpty(a)) return b;
        if (string.IsNullOrEmpty(b)) return a;
        return a.TrimEnd('\\') + "\\" + b.TrimStart('\\');
    }

    public static string CleanRel(string rel) => rel.Replace('/', '\\').Trim('\\');

    public static string ParentRel(string rel)
    {
        var i = rel.LastIndexOf('\\');
        return i < 0 ? "" : rel[..i];
    }

    public static string NameOf(string rel)
    {
        var i = rel.LastIndexOf('\\');
        return i < 0 ? rel : rel[(i + 1)..];
    }

    public static string FormatBytes(long bytes)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : $"{v:0.##} {u[i]}";
    }

    public static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        if (d.TotalDays < 2) return "yesterday";
        if (d.TotalDays < 60) return $"{(int)d.TotalDays} days ago";
        return utc.ToLocalTime().ToString("yyyy-MM-dd");
    }
}

/// <summary>Information about the volume (drive) a path is on.</summary>
public sealed record VolumeInfo(string Root, string Serial, string VolumeLabel, string Format, long TotalBytes, long FreeBytes, DriveType Type)
{
    public bool IsFat => Format.Contains("FAT", StringComparison.OrdinalIgnoreCase);

    public static VolumeInfo? ForPath(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return null;
            return ForRoot(root);
        }
        catch { return null; }
    }

    public static VolumeInfo? ForRoot(string root)
    {
        try
        {
            var di = new DriveInfo(root);
            if (!di.IsReady) return null;
            var serial = GetSerial(di.RootDirectory.FullName);
            if (serial == null) return null;
            return new VolumeInfo(di.RootDirectory.FullName, serial, SafeLabel(di), di.DriveFormat, di.TotalSize, di.AvailableFreeSpace, di.DriveType);
        }
        catch { return null; }
    }

    static string SafeLabel(DriveInfo di)
    {
        try { return di.VolumeLabel; } catch { return ""; }
    }

    /// <summary>Every ready local drive (fixed, removable, external).</summary>
    public static List<VolumeInfo> All()
    {
        var list = new List<VolumeInfo>();
        foreach (var di in DriveInfo.GetDrives())
        {
            if (di.DriveType is DriveType.CDRom or DriveType.NoRootDirectory or DriveType.Unknown or DriveType.Network) continue;
            var v = ForRoot(di.Name);
            if (v != null) list.Add(v);
        }
        return list;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string rootPathName, StringBuilder? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags, StringBuilder? fileSystemNameBuffer, int nFileSystemNameSize);

    public static string? GetSerial(string root)
    {
        if (!OperatingSystem.IsWindows()) return root; // non-Windows: the mount path identifies the volume
        if (!root.EndsWith('\\')) root += "\\";
        return GetVolumeInformationW(root, null, 0, out var serial, out _, out _, null, 0) ? serial.ToString("X8") : null;
    }
}
