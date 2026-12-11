using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Layout;
using Avalonia.Threading;
using McFileTracker.Core;

namespace McFileTracker.App;

/// <summary>What the main window needs from the page it shows.</summary>
public interface IPage
{
    /// <summary>Hotkeys for this page; true when handled.</summary>
    bool HandleKey(KeyEventArgs e);
    void OnDrivesChanged(IReadOnlyList<VolumeInfo> volumes);
    /// <summary>A copy or scan is running.</summary>
    bool IsBusy { get; }
    void CancelWork();
    /// <summary>Null when files can be dropped here, otherwise why not.</summary>
    string? DropBlockedReason { get; }
    Task DropAsync(IReadOnlyList<string> paths);
    void SaveUiState() { }
}

public partial class MainWindow : Window
{
    public static MainWindow? Current { get; private set; }
    DataStore Store => App.Instance.Store;
    readonly DispatcherTimer _driveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    string _driveSig = "";
    bool _polling;
    bool _closingConfirmed;
    public IReadOnlyList<VolumeInfo> Volumes { get; private set; } = Array.Empty<VolumeInfo>();

    public MainWindow()
    {
        InitializeComponent();
        Current = this;
        var s = Store.Settings;
        Width = Math.Max(900, s.WindowWidth);
        Height = Math.Max(600, s.WindowHeight);
        if (s.WindowX is int x && s.WindowY is int y && OnScreen(x, y))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(x, y);
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        (s.Theme switch { "Light" => ThemeLight, "Dark" => ThemeDark, _ => ThemeSystem }).IsChecked = true;

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Volumes = VolumeInfo.All();
        _driveSig = Sig(Volumes);
        ShowHome();
        _driveTimer.Tick += async (_, _) => await PollDrives();
        _driveTimer.Start();
    }

    static bool OnScreen(int x, int y) => x > -200 && y > -50 && x < 10000 && y < 10000;

    static string Sig(IEnumerable<VolumeInfo> v) => string.Join("|", v.Select(x => x.Root + x.Serial));

    /// <summary>Drives are checked every 2 seconds, so plugging in or removing a drive updates the page by itself.</summary>
    async Task PollDrives()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var vols = await Task.Run(VolumeInfo.All);
            var sig = Sig(vols);
            Volumes = vols;
            if (sig != _driveSig)
            {
                _driveSig = sig;
                CurrentPage?.OnDrivesChanged(vols);
                App.Instance.Sync.Schedule(allHistory: true); // a target that just connected gets its copy updated
            }
        }
        catch { }
        finally { _polling = false; }
    }

    public async Task RefreshDrivesNow()
    {
        Volumes = await Task.Run(VolumeInfo.All);
        _driveSig = Sig(Volumes);
        CurrentPage?.OnDrivesChanged(Volumes);
    }

    IPage? CurrentPage => Host.Content as IPage;

    public void ShowHome()
    {
        CurrentPage?.SaveUiState();
        Host.Content = new HomeView();
        CrumbSep.IsVisible = CrumbTarget.IsVisible = false;
        DropHint.Text = "";
    }

    public void ShowTarget(Target t)
    {
        if (_working is { IsBusy: true } w)
        {
            if (w.Target.Id == t.Id) { ShowPage(w); return; }
            ShowToast($"Wait for the task on \"{w.Target.Label}\" to finish, or cancel it, before opening another target.", error: true);
            return;
        }
        Host.Content = new TargetView(t);
        CrumbSep.IsVisible = CrumbTarget.IsVisible = true;
        CrumbTarget.Text = t.Label;
        DropHint.Text = "Drop files here to copy them into the download path";
    }

    /// <summary>Shows a target page that already exists (the one with a running task).</summary>
    public void ShowPage(TargetView page)
    {
        if (Host.Content == page) return;
        CurrentPage?.SaveUiState();
        Host.Content = page;
        CrumbSep.IsVisible = CrumbTarget.IsVisible = true;
        CrumbTarget.Text = page.Target.Label;
        DropHint.Text = "Drop files here to copy them into the download path";
        page.OnDrivesChanged(Volumes);
    }

    public bool IsShowing(TargetView page) => Host.Content == page;

    // ---------- a running task, minimized ----------

    TargetView? _working;
    int _tbState = -1;
    int _tbValue = -1;

    /// <summary>True (with a message) while a task runs: other targets can't be added, removed or changed meanwhile.</summary>
    public bool BlockedByWork()
    {
        if (_working is not { IsBusy: true } w) return false;
        ShowToast($"Wait for the task on \"{w.Target.Label}\" to finish, or cancel it.", error: true);
        return true;
    }

    public void WorkStarted(TargetView page) => _working = page;

    public void WorkEnded(TargetView page)
    {
        if (_working == page) _working = null;
        ShowMini(false);
        SetTaskbar(0, 0);
    }

    public void ShowMini(bool show)
    {
        MiniBar.IsVisible = show;
        Toasts.Margin = new Thickness(0, 0, 18, show ? 80 : 18); // keep toasts off the bar's buttons
    }

    public void UpdateMini(string title, string target, bool indeterminate, double value, string stats, bool canPause, bool paused, bool cancelling)
    {
        MiniTitle.Text = title;
        MiniTarget.Text = target;
        MiniProgress.IsIndeterminate = indeterminate;
        if (!indeterminate) MiniProgress.Value = value;
        MiniStats.Text = stats;
        MiniPause.IsVisible = canPause;
        MiniPause.Content = paused ? "Resume" : "Pause";
        MiniCancel.IsEnabled = !cancelling;
        SetTaskbar(indeterminate ? 1 : paused ? 8 : 2, indeterminate ? 0 : (int)Math.Round(value * 10));
    }

    /// <summary>Progress on the app's taskbar button: 0 none, 1 busy, 2 normal (green), 8 paused (yellow). value is 0–1000.</summary>
    void SetTaskbar(int state, int value)
    {
        if (state == _tbState && value == _tbValue) return;
        _tbState = state;
        _tbValue = value;
        var h = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        TaskbarProgress.Set(h, state, value, 1000);
    }

    void MiniPauseClick(object? s, RoutedEventArgs e) => _working?.TogglePause();
    void MiniCancelClick(object? s, RoutedEventArgs e) => _working?.CancelFromUi();
    void MiniShowClick(object? s, RoutedEventArgs e) => _working?.ExpandProgress();

    public void SetCrumb(string label) => CrumbTarget.Text = label;

    async void HomeClick(object? sender, RoutedEventArgs e) => await GoHome();

    async Task GoHome()
    {
        if (CurrentPage is HomeView) return;
        // a running task keeps going; its progress shrinks to the bar at the bottom
        if (CurrentPage is TargetView { IsBusy: true } tv) tv.MinimizeProgress();
        ShowHome();
        await Task.CompletedTask;
    }

    void ThemeClick(object? sender, RoutedEventArgs e)
    {
        var theme = ThemeLight.IsChecked == true ? "Light" : ThemeDark.IsChecked == true ? "Dark" : "System";
        Store.Settings.Theme = theme;
        App.Instance.ApplyTheme(theme);
        Store.SaveSettings();
    }

    // ---------- hotkeys ----------

    void OnKey(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key == Key.F1) { e.Handled = true; HotkeysClick(null, new RoutedEventArgs()); return; }
        if (ctrl && e.Key == Key.OemComma) { e.Handled = true; SettingsClick(null, new RoutedEventArgs()); return; }
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left) { e.Handled = true; _ = GoHome(); return; }
        if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None && FocusManager?.GetFocusedElement() is not TextBox)
        {
            e.Handled = true;
            _ = GoHome();
            return;
        }
        if (CurrentPage?.HandleKey(e) == true) e.Handled = true;
    }

    public static readonly (string Keys, string What)[] HotkeyList =
    {
        ("F5", "Compare / search / reload the current tab, or refresh drives on the targets page"),
        ("Ctrl+F", "Search the results"),
        ("Ctrl+B", "Back up the ticked files"),
        ("Ctrl+R", "Restore the ticked files (Restore tab)"),
        ("Ctrl+E", "Export the results to CSV"),
        ("Space", "Tick / untick the selected rows"),
        ("Ctrl+1 … Ctrl+7", "Switch tabs on a target page"),
        ("Alt+← or Backspace", "Back to targets"),
        ("Ctrl+,", "Settings"),
        ("F1", "This list"),
        ("Esc", "Close a dialog"),
    };

    async void HotkeysClick(object? sender, RoutedEventArgs e)
    {
        var d = new DialogWindow("Hotkeys", 520);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*"), RowSpacing = 6 };
        int row = 0;
        foreach (var (keys, what) in HotkeyList)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = Ui.Text(keys, "mono");
            var w = Ui.Text(what);
            Grid.SetRow(k, row); Grid.SetRow(w, row); Grid.SetColumn(w, 1);
            grid.Children.Add(k); grid.Children.Add(w);
            row++;
        }
        d.Body.Children.Add(grid);
        d.AddButton("Close", "accent", () => d.Close(), isDefault: true, isCancel: true);
        await d.ShowDialog(this);
    }

    async void SettingsClick(object? sender, RoutedEventArgs e)
    {
        var s = Store.Settings;
        var d = new DialogWindow("Settings", 540);
        var verify = new CheckBox { Content = "Check every copy by reading it back (safer, a little slower)", IsChecked = s.VerifyCopies };
        var notify = new CheckBox { Content = "Windows notification when a long backup, restore or compare finishes", IsChecked = s.Notifications };
        d.Body.Children.Add(verify);
        d.Body.Children.Add(notify);
        d.Body.Children.Add(Ui.Button("Send a test notification", "ghost small", (_, _) =>
        {
            bool was = s.Notifications;
            s.Notifications = true;
            App.Instance.Notifier.Show("MC File Tracker Manager", "Notifications work.");
            s.Notifications = was;
        }));
        d.Body.Children.Add(Ui.Text("App data (targets, folder pairs, pair groups, history and logs)", "muted"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Ui.Mono(Store.Folder));
        row.Children.Add(Ui.Button("Open", "ghost small", (_, _) => OpenInExplorer(Store.Folder)));
        d.Body.Children.Add(row);
        d.Body.Children.Add(Ui.Text("Your targets and their settings are also kept as earlier versions (the last 10), and each target's settings and history are copied onto the target itself.", "muted", "small"));
        var restoreBtn = Ui.Button("Restore an earlier version…", "ghost small", async (_, _) => { d.Close(); await RestoreEarlierVersion(); });
        restoreBtn.Name = "RestoreVersionBtn";
        d.Body.Children.Add(restoreBtn);
        d.Body.Children.Add(Ui.Text("The theme is picked at the top right. Ignored folders and the video size limit are set per target, on its Settings tab.", "muted", "small"));
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Save", "accent", () =>
        {
            s.VerifyCopies = verify.IsChecked == true;
            s.Notifications = notify.IsChecked == true;
            Store.SaveSettings();
            d.Close();
        }, isDefault: true);
        await d.ShowDialog(this);
    }

    /// <summary>Lists the kept versions of the targets list and puts the chosen one back (the current one is kept too).</summary>
    public async Task RestoreEarlierVersion()
    {
        if (BlockedByWork()) return;
        var versions = Store.ListBackups();
        var d = new DialogWindow("Restore an earlier version", 640);
        if (versions.Count == 0)
        {
            d.Body.Children.Add(Ui.Text("No earlier versions yet. A version is kept the first time the targets are saved in each run, then at most every 10 minutes.", "muted"));
            d.AddButton("Close", "accent", () => d.Close(), isDefault: true, isCancel: true);
            await d.ShowDialog(this);
            return;
        }
        d.Body.Children.Add(Ui.Text("Pick the version to put back. It replaces your targets and their settings (folder pairs, pair groups, ignored folders and files, download paths). "
            + "History isn't changed. The current version is kept too, so you can come back to it.", "muted"));
        var list = new StackPanel { Spacing = 6 };
        RadioButton? firstRb = null;
        foreach (var v in versions)
        {
            var what = v.Targets == null ? "can't be read"
                : v.Targets.Count == 0 ? "no targets"
                : string.Join(", ", v.Targets.Select(t => $"{t.Label} ({Ui.N(t.Records.Count, "pair", "pairs")}, {Ui.N(t.IgnoredFolders.Count + t.IgnoredFiles.Count, "ignore rule", "ignore rules")})"));
            var rb = new RadioButton { GroupName = "ver", Content = Ui.Label($"{v.Time:ddd d MMM yyyy, h:mm tt}   ·   {what}"), Tag = v.Path, IsEnabled = v.Targets != null };
            if (firstRb == null && v.Targets != null) { firstRb = rb; rb.IsChecked = true; }
            list.Children.Add(rb);
        }
        d.Body.Children.Add(new ScrollViewer { MaxHeight = 360, Content = list });
        string? chosen = null;
        d.AddButton("Cancel", "ghost", () => d.Close(), isCancel: true);
        d.AddButton("Restore…", "accent", () => { chosen = list.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string; d.Close(); }, isDefault: true);
        await d.ShowDialog(this);
        if (chosen == null) return;
        bool ok = await Dialogs.Confirm(this, "Restore this version?",
            "Your targets and their settings go back to how they were then. The current version is kept as an earlier version, so this can be undone the same way.",
            okText: "Restore");
        if (!ok) return;
        try
        {
            Store.RestoreBackup(chosen);
            ShowHome();
            ShowToast($"Restored the version from {File.GetLastWriteTime(chosen):d MMM, h:mm tt}");
        }
        catch (Exception ex) { await Dialogs.Message(this, "Can't restore", ex.Message, error: true); }
    }

    // ---------- drag and drop ----------

#pragma warning disable CS0618 // Data.GetFiles: works in 11.3
    void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.Data.Contains(DataFormats.Files)) { e.DragEffects = DragDropEffects.None; return; }
        var reason = CurrentPage?.DropBlockedReason ?? "Open a target first.";
        e.DragEffects = reason == null ? DragDropEffects.Copy : DragDropEffects.None;
        DropTitle.Text = reason == null ? "Drop to copy into the download path" : "Can't drop here";
        DropText.Text = reason ?? "The files are copied (never moved). Files already there are skipped.";
        DropOverlay.IsVisible = true;
    }

    async void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        if (CurrentPage == null || CurrentPage.DropBlockedReason != null) return;
        var paths = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => p != null).Cast<string>().ToList();
        if (paths == null || paths.Count == 0) return;
        await CurrentPage.DropAsync(paths);
    }
#pragma warning restore CS0618

    // ---------- toasts ----------

    public void ShowToast(string text, bool error = false)
    {
        var b = new Border { Child = new TextBlock { Text = text }, Margin = new Thickness(0), BoxShadow = new Avalonia.Media.BoxShadows(new Avalonia.Media.BoxShadow { Blur = 8, OffsetY = 2, Color = Avalonia.Media.Color.FromArgb(50, 0, 0, 0) }) };
        b.Classes.Add(error ? "errbox" : "okbox");
        b.Padding = new Thickness(12, 9);
        Toasts.Children.Add(b);
        DispatcherTimer.RunOnce(() => Toasts.Children.Remove(b), TimeSpan.FromSeconds(error ? 8 : 4));
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public static void OpenInExplorer(string path, bool select = false)
    {
        try
        {
            if (select && File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else
            {
                var parent = Path.GetDirectoryName(path);
                while (parent != null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
                if (parent != null) Process.Start(new ProcessStartInfo(parent) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { Current?.ShowToast("Couldn't open Explorer: " + ex.Message, error: true); }
    }

    // ---------- closing ----------

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        IPage? busy = _working is { IsBusy: true } w ? w : CurrentPage?.IsBusy == true ? CurrentPage : null;
        if (!_closingConfirmed && busy != null)
        {
            e.Cancel = true;
            bool stop = await Dialogs.Confirm(this, "A task is still running",
                "Closing now cancels it. Files already finished stay where they are; the file in progress is not left half-copied.",
                okText: "Cancel it and close", cancelText: "Keep working");
            if (!stop) return;
            busy.CancelWork();
            for (int i = 0; i < 100 && busy.IsBusy; i++) await Task.Delay(100);
            _closingConfirmed = true;
            Close();
            return;
        }
        CurrentPage?.SaveUiState();
        if (_working != null && _working != CurrentPage) _working.SaveUiState();
        var s = Store.Settings;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            s.WindowWidth = Width;
            s.WindowHeight = Height;
            s.WindowX = Position.X;
            s.WindowY = Position.Y;
        }
        try { Store.SaveSettings(); } catch { }
        _driveTimer.Stop();
        base.OnClosing(e);
    }
}
