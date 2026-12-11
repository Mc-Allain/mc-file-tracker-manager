using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>A target's page. Split over several files: this one has the header, download path, tabs and progress;
/// .Compare.cs the comparison and backup; .Restore.cs restore and drops; .Manage.cs records, presets, history, settings.</summary>
public partial class TargetView : UserControl, IPage
{
    readonly Target _t;
    string? _root;
    TargetLocator.State _state;
    static MainWindow Win => MainWindow.Current!;
    DataStore Store => App.Instance.Store;

    public TargetView(Target t)
    {
        _t = t;
        InitializeComponent();
        _progressTimer.Tick += (_, _) => RenderProgress();
        InitCompare();
        InitRestore();
        InitManage();
        InitFind();
        LoadDeleteQueue();
        UpdateLocation(Win.Volumes);
        AttachedToVisualTree += (_, _) =>
        {
            if (string.IsNullOrEmpty(_t.DownloadPath) && !_t.SkipDownloadPrompt)
                DispatcherTimer.RunOnce(async () => await AskDownloadPath(firstTime: true, onOpen: true), TimeSpan.FromMilliseconds(150));
        };
    }

    // ---------- location and header ----------

    bool Connected => _state == TargetLocator.State.Connected && _root != null;

    void UpdateLocation(IReadOnlyList<VolumeInfo> volumes)
    {
        _root = TargetLocator.FindRoot(_t, volumes);
        _state = TargetLocator.GetState(_t, volumes, _root);
        if (_root != null && _t.LastKnownPath != _root)
        {
            _t.LastKnownPath = _root;
            Store.SaveTargets();
        }
        var vol = volumes.FirstOrDefault(v => v.Serial == _t.VolumeSerial);
        TitleText.Text = _t.Label;
        KindChip.Text = _t.Kind == TargetKind.Drive ? "Drive" : "Folder";
        PathText.Text = _root ?? _t.LastKnownPath;
        StateDot.Classes.Set("on", _state == TargetLocator.State.Connected);
        StateDot.Classes.Set("warn", _state == TargetLocator.State.FolderMissing);
        InfoText.Text = vol == null
            ? (_t.LastBackupUtc is DateTime lb0 ? $"Last backup {PathUtil.Ago(lb0)}" : "No backup yet")
            : $"{(vol.VolumeLabel.Length > 0 ? vol.VolumeLabel + " · " : "")}{vol.Format} · {PathUtil.FormatBytes(vol.FreeBytes)} free of {PathUtil.FormatBytes(vol.TotalBytes)}"
              + (_t.LastBackupUtc is DateTime lb ? $" · last backup {PathUtil.Ago(lb)}" : " · no backup yet");
        StateBox.IsVisible = !Connected;
        StateBoxText.Text = _state == TargetLocator.State.NotConnected
            ? "Not connected. Plug in the drive and this page updates by itself. Folder pairs, pair groups, history and settings still work."
            : "The drive is connected but this folder is missing. If it was moved or renamed, use ⋯ › Re-link on the targets page.";
        UpdateDownloadPath();
        UpdateButtons();
    }

    public void OnDrivesChanged(IReadOnlyList<VolumeInfo> volumes)
    {
        bool was = Connected;
        UpdateLocation(volumes);
        if (was != Connected)
        {
            Win.ShowToast(Connected ? $"\"{_t.Label}\" connected" : $"\"{_t.Label}\" disconnected", error: !Connected);
            if (Connected && TabRestore.IsChecked == true) LoadTree();
            if (!Connected) ClearTree();
        }
    }

    void UpdateButtons()
    {
        if (_busy) return; // the task's lock decides; EndWork calls this again
        CompareBtn.IsEnabled = Connected;
        BackupBtn.IsEnabled = Connected && _results.Count > 0;
        RestoreBtn.IsEnabled = Connected && !string.IsNullOrEmpty(_t.DownloadPath);
        OpenDownloadBtn.IsEnabled = Directory.Exists(_t.DownloadPath);
    }

    void OpenTargetClick(object? s, RoutedEventArgs e)
    {
        if (_root != null && Directory.Exists(_root)) MainWindow.OpenInExplorer(_root);
        else Win.ShowToast("The target isn't connected.", error: true);
    }

    async void RenameClick(object? s, RoutedEventArgs e)
    {
        var name = await Dialogs.Prompt(Win, "Rename target", "Label", _t.Label);
        if (name == null) return;
        _t.Label = name;
        Store.SaveTargets();
        Win.SetCrumb(name);
        UpdateLocation(Win.Volumes);
    }

    // ---------- download path ----------

    void UpdateDownloadPath()
    {
        bool set = !string.IsNullOrEmpty(_t.DownloadPath);
        DownloadText.Text = set ? _t.DownloadPath : "Not set: pick one to compare, restore and drop files";
        DownloadText.Classes.Set("warn", !set);
        if (set && !Directory.Exists(_t.DownloadPath)) DownloadText.Text = _t.DownloadPath + "   (folder not found)";
        ChangeDownloadBtn.Content = set ? "Change…" : "Pick folder…";
        RefreshSources();
    }

    void OpenDownloadClick(object? s, RoutedEventArgs e) => MainWindow.OpenInExplorer(_t.DownloadPath);
    async void ChangeDownloadClick(object? s, RoutedEventArgs e) => await AskDownloadPath(firstTime: false);

    /// <param name="onOpen">asked because the target was opened: "Don't show again" is offered (per target); an action that
    /// needs the path asks anyway</param>
    async Task AskDownloadPath(bool firstTime, bool onOpen = false)
    {
        if (firstTime)
        {
            var d = new DialogWindow("Pick this target's download path", 520);
            d.Body.Children.Add(Ui.Text((onOpen ? "" : "Pick a download path to continue.\n\n")
                + $"Each target has its own download path: a folder on your PC.\n\n• Files you restore from \"{_t.Label}\" are copied there.\n• Put files you want to back up there, then compare it with the target to see what's missing.\n\nYou can change it later."));
            CheckBox? skip = null;
            if (onOpen)
            {
                skip = new CheckBox { Content = Ui.Label("Don't show again for this target"), Name = "SkipDownloadPrompt" };
                ToolTip.SetTip(skip, "You can still set it with Change… on the Download path bar.");
                d.SetFooterLeft(skip);
            }
            bool go = false;
            d.AddButton("Later", "ghost", () => d.Close(), isCancel: true);
            d.AddButton("Pick folder…", "accent", () => { go = true; d.Close(); }, isDefault: true);
            await d.ShowDialog(Win);
            if (skip?.IsChecked == true && !_t.SkipDownloadPrompt)
            {
                _t.SkipDownloadPrompt = true;
                Store.SaveTargets();
            }
            if (!go) return;
        }
        while (true)
        {
            var path = await Dialogs.PickFolder(Win, $"Download path for \"{_t.Label}\"", string.IsNullOrEmpty(_t.DownloadPath) ? null : _t.DownloadPath);
            if (path == null) return;
            path = PathUtil.Normalize(path);
            var root = _root ?? _t.LastKnownPath;
            var nested = TargetLocator.CheckNotNested(path, root);
            if (nested != null)
            {
                await Dialogs.Message(Win, "Pick another folder", nested, error: true);
                continue;
            }
            if (TargetLocator.SameDrive(path, root))
            {
                bool ok = await Dialogs.Confirm(Win, "Same drive",
                    "This folder is on the same drive as the backup target. If that drive fails, both are lost. Use it anyway?",
                    okText: "Use it anyway", cancelText: "Pick another");
                if (!ok) continue;
            }
            _t.DownloadPath = path;
            Store.SaveTargets();
            UpdateDownloadPath();
            UpdateButtons();
            if (_currentSource?.Kind == "download") ClearResults("The download path changed. Compare again (F5).");
            Win.ShowToast("Download path saved");
            return;
        }
    }

    // ---------- tabs ----------

    void TabClick(object? s, RoutedEventArgs e) => ShowTab();

    void ShowTab()
    {
        PanelCompare.IsVisible = TabCompare.IsChecked == true;
        PanelFind.IsVisible = TabFind.IsChecked == true;
        PanelDupes.IsVisible = TabDupes.IsChecked == true;
        if (PanelDupes.IsVisible) { InitDupes(); ShowDupIgnores(); }
        PanelPairs.IsVisible = TabPairs.IsChecked == true;
        PanelDelete.IsVisible = TabDelete.IsChecked == true;
        PanelRestore.IsVisible = TabRestore.IsChecked == true;
        PanelHistory.IsVisible = TabHistory.IsChecked == true;
        PanelSettings.IsVisible = TabSettings.IsChecked == true;
        if (PanelRestore.IsVisible && Tree.ItemsSource == null) LoadTree();
        if (PanelHistory.IsVisible) LoadHistory();
        if (PanelDelete.IsVisible) LoadDeleteQueue();
    }

    void SelectTab(RadioButton tab)
    {
        tab.IsChecked = true;
        ShowTab();
    }

    // ---------- hotkeys ----------

    public bool HandleKey(KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers == KeyModifiers.Control;
        if (_busy)
        {
            // while a task runs, only looking around: tabs and the search box, and only with the progress minimized
            if (!_minimized || !ctrl) return false;
            var vtabs = new[] { TabCompare, TabFind, TabPairs, TabRestore, TabDelete, TabHistory, TabSettings, TabDupes };
            int vn = e.Key switch { Key.D1 => 1, Key.D2 => 2, Key.D3 => 3, Key.D4 => 4, Key.D5 => 5, Key.D6 => 6, Key.D7 => 7, Key.D8 => 8, _ => 0 };
            if (vn > 0) { SelectTab(vtabs[vn - 1]); return true; }
            if (e.Key == Key.F) { SelectTab(TabCompare); SearchBox.Focus(); SearchBox.SelectAll(); return true; }
            return false;
        }
        if (ctrl)
        {
            // Check duplicates came later: Ctrl+8, so the other tabs keep their keys
            var tabs = new[] { TabCompare, TabFind, TabPairs, TabRestore, TabDelete, TabHistory, TabSettings, TabDupes };
            int n = e.Key switch { Key.D1 => 1, Key.D2 => 2, Key.D3 => 3, Key.D4 => 4, Key.D5 => 5, Key.D6 => 6, Key.D7 => 7, Key.D8 => 8, _ => 0 };
            if (n > 0) { SelectTab(tabs[n - 1]); return true; }
            switch (e.Key)
            {
                case Key.F: SelectTab(TabCompare); SearchBox.Focus(); SearchBox.SelectAll(); return true;
                case Key.B: SelectTab(TabCompare); BackupClick(null, new RoutedEventArgs()); return true;
                case Key.E: ExportClick(null, new RoutedEventArgs()); return true;
                case Key.R: SelectTab(TabRestore); RestoreClick(null, new RoutedEventArgs()); return true;
            }
        }
        if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None)
        {
            if (TabRestore.IsChecked == true) LoadTree();
            else if (TabFind.IsChecked == true) FindClick(null, new RoutedEventArgs());
            else if (TabDupes.IsChecked == true) DupClick(null, new RoutedEventArgs());
            else { SelectTab(TabCompare); CompareClick(null, new RoutedEventArgs()); }
            return true;
        }
        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && PanelCompare.IsVisible && ResultsGrid.IsKeyboardFocusWithin)
        {
            ToggleSelectedRows();
            return true;
        }
        return false;
    }

    // ---------- work and progress ----------

    bool _busy;
    CancellationTokenSource? _cts;
    PauseGate? _pause;
    CopyProgress? _progress;
    string _progressText = "";
    readonly Stopwatch _watch = new();
    readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public bool IsBusy => _busy;
    public Target Target => _t;
    public void CancelWork() { _pause?.Resume(); _cts?.Cancel(); }
    bool _minimized;
    bool _cancelling;

    CancellationToken BeginWork(string title, PauseGate? pause = null)
    {
        _busy = true;
        _cts = new CancellationTokenSource();
        _pause = pause;
        _progress = null;
        _progressText = "";
        OvTitle.Text = title;
        OvFile.Text = "";
        OvStats.Text = "";
        OvBar.IsIndeterminate = true;
        OvPause.IsVisible = pause != null;
        OvPause.Content = "Pause";
        OvCancel.IsEnabled = true;
        _cancelling = false;
        // a task started from the bar-sized progress (e.g. restore's second step) stays minimized
        Overlay.IsVisible = !_minimized;
        SetLocked(true);
        Win.WorkStarted(this);
        _watch.Restart();
        _progressTimer.Start();
        RenderProgress();
        return _cts.Token;
    }

    /// <summary>Ends the work; returns how long it took.</summary>
    TimeSpan EndWork()
    {
        _progressTimer.Stop();
        _watch.Stop();
        Overlay.IsVisible = false;
        _busy = false;
        _cts?.Dispose();
        _cts = null;
        _pause = null;
        Win.WorkEnded(this);
        // finished while minimized: come back to this page so the results are in view
        if (_minimized)
        {
            _minimized = false;
            Win.ShowPage(this);
        }
        SetLocked(false);
        return _watch.Elapsed;
    }

    /// <summary>While a task runs, everything that starts another task or changes this target is disabled;
    /// looking around (tabs, filters, search, scrolling, Explorer, CSV) still works.</summary>
    void SetLocked(bool locked)
    {
        var extra = new Control[] { CtxQPc, CtxQBk, FindQPc, FindQBk, DqCtxRemove, SettingsBody, CtxIgn, CtxIgnFile, FindIgnAMenu, FindIgnBMenu, FindIgnFAMenu, FindIgnFBMenu };
        foreach (var c in this.GetLogicalDescendants().OfType<Control>().Where(c => Equals(c.Tag, "lock")).Concat(extra))
            c.IsEnabled = !locked;
        if (locked) return;
        UpdateButtons();
        if (_treeRoots.Count > 0) UpdateRestoreSelection();
        DqDeleteBtn.IsEnabled = _t.DeleteQueue.Count > 0;
        // settings' ignore list rows are rebuilt with their own buttons; nothing else to restore
    }

    void MinimizeClick(object? s, RoutedEventArgs e) => MinimizeProgress();

    public void MinimizeProgress()
    {
        if (!_busy) return;
        _minimized = true;
        Overlay.IsVisible = false;
        Win.ShowMini(true);
        RenderProgress();
    }

    /// <summary>Back to the full progress on this page (from the bar, or when the task needs an answer).</summary>
    public void ExpandProgress()
    {
        if (!_busy) return;
        Win.ShowPage(this);
        _minimized = false;
        Overlay.IsVisible = true;
        Win.ShowMini(false);
    }

    public void TogglePause() => PauseClick(null, new RoutedEventArgs());
    public void CancelFromUi() => CancelClick(null, new RoutedEventArgs());

    void SetProgressText(string text) => _progressText = text;
    void SetProgress(CopyProgress p) => _progress = p;

    void RenderProgress()
    {
        var p = _progress;
        if (p == null)
        {
            OvFile.Text = _progressText;
            UpdateMini();
            return;
        }
        OvBar.IsIndeterminate = false;
        OvBar.Value = p.BytesTotal > 0 ? 100.0 * p.BytesDone / p.BytesTotal : (p.FilesTotal > 0 ? 100.0 * p.FilesDone / p.FilesTotal : 0);
        OvFile.Text = p.CurrentFile;
        var secs = Math.Max(0.5, _watch.Elapsed.TotalSeconds);
        double speed = p.BytesDone / secs;
        string eta = speed > 1 && p.BytesTotal > p.BytesDone ? Eta(TimeSpan.FromSeconds((p.BytesTotal - p.BytesDone) / speed)) : "";
        OvStats.Text = $"{p.FilesDone:N0} of {p.FilesTotal:N0} files · {PathUtil.FormatBytes(p.BytesDone)} of {PathUtil.FormatBytes(p.BytesTotal)} · {PathUtil.FormatBytes((long)speed)}/s"
            + (eta.Length > 0 ? $" · about {eta} left" : "") + (_pause?.IsPaused == true ? " · PAUSED" : "");
        UpdateMini();
    }

    void UpdateMini()
    {
        if (!_busy) return;
        var stats = OvStats.Text is { Length: > 0 } st ? st : OvFile.Text ?? "";
        Win.UpdateMini(OvTitle.Text ?? "", _t.Label, OvBar.IsIndeterminate, OvBar.Value, stats,
            _pause != null, OvPause.Content as string == "Resume", _cancelling); // paused by you, not while a question waits
    }

    static string Eta(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(1, t.Seconds)} s";

    void PauseClick(object? s, RoutedEventArgs e)
    {
        if (_pause == null) return;
        if (_pause.IsPaused) { _pause.Resume(); OvPause.Content = "Pause"; _watch.Start(); }
        else { _pause.Pause(); OvPause.Content = "Resume"; _watch.Stop(); }
        RenderProgress();
    }

    void CancelClick(object? s, RoutedEventArgs e)
    {
        OvCancel.IsEnabled = false;
        OvTitle.Text = "Cancelling…";
        _cancelling = true;
        CancelWork();
        RenderProgress();
    }

    /// <summary>A Windows notification for work that took a while (you may have switched to something else).</summary>
    void NotifyIfLong(TimeSpan took, string title, string text, bool error = false)
    {
        if (took.TotalSeconds >= 10) App.Instance.Notifier.Show(title, text, error);
    }

    string AppLogPath(string kind)
    {
        Directory.CreateDirectory(Store.LogsFolder);
        return Path.Combine(Store.LogsFolder, $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{kind}_{Sanitize(_t.Label)}.log");
    }

    static string Sanitize(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));

    void AddHistory(HistoryKind kind, string title, string summary, int files, long bytes, int errors, bool cancelled, RunLog? log, string? logFile)
    {
        var entry = new HistoryEntry
        {
            Kind = kind, Title = title, Summary = summary, Files = files, Bytes = bytes, Errors = errors, Cancelled = cancelled,
            LogFile = logFile, Details = log?.Lines.Take(3000).ToList() ?? new(),
        };
        try { Store.AddHistory(_t.Id, entry); } catch (Exception ex) { Program.LogError("History", ex); }
        if (PanelHistory.IsVisible) LoadHistory();
    }

    public void SaveUiState() => SaveGridState();
}
