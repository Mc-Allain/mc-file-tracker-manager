using System.Security.Cryptography;

namespace McFileTracker.Core;

public enum FindStatus
{
    /// <summary>Not in the searched folder anywhere.</summary>
    NotFound,
    /// <summary>A file with the same name but another size is there: maybe an older or newer version.</summary>
    Similar,
    /// <summary>The same file (name and size) is there, in another folder.</summary>
    FoundElsewhere,
    /// <summary>The same content is there under another name (only with the content check).</summary>
    FoundRenamed,
    /// <summary>The same file is at the same relative path.</summary>
    SamePlace,
}

/// <summary>A file to look for.</summary>
public sealed record FindQuery(string SourcePath, string RelPath, long Size, DateTime TimeUtc);

public sealed class FindItem
{
    public FindQuery Query { get; init; } = null!;
    public FindStatus Status { get; set; }
    /// <summary>Where it was found, relative to the searched folder.</summary>
    public List<string> Locations { get; } = new();
}

/// <summary>Looks for files anywhere under a folder (all subfolders), to see whether they're already backed up
/// somewhere else. Only reads.</summary>
public static class CopyFinder
{
    public static List<FindItem> Find(IReadOnlyList<FindQuery> files, ScanResult searched, bool compareContent, CancellationToken ct = default, Action<string>? progress = null)
    {
        var byNameSize = new Dictionary<(string, long), List<FileEntry>>();
        var byName = new Dictionary<string, List<FileEntry>>(StringComparer.OrdinalIgnoreCase);
        var bySize = new Dictionary<long, List<FileEntry>>();
        foreach (var f in searched.Files.Values)
        {
            var name = PathUtil.NameOf(f.RelPath).ToLowerInvariant();
            Add(byNameSize, (name, f.Size), f);
            Add(byName, name, f);
            if (compareContent && f.Size > 0) Add(bySize, f.Size, f);
        }
        var hashCache = new Dictionary<string, byte[]?>(PathUtil.Cmp);
        var result = new List<FindItem>(files.Count);
        int i = 0;
        foreach (var q in files)
        {
            ct.ThrowIfCancellationRequested();
            if (++i % 200 == 0) progress?.Invoke($"Checked {i:N0} of {files.Count:N0} files…");
            var item = new FindItem { Query = q };
            var name = PathUtil.NameOf(q.RelPath).ToLowerInvariant();

            if (searched.Files.TryGetValue(q.RelPath, out var same) && same.Size == q.Size)
            {
                item.Status = FindStatus.SamePlace;
                item.Locations.Add(same.RelPath);
                // other copies elsewhere are listed too, after the same-place one
                if (byNameSize.TryGetValue((name, q.Size), out var more))
                    item.Locations.AddRange(more.Where(m => !PathUtil.Cmp.Equals(m.RelPath, same.RelPath)).Select(m => m.RelPath).OrderBy(p => p, PathUtil.Cmp));
            }
            else if (byNameSize.TryGetValue((name, q.Size), out var hits))
            {
                item.Status = FindStatus.FoundElsewhere;
                item.Locations.AddRange(hits.Select(h => h.RelPath).OrderBy(p => p, PathUtil.Cmp));
            }
            else if (compareContent && q.Size > 0 && bySize.TryGetValue(q.Size, out var sameSize))
            {
                progress?.Invoke($"Comparing contents: {q.RelPath}");
                var mine = Hash(q.SourcePath, ct);
                if (mine != null)
                    foreach (var c in sameSize)
                    {
                        var abs = Path.Combine(searched.Root, c.RelPath);
                        if (!hashCache.TryGetValue(abs, out var h)) hashCache[abs] = h = Hash(abs, ct);
                        if (h != null && h.AsSpan().SequenceEqual(mine)) item.Locations.Add(c.RelPath);
                    }
                if (item.Locations.Count > 0) item.Status = FindStatus.FoundRenamed;
            }
            if (item.Locations.Count == 0 && byName.TryGetValue(name, out var similar))
            {
                item.Status = FindStatus.Similar;
                item.Locations.AddRange(similar.Select(h => h.RelPath).OrderBy(p => p, PathUtil.Cmp));
            }
            result.Add(item);
        }
        progress?.Invoke($"Checked {files.Count:N0} files");
        return result;
    }

    static void Add<TKey>(Dictionary<TKey, List<FileEntry>> d, TKey key, FileEntry f) where TKey : notnull
    {
        if (!d.TryGetValue(key, out var list)) d[key] = list = new List<FileEntry>();
        list.Add(f);
    }

    /// <summary>SHA-256 of a file, or null when it can't be read (in use, no permission).</summary>
    static byte[]? Hash(string path, CancellationToken ct)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                h.AppendData(buf, 0, n);
            }
            return h.GetHashAndReset();
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public static List<FindQuery> QueriesFor(ScanResult source) =>
        source.Files.Values.OrderBy(f => f.RelPath, PathUtil.Cmp)
            .Select(f => new FindQuery(Path.Combine(source.Root, f.RelPath), f.RelPath, f.Size, f.LastWriteUtc)).ToList();
}
