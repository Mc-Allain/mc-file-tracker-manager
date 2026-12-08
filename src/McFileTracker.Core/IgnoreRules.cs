using System.Text.RegularExpressions;

namespace McFileTracker.Core;

/// <summary>Which folders and files a scan leaves out. The built-in rules can't be removed; the user's folder rules
/// are per target. A rule without a backslash matches a folder with that name anywhere; with a backslash it matches
/// a path from the compared root; a leading backslash (\Old) means that folder right inside the compared root only.
/// All may use * and ?.</summary>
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

    /// <param name="userFolders">the user's folder rules</param>
    /// <param name="userFiles">the user's file rules: a name (notes.txt, *.tmp) matches anywhere; a path
    /// (Projects\notes.txt, or \notes.txt for the top level) is that one file from the compared folder</param>
    public IgnoreRules(IEnumerable<string>? userFolders = null, IEnumerable<string>? userFiles = null)
    {
        foreach (var f in DefaultFolders) _nameRules.Add(Glob(f));
        foreach (var f in DefaultFiles) _fileRules.Add(Glob(f));
        foreach (var raw in userFolders ?? Array.Empty<string>())
        {
            var r = Clean(raw);
            if (r.Length == 0) continue;
            if (r[0] == '\\') _pathRules.Add(Glob(r[1..]));
            else (r.Contains('\\') ? _pathRules : _nameRules).Add(Glob(r));
        }
        foreach (var raw in userFiles ?? Array.Empty<string>())
        {
            var r = Clean(raw);
            if (r.Length == 0) continue;
            if (r[0] == '\\') _filePathRules.Add(Glob(r[1..]));
            else (r.Contains('\\') ? _filePathRules : _fileRules).Add(Glob(r));
        }
    }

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

    /// <param name="relPath">folder path relative to the compared root</param>
    public bool IgnoreFolder(string relPath)
    {
        var name = PathUtil.NameOf(relPath);
        foreach (var r in _nameRules) if (r.IsMatch(name)) return true;
        foreach (var r in _pathRules) if (r.IsMatch(relPath)) return true;
        return false;
    }

    /// <param name="name">the file's name</param>
    /// <param name="relPath">its path relative to the compared root, for "this file only" rules</param>
    public bool IgnoreFile(string name, string? relPath = null)
    {
        foreach (var r in _fileRules) if (r.IsMatch(name)) return true;
        if (relPath != null) foreach (var r in _filePathRules) if (r.IsMatch(relPath)) return true;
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
