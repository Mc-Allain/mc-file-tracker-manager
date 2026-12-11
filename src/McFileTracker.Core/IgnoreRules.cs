using System.Text.RegularExpressions;

namespace McFileTracker.Core;

/// <summary>Which folders and files a scan leaves out. The built-in rules can't be removed; the user's folder rules
/// are per target. A rule without a backslash matches a folder with that name anywhere; with a backslash it matches
/// a path from the compared root; a leading backslash (\Old) means that folder right inside the compared root only.
/// All may use * and ?.</summary>
/// <summary>One rule, and the folders it counts within ("Documents; Videos"; empty = from the compared folder).</summary>
public sealed record IgnoreSpec(string Rule, bool File, string Within = "");

public sealed class IgnoreRules
{
    /// <summary>Folder names the app writes into a target root (versions and logs).</summary>
    public const string VersionsFolder = "_versions";
    public const string AppFolder = "_MCFileTracker";
    public const string MarkerFile = ".mcfiletracker.json";
    public const string TempSuffix = ".mcft-tmp";
    public const string OldSuffix = ".mcft-old";

    public static readonly string[] DefaultFolders = { "$RECYCLE.BIN", "System Volume Information", "found.000" };
    public static readonly string[] DefaultFiles = { "Thumbs.db", "desktop.ini", ".DS_Store", "*" + TempSuffix, "*" + OldSuffix, MarkerFile };
    /// <summary>App folders, ignored only at the target root.</summary>
    public static readonly string[] TargetRootFolders = { VersionsFolder, AppFolder };

    /// <summary>Everything locked, for display.</summary>
    public static IEnumerable<string> DefaultsForDisplay =>
        DefaultFolders.Select(f => f + "  (folder)")
            .Concat(TargetRootFolders.Select(f => f + "  (app folder, backup root only)"))
            .Concat(DefaultFiles.Select(f => f + "  (file)"));

    readonly List<Regex> _nameRules = new();
    readonly List<Regex> _pathRules = new();
    readonly List<Regex> _fileRules = new();
    readonly List<Regex> _filePathRules = new();
    // rules without * or ? (often thousands of "this file only" rules): looked up, not matched one by one
    readonly HashSet<string> _exactNames = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _exactPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _exactFileNames = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _exactFilePaths = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Rules that only count within certain folders ("Within": Documents; Videos).</summary>
    readonly List<WithinRule> _within = new();
    /// <summary>The compared folder's path, folder by folder (without the drive). A "Within" ends at the compared
    /// folder or below it; a Within of several levels may start above it (Medal\Screenshots when comparing it).</summary>
    string[] _rootChain = Array.Empty<string>();
    /// <summary>Where the scanned folder is inside the compared folder (a restore scans a subfolder).</summary>
    string _prefix = "";

    enum Kind { Name, Path, TopLevel }
    sealed record WithinRule(bool File, Kind Kind, Regex Pattern, Regex[][] Parents);

    /// <param name="userFolders">the user's folder rules</param>
    /// <param name="userFiles">the user's file rules: a name (notes.txt, *.tmp) matches anywhere; a path
    /// (Projects\notes.txt, or \notes.txt for the top level) is that one file from the compared folder</param>
    public IgnoreRules(IEnumerable<string>? userFolders = null, IEnumerable<string>? userFiles = null)
        : this((userFolders ?? Array.Empty<string>()).Select(r => new IgnoreSpec(r, false))
            .Concat((userFiles ?? Array.Empty<string>()).Select(r => new IgnoreSpec(r, true)))) { }

    /// <summary>Rules with an optional "Within" each: the folders they count from (none = the compared folder).</summary>
    public IgnoreRules(IEnumerable<IgnoreSpec> specs)
    {
        foreach (var f in DefaultFolders) _nameRules.Add(Glob(f));
        foreach (var f in DefaultFiles) _fileRules.Add(Glob(f));
        foreach (var spec in specs)
        {
            var r = Clean(spec.Rule);
            if (r.Length == 0) continue;
            var kind = r[0] == '\\' ? Kind.TopLevel : r.Contains('\\') ? Kind.Path : Kind.Name;
            var pattern = Glob(kind == Kind.TopLevel ? r[1..] : r);
            var within = ParseWithin(spec.Within);
            if (within.Count > 0 && !IsAnywhere(spec.Within))
            {
                _within.Add(new WithinRule(spec.File, kind, pattern,
                    within.Select(w => w.Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(Glob).ToArray()).ToArray()));
                continue;
            }
            var plain = kind == Kind.TopLevel ? r[1..] : r;
            if (plain.IndexOfAny(new[] { '*', '?' }) < 0)
            {
                if (spec.File) (kind == Kind.Name ? _exactFileNames : _exactFilePaths).Add(plain);
                else (kind == Kind.Name ? _exactNames : _exactPaths).Add(plain);
                continue;
            }
            if (spec.File) (kind == Kind.Name ? _fileRules : _filePathRules).Add(pattern);
            else (kind == Kind.Name ? _nameRules : _pathRules).Add(pattern);
        }
    }

    IgnoreRules(IgnoreRules other, string[] rootChain, string prefix)
    {
        _nameRules = other._nameRules; _pathRules = other._pathRules; _fileRules = other._fileRules;
        _filePathRules = other._filePathRules; _within = other._within;
        _exactNames = other._exactNames; _exactPaths = other._exactPaths; _exactFileNames = other._exactFileNames; _exactFilePaths = other._exactFilePaths;
        _rootChain = rootChain; _prefix = prefix;
    }

    /// <summary>The same rules for a scan of <paramref name="comparedFolder"/> (its name counts for "Within"), or of
    /// the folder <paramref name="scannedRel"/> inside it.</summary>
    public IgnoreRules WithRoot(string comparedFolder, string scannedRel = "")
    {
        var full = PathUtil.Normalize(comparedFolder).TrimEnd('\\');
        var root = Path.GetPathRoot(full) ?? "";
        var inside = full.Length > root.Length ? full[root.Length..] : "";
        return new(this, inside.Split('\\', StringSplitOptions.RemoveEmptyEntries), PathUtil.CleanRel(scannedRel));
    }

    /// <summary>"\Documents\; Videos/" → Documents, Videos (the folders a rule counts within).</summary>
    public static List<string> ParseWithin(string? within) =>
        (within ?? "").Split(';').Select(w => w.Trim().Replace('/', '\\').Trim('\\').Trim()).Where(w => w.Length > 0).Distinct(PathUtil.Cmp).ToList();

    public static string CleanWithin(string? within) => IsAnywhere(within) ? "*" : string.Join("; ", ParseWithin(within));

    /// <summary>"*" as a Within means anywhere (used to override a group's Within for one rule).</summary>
    public static bool IsAnywhere(string? within) => ParseWithin(within).Contains("*");

    /// <summary>Checks a "Within" list: an error, or null when it's fine (empty is fine).</summary>
    public static string? ValidateWithin(string? within)
    {
        foreach (var w in ParseWithin(within))
        {
            if (w.Contains(':')) return $"\"{w}\": use a folder name (e.g. Documents) or a path of folder names (e.g. Documents\\Projects), not a full path.";
            if (w.IndexOfAny(new[] { '<', '>', '"', '|' }) >= 0) return $"\"{w}\" contains characters that can't be in a folder name.";
        }
        return null;
    }

    /// <summary>A Within rule against an item: the compared folder's path, then the folders down to the item. A parent's
    /// last folder must be the compared folder or a folder inside it (its upper levels may be above it), and the item
    /// must be inside the parent.</summary>
    bool MatchesWithin(WithinRule w, string[] chain)
    {
        int n = chain.Length - 1; // the item itself
        int compared = _rootChain.Length - 1; // where the compared folder is in the chain (-1: a drive root, or unknown)
        foreach (var parent in w.Parents)
        {
            int k = parent.Length;
            for (int end = Math.Max(k - 1, compared); end < n; end++)
            {
                bool ok = true;
                for (int i = 0; i < k && ok; i++) ok = parent[i].IsMatch(chain[end - k + 1 + i]);
                if (!ok) continue;
                bool hit = w.Kind switch
                {
                    Kind.Name => w.Pattern.IsMatch(chain[n]),
                    Kind.TopLevel => n - end == 1 && w.Pattern.IsMatch(chain[n]),
                    _ => w.Pattern.IsMatch(string.Join('\\', chain, end + 1, n - end)),
                };
                if (hit) return true;
            }
        }
        return false;
    }

    string[] Chain(string fullRel) => _rootChain.Concat(fullRel.Split('\\', StringSplitOptions.RemoveEmptyEntries)).ToArray();

    /// <summary>A rule as typed → as stored: / becomes \, no trailing \, and a leading \ is kept on a single name
    /// (\Old is only "Old" right inside the compared folder, not every folder called Old).</summary>
    public static string Clean(string? raw)
    {
        var r = (raw ?? "").Trim().Replace('/', '\\');
        bool anchored = r.StartsWith('\\');
        r = r.Trim('\\');
        if (r.Length == 0) return "";
        // a path with a backslash inside already counts from the compared folder
        return anchored && !r.Contains('\\') ? "\\" + r : r;
    }

    /// <summary>The rule that ignores exactly this folder or file (path relative to the compared folder).</summary>
    public static string PathRule(string relFolder)
    {
        var r = PathUtil.CleanRel(relFolder);
        return r.Contains('\\') ? r : "\\" + r;
    }

    /// <summary>True when a file or folder at this relative path is left out: one of its folders is ignored, or
    /// (for a file) the file itself.</summary>
    public bool IsUnderIgnored(string relPath, bool isFolder)
    {
        var clean = PathUtil.CleanRel(relPath);
        var parts = clean.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int folders = isFolder ? parts.Length : parts.Length - 1;
        for (int i = 1; i <= folders; i++)
            if (IgnoreFolder(string.Join('\\', parts, 0, i))) return true;
        return !isFolder && parts.Length > 0 && IgnoreFile(parts[^1], clean);
    }

    static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <param name="relPath">folder path relative to the scanned folder</param>
    public bool IgnoreFolder(string relPath)
    {
        var full = _prefix.Length == 0 ? relPath : PathUtil.JoinRel(_prefix, relPath);
        var name = PathUtil.NameOf(full);
        if (_exactNames.Contains(name) || _exactPaths.Contains(full)) return true;
        foreach (var r in _nameRules) if (r.IsMatch(name)) return true;
        foreach (var r in _pathRules) if (r.IsMatch(full)) return true;
        if (_within.Count > 0)
        {
            var chain = Chain(full);
            foreach (var w in _within) if (!w.File && MatchesWithin(w, chain)) return true;
        }
        return false;
    }

    /// <param name="name">the file's name</param>
    /// <param name="relPath">its path relative to the scanned folder, for path and "Within" rules</param>
    public bool IgnoreFile(string name, string? relPath = null)
    {
        if (_exactFileNames.Contains(name)) return true;
        foreach (var r in _fileRules) if (r.IsMatch(name)) return true;
        if (relPath == null) return false;
        var full = _prefix.Length == 0 ? relPath : PathUtil.JoinRel(_prefix, relPath);
        if (_exactFilePaths.Contains(full)) return true;
        foreach (var r in _filePathRules) if (r.IsMatch(full)) return true;
        if (_within.Count > 0)
        {
            var chain = Chain(full);
            foreach (var w in _within) if (w.File && MatchesWithin(w, chain)) return true;
        }
        return false;
    }

    /// <summary>Checks a user rule before it's added: returns an error message, or null when it's fine.</summary>
    public static string? Validate(string rule)
    {
        var r = Clean(rule);
        if (r.Length == 0) return "Enter a folder name or path.";
        if (r.Contains(':')) return "Use a folder name (e.g. node_modules) or a path inside the compared folders (e.g. Projects\\old), not a full path with a drive letter.";
        if (r.IndexOfAny(new[] { '<', '>', '"', '|' }) >= 0) return "The rule contains characters that can't be in a folder name.";
        return null;
    }
}
