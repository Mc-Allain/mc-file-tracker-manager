using System.Security.Cryptography;

namespace McFileTracker.Core;

/// <summary>A file in a set of duplicates.</summary>
public sealed record DupFile(string FullPath, string RelPath, long Size, DateTime ModifiedUtc);

/// <summary>Files that count as the same: by name and size, or by content.</summary>
public sealed record DupGroup(string Name, long Size, List<DupFile> Files)
{
    /// <summary>The space freed by keeping one copy.</summary>
    public long Freeable => Size * (Files.Count - 1);
}

/// <summary>Finds duplicate files in a scanned folder. Only reads; never changes anything.</summary>
public static class DuplicateFinder
{
    /// <param name="root">the folder that was scanned (paths are relative to it)</param>
    /// <param name="content">same content (files of the same size are read: first 64 KB, then the whole file) instead of
    /// the same name and size</param>
    public static List<DupGroup> Find(ScanResult scan, string root, bool content, CancellationToken ct = default, Action<string>? progress = null)
    {
        // empty files all look alike: left out
        var files = scan.Files.Values.Where(f => f.Size > 0)
            .Select(f => new DupFile(Path.Combine(root, f.RelPath), f.RelPath, f.Size, f.LastWriteUtc)).ToList();
        var groups = new List<DupGroup>();
        if (!content)
        {
            foreach (var g in files.GroupBy(f => (PathUtil.NameOf(f.RelPath).ToLowerInvariant(), f.Size)).Where(g => g.Count() > 1))
                groups.Add(new DupGroup(PathUtil.NameOf(g.First().RelPath), g.Key.Size, Sorted(g)));
        }
        else
        {
            var bySize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
            int done = 0, total = bySize.Sum(g => g.Count());
            foreach (var sameSize in bySize)
            {
                ct.ThrowIfCancellationRequested();
                // a quick look at the start first, then the whole file only where that matched
                foreach (var start in sameSize.GroupBy(f => Hash(f.FullPath, 64 * 1024, ct)).Where(g => g.Key != null && g.Count() > 1))
                {
                    var same = sameSize.Key <= 64 * 1024 ? new[] { start.AsEnumerable() }
                        : start.GroupBy(f => Hash(f.FullPath, long.MaxValue, ct)).Where(g => g.Key != null && g.Count() > 1).Select(g => g.AsEnumerable()).ToArray();
                    foreach (var g in same.Where(x => x.Count() > 1))
                        groups.Add(new DupGroup(PathUtil.NameOf(g.First().RelPath), sameSize.Key, Sorted(g)));
                }
                done += sameSize.Count();
                progress?.Invoke($"Comparing contents… {done:N0} of {total:N0} files");
            }
        }
        return groups.OrderByDescending(g => g.Freeable).ThenBy(g => g.Name, PathUtil.Cmp).ToList();
    }

    static List<DupFile> Sorted(IEnumerable<DupFile> files) => files.OrderBy(f => f.RelPath, PathUtil.Cmp).ToList();

    /// <summary>SHA-256 of the first <paramref name="bytes"/> bytes, or null when the file can't be read.</summary>
    static string? Hash(string path, long bytes, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var sha = SHA256.Create();
            var buf = new byte[1 << 16];
            long left = bytes;
            int n;
            while (left > 0 && (n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left))) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.TransformBlock(buf, 0, n, null, 0);
                left -= n;
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return Convert.ToHexString(sha.Hash!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Which copy of a set to keep: the others are the ones to tick.</summary>
    public static DupFile Keep(DupGroup g, string how, string? folder = null)
    {
        if (how == "folder" && !string.IsNullOrWhiteSpace(folder))
        {
            var inFolder = g.Files.Where(f => PathUtil.IsSameOrInside(f.FullPath, folder)).ToList();
            if (inFolder.Count > 0) return inFolder.OrderBy(f => f.RelPath.Length).First();
        }
        return how switch
        {
            "newest" => g.Files.OrderByDescending(f => f.ModifiedUtc).First(),
            "oldest" => g.Files.OrderBy(f => f.ModifiedUtc).First(),
            _ => g.Files.OrderBy(f => f.RelPath.Length).ThenBy(f => f.RelPath, PathUtil.Cmp).First(),
        };
    }
}
