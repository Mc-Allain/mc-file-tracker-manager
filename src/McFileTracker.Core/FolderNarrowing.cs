namespace McFileTracker.Core;

/// <summary>Brings many selected folders down to their common folders, without ever taking in something that wasn't
/// selected: a parent replaces its subfolders only when everything in it (on disk, apart from what's already ignored)
/// is covered: each subfolder is one of the chosen folders, and each loose file is a selected file.</summary>
public static class FolderNarrowing
{
    /// <param name="roots">the compared folders the paths count from (a parent must be covered in each that exists)</param>
    /// <param name="folders">the starting folders (relative), e.g. each selected row's folder</param>
    /// <param name="selectedFiles">the selected files (relative): loose files a parent may contain</param>
    /// <param name="ignored">(root, relPath, isFolder) → already left out, so it doesn't count</param>
    public static List<string> Narrow(IReadOnlyList<string> roots, IEnumerable<string> folders, IEnumerable<string> selectedFiles,
        Func<string, string, bool, bool> ignored)
    {
        var set = new HashSet<string>(folders.Select(PathUtil.CleanRel).Where(f => f.Length > 0), PathUtil.Cmp);
        var files = new HashSet<string>(selectedFiles.Select(PathUtil.CleanRel), PathUtil.Cmp);
        // a folder inside another chosen one is already covered by it
        foreach (var f in set.OrderBy(Depth).ToList())
            if (Ancestors(f).Any(set.Contains)) set.Remove(f);

        // deepest parents first, so a parent is only looked at once its subfolders have been merged
        var queue = new PriorityQueue<string, int>();
        var queued = new HashSet<string>(PathUtil.Cmp);
        void Enqueue(string f)
        {
            var p = PathUtil.ParentRel(f);
            if (p.Length > 0 && queued.Add(p)) queue.Enqueue(p, -Depth(p));
        }
        foreach (var f in set) Enqueue(f);
        while (queue.TryDequeue(out var p, out _))
        {
            if (set.Contains(p) || Ancestors(p).Any(set.Contains)) continue;
            if (!roots.All(r => Covered(r, p, set, files, ignored))) continue;
            set.RemoveWhere(f => PathUtil.Cmp.Equals(f, p) || f.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase));
            set.Add(p);
            Enqueue(p);
        }
        return set.OrderBy(f => f, PathUtil.Cmp).ToList();
    }

    static int Depth(string rel) => rel.Count(c => c == '\\');

    static IEnumerable<string> Ancestors(string rel)
    {
        for (var p = PathUtil.ParentRel(rel); p.Length > 0; p = PathUtil.ParentRel(p)) yield return p;
    }

    /// <summary>True when everything in <paramref name="rel"/> under <paramref name="root"/> is covered (a missing folder
    /// is: nothing there). Can't be read: not covered.</summary>
    static bool Covered(string root, string rel, HashSet<string> set, HashSet<string> files, Func<string, string, bool, bool> ignored)
    {
        var abs = Path.Combine(root, rel);
        if (!Directory.Exists(abs)) return true;
        try
        {
            foreach (var d in Directory.EnumerateDirectories(abs))
            {
                var child = PathUtil.JoinRel(rel, Path.GetFileName(d));
                if (set.Contains(child) || ignored(root, child, true)) continue;
                return false;
            }
            foreach (var f in Directory.EnumerateFiles(abs))
            {
                var child = PathUtil.JoinRel(rel, Path.GetFileName(f));
                if (files.Contains(child) || ignored(root, child, false)) continue;
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; }
    }
}
