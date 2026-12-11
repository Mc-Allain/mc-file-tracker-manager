using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Avalonia;
using McFileTracker.Core;

namespace McFileTracker.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One row of the comparison grid. Folder rows (new folder, folder only in backup) can be expanded to show their files.</summary>
public sealed class ResultRow : Observable
{
    public CompareItem Item { get; }
    public CompareResult Result { get; }
    public ResultRow? Parent { get; }
    public List<ResultRow> Children { get; } = new();
    public string RecordName { get; }
    readonly Action _onCheckChanged;
    readonly long _videoLimit;

    public ResultRow(CompareItem item, CompareResult result, ResultRow? parent, string recordName, long videoLimitBytes, Action onCheckChanged)
    {
        Item = item;
        Result = result;
        Parent = parent;
        RecordName = recordName;
        _videoLimit = videoLimitBytes;
        _onCheckChanged = onCheckChanged;
        foreach (var c in item.Children) Children.Add(new ResultRow(c, result, this, recordName, videoLimitBytes, onCheckChanged));
        // nothing is ticked by default: you tick what to back up (or "Tick all shown")
        _checked = item.CanBackUp ? false : null;
    }

    /// <summary>Section header for pair groups: the folder pair's name and its counts.</summary>
    public string Group { get; set; } = "";

    public bool CanCheck => Item.CanBackUp;
    public bool HasChildren => Children.Count > 0;
    public int Depth => Parent == null ? 0 : 1;
    public Thickness Indent => new(Depth * 22, 0, 0, 0);

    bool? _checked;
    public bool? IsChecked
    {
        get => _checked;
        set
        {
            if (!CanCheck || _checked == value) return;
            var v = value ?? true;
            SetCheckedSilently(v);
            foreach (var c in Children) c.SetCheckedSilently(v);
            Parent?.RecomputeFromChildren();
            _onCheckChanged();
        }
    }

    internal void SetCheckedSilently(bool? v)
    {
        if (_checked == v) return;
        _checked = v;
        Raise(nameof(IsChecked));
    }

    void RecomputeFromChildren()
    {
        int on = Children.Count(c => c._checked == true);
        SetCheckedSilently(on == 0 ? false : on == Children.Count ? true : null);
    }

    bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; Raise(); Raise(nameof(Expander)); }
    }
    public string Expander => HasChildren ? (IsExpanded ? "▾" : "▸") : "";

    public string StatusText => Item.Status switch
    {
        ItemStatus.New => "New",
        ItemStatus.NewFolder => "New folder",
        ItemStatus.Modified => "Modified",
        ItemStatus.Unchanged => "Unchanged",
        ItemStatus.OnlyInBackup => "Only in backup",
        ItemStatus.OnlyInBackupFolder => "Folder only in backup",
        _ => "",
    };
    public bool IsNewStatus => Item.Status is ItemStatus.New or ItemStatus.NewFolder;
    public bool IsModifiedStatus => Item.Status == ItemStatus.Modified;
    public bool IsOnlyBackupStatus => Item.Status is ItemStatus.OnlyInBackup or ItemStatus.OnlyInBackupFolder;
    public bool IsUnchangedStatus => Item.Status == ItemStatus.Unchanged;

    /// <summary>Children show their path inside the folder row above them.</summary>
    public string PathText => Parent == null
        ? (Item.IsFolder ? Item.RelPath + "\\" : Item.RelPath)
        : Item.RelPath[(Parent.Item.RelPath.Length + 1)..];
    public string SizeText => PathUtil.FormatBytes(Item.Size);
    public string PcDate => Item.SourceTimeUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
    public string BackupDate => Item.BackupTimeUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";

    public bool IsLargeVideoUpdate => Item.Status == ItemStatus.Modified && VideoTypes.IsVideo(Item.RelPath) && (Item.BackupSize ?? 0) > _videoLimit;

    public string Note
    {
        get
        {
            if (Item.Status == ItemStatus.NewFolder)
            {
                int found = Children.Count(c => c.FoundElsewhere != null);
                return Ui.N(Item.FileCount, "file", "files") + (found > 0 ? $" · {found:N0} already in backup elsewhere" : "");
            }
            if (FoundElsewhere != null) return FoundElsewhere;
            if (Item.Status == ItemStatus.OnlyInBackupFolder) return Ui.N(Item.FileCount, "file", "files") + " · kept, never deleted";
            if (Item.Status == ItemStatus.Modified)
            {
                if (Item.BackupIsNewer) return "⚠ backup's copy is newer · not ticked";
                if (IsLargeVideoUpdate) return "large video · you decide on its old version";
                return "old version → _versions";
            }
            return "";
        }
    }
    public bool NoteIsWarning => Item.BackupIsNewer || IsLargeVideoUpdate;

    string? _foundElsewhere;
    /// <summary>Set by "Search whole backup": where this new file already is in the backup (another folder).</summary>
    public string? FoundElsewhere
    {
        get => _foundElsewhere;
        set { _foundElsewhere = value; Raise(); Raise(nameof(Note)); Raise(nameof(HasFoundTag)); Raise(nameof(FoundTag)); Parent?.Raise(nameof(Note)); }
    }
    public bool HasFoundTag => _foundElsewhere != null;
    public string FoundTag => _foundElsewhere?.StartsWith("already") == true ? "in backup elsewhere" : "similar in backup";

    public string SourcePath => Path.Combine(Result.Session.SourceRoot, Item.RelPath);
    public string BackupPath => Path.Combine(Result.Session.TargetCompareRoot, Item.RelPath);

    /// <summary>The files under this row (itself when it's a file).</summary>
    public IEnumerable<ResultRow> Leaves => Children.Count > 0 ? Children : new[] { this };
}

/// <summary>A folder or file of the target, in the Restore tab's tree. Folders load their contents when opened.</summary>
public sealed class TreeNode : Observable
{
    public string Name { get; }
    public string RelPath { get; }
    public bool IsDir { get; }
    public long Size { get; }
    public TreeNode? Parent { get; }
    readonly Action? _onCheckChanged;
    public ObservableCollection<TreeNode> Children { get; } = new();
    bool _loaded;
    public Func<TreeNode, List<TreeNode>>? Loader { get; init; }

    public TreeNode(string name, string relPath, bool isDir, long size, TreeNode? parent, Action? onCheckChanged)
    {
        Name = name;
        RelPath = relPath;
        IsDir = isDir;
        Size = size;
        Parent = parent;
        _onCheckChanged = onCheckChanged;
        if (isDir) Children.Add(new TreeNode("Loading…", "", false, 0, null, null) { _placeholder = true });
        _checked = parent?._checked == true;
    }

    public string Icon => IsDir ? "📁" : "📄";
    public string SizeText => IsDir ? "" : PathUtil.FormatBytes(Size);
    bool _placeholder;
    public bool IsReal => !_placeholder;

    bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            if (value) EnsureLoaded();
            Raise();
        }
    }

    public void EnsureLoaded()
    {
        if (_loaded || !IsDir || Loader == null) return;
        _loaded = true;
        Children.Clear();
        foreach (var c in Loader(this)) Children.Add(c);
    }

    bool? _checked;
    public bool? IsChecked
    {
        get => _checked;
        set
        {
            if (!IsReal || _checked == value) return;
            var v = value ?? true;
            SetDown(v);
            _explicit = v; // ticked by the user (not just because of a parent or child)
            Parent?.RecomputeUp();
            _onCheckChanged?.Invoke();
        }
    }

    void SetDown(bool v)
    {
        _checked = v;
        _explicit = false;
        Raise(nameof(IsChecked));
        foreach (var c in Children) if (c.IsReal) c.SetDown(v);
    }

    void RecomputeUp()
    {
        var real = Children.Where(c => c.IsReal).ToList();
        int on = real.Count(c => c._checked == true);
        bool anyPartial = real.Any(c => c._checked == null);
        _checked = anyPartial ? null : on == 0 ? false : on == real.Count ? true : null;
        Raise(nameof(IsChecked));
        Parent?.RecomputeUp();
    }

    bool _explicit;

    /// <summary>The items the user ticked themselves (deepest first), e.g. for "create folders only": ticking the only
    /// folder inside a parent also shows the parent as ticked, but only the folder the user ticked counts here.</summary>
    bool ExplicitBelow() => Children.Any(c => c.IsReal && (c._explicit || c.ExplicitBelow()));

    public void CollectExplicit(List<string> into)
    {
        if (!IsReal || _checked == false) return;
        if (_checked == true && (_explicit || !ExplicitBelow())) { into.Add(RelPath); return; }
        foreach (var c in Children) c.CollectExplicit(into);
    }

    /// <summary>The ticked paths: a fully ticked folder counts as one entry (everything under it).</summary>
    public void CollectSelected(List<string> into)
    {
        if (!IsReal) return;
        if (_checked == true) { into.Add(RelPath); return; }
        if (_checked == null) foreach (var c in Children) c.CollectSelected(into);
    }
}

public sealed class RecordRow
{
    public Record Record { get; init; } = null!;
    public string Name => Record.Name;
    public string Line { get; init; } = "";
    public string? Warning { get; init; }
    public bool HasWarning => Warning != null;
}

public sealed class PresetRow
{
    public Preset Preset { get; init; } = null!;
    public string Name => Preset.Name;
    public string Line { get; init; } = "";
}

public sealed class HistoryRow
{
    public HistoryEntry Entry { get; init; } = null!;
    public string When => Entry.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string Kind => Entry.Kind switch { HistoryKind.Backup => "Backup", HistoryKind.Restore => "Restore", HistoryKind.Stage => "Copied in", HistoryKind.Delete => "Delete", _ => "Compare" };
    public string Title => Entry.Title;
    public string Summary => Entry.Summary + (Entry.Cancelled ? " · cancelled" : "") + (Entry.Errors > 0 ? $" · {Entry.Errors} errors" : "");
}

public sealed class SourceOption
{
    public string Kind { get; init; } = "download"; // download | record | preset
    public string Id { get; init; } = "";
    public string Display { get; init; } = "";
    public override string ToString() => Display;
}
