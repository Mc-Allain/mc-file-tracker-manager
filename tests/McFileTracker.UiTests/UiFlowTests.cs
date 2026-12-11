using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(McFileTracker.UiTests.TestApp))]

namespace McFileTracker.UiTests;

public static class TestApp
{
    /// <summary>App data goes to a new temporary folder, never the real %APPDATA%\MCFileTracker.</summary>
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "mcft-uitests", Guid.NewGuid().ToString("N"));

    public static AppBuilder BuildAvaloniaApp()
    {
        Directory.CreateDirectory(Path.Combine(Root, "appdata"));
        Environment.SetEnvironmentVariable("MCFT_DATA_DIR", Path.Combine(Root, "appdata"));
        Environment.SetEnvironmentVariable("MCFT_OPEN_DIR", Path.Combine(Root, "opened")); // not shared with the core tests
        HomeView.ScanDriveRoots = false; // tests never offer (or touch) the settings saved on a real drive
        Environment.SetEnvironmentVariable("MCFT_NO_RECYCLE", "1"); // test deletes are permanent: nothing lands in the Recycle Bin
        // whatever order the tests run in, the temporary folder goes when the test run ends
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); } catch { }
            try
            {
                var parent = Path.GetDirectoryName(Root)!;
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            }
            catch { }
        };
        return AppBuilder.Configure<McFileTracker.App.App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}

/// <summary>Drives the real windows with generated test files: compare, back up (with the large-video review at a
/// 5 MB test limit and test videos under 10 MB), restore, history, theme. Screenshots go to MCFT_SHOTS when set.</summary>
public class UiFlowTests
{
    static readonly string? Shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
    static readonly DateTime Old = new(2025, 3, 1, 10, 0, 0, DateTimeKind.Local);
    static readonly DateTime New = new(2025, 6, 1, 10, 0, 0, DateTimeKind.Local);

    static string MakeFile(string path, int size, byte fill, DateTime time)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var b = new byte[size];
        Array.Fill(b, fill);
        File.WriteAllBytes(path, b);
        File.SetLastWriteTime(path, time);
        return path;
    }

    static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    static async Task Until(Func<bool> cond, string what, int ms = 20000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!cond())
        {
            Pump();
            if (DateTime.UtcNow > end) throw new TimeoutException("Waited too long for: " + what);
            await Task.Delay(25);
        }
        Pump();
    }

    static void Shot(TopLevel w, string name)
    {
        if (Shots == null) return;
        Directory.CreateDirectory(Shots);
        Pump();
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, name + ".png"));
    }

    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static void Click(ToggleButton b) { b.IsChecked = !b.IsChecked; b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }

    static async Task<DialogWindow> Dialog(string titleStart)
    {
        await Until(() => DialogWindow.Open.Any(d => d.Title!.StartsWith(titleStart)), "dialog " + titleStart);
        var d = DialogWindow.Open.Last(d => d.Title!.StartsWith(titleStart));
        d.Width = Math.Max(d.Width, 500);
        return d;
    }

    static Button DialogButton(DialogWindow d, string textStart) =>
        d.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string ?? "").StartsWith(textStart));

    static void Tab(Control view, string name)
    {
        var rb = Find<RadioButton>(view, name);
        rb.IsChecked = true;
        rb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    static T Find<T>(Control c, string name) where T : Control => c.FindControl<T>(name) ?? throw new Exception("No control " + name);

    [AvaloniaFact]
    public async Task Full_flow_with_generated_files()
    {
        var root = TestApp.Root;
        var ssd = Path.Combine(root, "fake-ssd");
        var stage = Path.Combine(root, "stage");
        try
        {
            MakeFile(Path.Combine(ssd, @"Photos\2024\a.jpg"), 2048, 1, Old);
            MakeFile(Path.Combine(ssd, @"Docs\report.txt"), 100, 1, Old);
            MakeFile(Path.Combine(ssd, @"Videos\clip.mp4"), 6 * 1024 * 1024, 3, Old);
            MakeFile(Path.Combine(ssd, @"Old\gone.txt"), 50, 1, Old);
            MakeFile(Path.Combine(stage, @"Photos\2024\a.jpg"), 2048, 1, Old);
            MakeFile(Path.Combine(stage, @"Photos\2025\new1.jpg"), 3000, 2, New);
            MakeFile(Path.Combine(stage, @"Photos\2025\new2.jpg"), 4000, 2, New);
            MakeFile(Path.Combine(stage, @"Docs\report.txt"), 140, 2, New);
            MakeFile(Path.Combine(stage, @"Videos\clip.mp4"), 7 * 1024 * 1024, 9, New);
            MakeFile(Path.Combine(stage, "new.txt"), 10, 2, New);
            MakeFile(Path.Combine(stage, @"node_modules\x.js"), 10, 2, New);
            Directory.CreateDirectory(Path.Combine(stage, @"empty\deeper"));

            var store = McFileTracker.App.App.Instance.Store;
            var t = TargetLocator.Create(ssd, "Test SSD", TargetKind.Folder, store.Targets, out var err)!;
            Assert.Null(err);
            t.DownloadPath = stage;
            store.Targets.Add(t);
            store.SaveTargets();

            var win = new MainWindow { Width = 1300, Height = 860 };
            win.Show();
            win.ShowHome();
            Shot(win, "01-home");

            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Pump();

            // ---- target settings: video limit to 5 MB for testing (asks to confirm), ignore node_modules
            Tab(view, "TabSettings");
            Find<NumericUpDown>(view, "VideoLimitBox").Value = 5;
            var save = view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save");
            Click(save);
            var confirm = await Dialog("Change the large video limit?");
            Shot(confirm, "02-video-limit-confirm");
            Click(DialogButton(confirm, "Change limit"));
            await Until(() => Math.Abs(t.VideoLimitMb - 5) < 0.01, "limit saved");
            Find<TextBox>(view, "IgnoreBox").Text = "node_modules";
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add"));
            Assert.Contains("node_modules", t.IgnoredFolders);
            Shot(win, "03-settings");

            // ---- compare download path with target root
            Tab(view, "TabCompare");
            Click(Find<Button>(view, "CompareBtn"));
            await Until(() => !view.IsBusy && (Find<DataGrid>(view, "ResultsGrid").ItemsSource as IEnumerable<ResultRow>)?.Any() == true, "compare");
            Shot(win, "04-compare");
            var rows = ((IEnumerable<ResultRow>)Find<DataGrid>(view, "ResultsGrid").ItemsSource!).ToList();
            string Rows() => string.Join(" | ", rows.Select(r => $"{r.StatusText}:{r.Item.RelPath}"));
            Assert.Contains(rows, r => r.Item.Status == ItemStatus.NewFolder && r.Item.RelPath == @"Photos\2025" && r.Item.FileCount == 2);
            Assert.Contains(rows, r => r.Item.Status == ItemStatus.New && r.Item.RelPath == "new.txt");
            Assert.Contains(rows, r => r.Item.Status == ItemStatus.Modified && r.Item.RelPath == @"Docs\report.txt");
            var clipRow = rows.Single(r => r.Item.RelPath == @"Videos\clip.mp4");
            Assert.True(clipRow.IsLargeVideoUpdate);
            Assert.DoesNotContain(rows, r => r.Item.RelPath.Contains("node_modules") || r.Item.RelPath.StartsWith("empty"));
            Assert.DoesNotContain(rows, r => r.Item.Status == ItemStatus.OnlyInBackupFolder); // hidden by default here
            Assert.Equal(4, rows.Count); // Unchanged hidden too
            Assert.All(rows.Where(r => r.CanCheck), r => Assert.False(r.IsChecked == true)); // nothing is ticked by default

            // show "only in backup" and expand the new folder
            Click(Find<ToggleButton>(view, "FGone"));
            rows.Single(r => r.HasChildren && r.Item.Status == ItemStatus.NewFolder).IsExpanded = true;
            Click(Find<ToggleButton>(view, "FNew")); Click(Find<ToggleButton>(view, "FNew")); // rebuild view
            rows = ((IEnumerable<ResultRow>)Find<DataGrid>(view, "ResultsGrid").ItemsSource!).ToList();
            Assert.Contains(rows, r => r.Item.Status == ItemStatus.OnlyInBackupFolder && r.Item.RelPath == "Old");
            Assert.Contains(rows, r => r.Item.RelPath == @"Photos\2025\new1.jpg");
            Shot(win, "05-compare-expanded");
            // opening and closing a folder changes the rows in place (the grid keeps its scroll position)
            var folderRow = rows.Single(r => r.HasChildren && r.Item.Status == ItemStatus.NewFolder);
            var cmpSource = Find<DataGrid>(view, "ResultsGrid").ItemsSource;
            Find<DataGrid>(view, "ResultsGrid").ScrollIntoView(folderRow, null);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump(); // rows exist on screen only once drawn
            var expander = Find<DataGrid>(view, "ResultsGrid").GetVisualDescendants().OfType<Button>().First(b => b.DataContext == folderRow && b.Content as string == folderRow.Expander);
            Click(expander); // close
            Assert.False(folderRow.IsExpanded);
            Assert.Same(cmpSource, Find<DataGrid>(view, "ResultsGrid").ItemsSource);
            var live = (System.Collections.ObjectModel.ObservableCollection<ResultRow>)cmpSource!;
            Assert.DoesNotContain(live, r => r.Parent == folderRow);
            Click(expander); // open again
            Assert.Same(cmpSource, Find<DataGrid>(view, "ResultsGrid").ItemsSource);
            int fi = live.IndexOf(folderRow);
            Assert.Equal(folderRow.Children.Count, live.Skip(fi + 1).TakeWhile(r => r.Parent == folderRow).Count()); // right under it
            rows = live.ToList();

            // right-click › delete queue from Compare: "Old" exists only in the backup
            var resGrid = Find<DataGrid>(view, "ResultsGrid");
            MenuItem CmpMenu(string header) => resGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == header);
            resGrid.SelectedItem = rows.First(r => r.Item.RelPath == "Old");
            CmpMenu("Add PC file to delete queue").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert.Empty(t.DeleteQueue); // nothing on the PC side to delete
            CmpMenu("Add backup copy to delete queue").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => t.DeleteQueue.Count == 1, "queued backup folder");
            var oldEntry = t.DeleteQueue[0];
            Assert.True(oldEntry.IsFolder && oldEntry.OnlyCopy && oldEntry.FileCount == 1 && oldEntry.Path == "Old");
            t.DeleteQueue.Clear(); // leave the queue empty for the rest of the flow

            // right-click › Open PC file / Open backup copy: the PC file opens as it is, a backup file as a read-only copy
            var opened = new List<string>();
            TargetView.Launcher = p => { opened.Add(p); return true; };
            void OpenMenu(DataGrid g) { g.ContextMenu!.Open(g); Pump(); g.ContextMenu.Close(); Pump(); }
            resGrid.SelectedItem = rows.First(r => r.Item.RelPath == "new.txt"); // only on the PC
            OpenMenu(resGrid);
            Assert.True(CmpMenu("Open PC file").IsEnabled);
            Assert.False(CmpMenu("Open backup copy (read-only)").IsEnabled);
            CmpMenu("Open PC file").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(Path.Combine(stage, "new.txt"), opened.Single());
            resGrid.SelectedItem = rows.First(r => r.Item.RelPath == @"Docs\report.txt"); // on both sides
            OpenMenu(resGrid);
            Assert.True(CmpMenu("Open backup copy (read-only)").IsEnabled);
            CmpMenu("Open backup copy (read-only)").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => opened.Count == 2, "opened the backup copy");
            Assert.StartsWith(ReadOnlyCopy.Folder, opened[1]);
            Assert.Equal(File.ReadAllBytes(Path.Combine(ssd, @"Docs\report.txt")), File.ReadAllBytes(opened[1]));
            Assert.True(File.GetAttributes(opened[1]).HasFlag(FileAttributes.ReadOnly));
            resGrid.SelectedItem = rows.First(r => r.Item.RelPath == "Old"); // a folder: nothing to open
            OpenMenu(resGrid);
            Assert.False(CmpMenu("Open PC file").IsEnabled);
            Assert.False(CmpMenu("Open backup copy (read-only)").IsEnabled);

            // ---- search whole backup: a copy of new1.jpg already sits in another folder of the target
            MakeFile(Path.Combine(ssd, @"Archive\2023\new1.jpg"), 3000, 2, New);
            Click(Find<Button>(view, "SearchWholeBtn"));
            var sw = await Dialog("Search whole backup");
            Click(DialogButton(sw, "Search"));
            var swDone = await Dialog("Search finished");
            Shot(swDone, "05b-search-whole-done");
            Click(DialogButton(swDone, "OK"));
            await Until(() => !view.IsBusy && DialogWindow.Open.Count == 0, "search whole");
            Shot(win, "05c-after-search-whole");
            var n1 = rows.First(r => r.Item.RelPath == @"Photos\2025\new1.jpg");
            Assert.False(n1.IsChecked);
            Assert.Contains(@"Archive\2023\new1.jpg", n1.Note);
            n1.IsChecked = true; // back up anyway, as before
            Pump();

            // ---- back up: preview → copy → large video review (delete old) → confirm → done
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Tick all shown"));
            Pump();
            Click(Find<Button>(view, "BackupBtn"));
            var preview = await Dialog("Back up to");
            Shot(preview, "06-backup-preview");
            Click(DialogButton(preview, "Back up 5 files"));
            var review = await Dialog("Large videos");
            Shot(review, "07-video-review");
            Assert.Equal(6 * 1024 * 1024, new FileInfo(Path.Combine(ssd, @"Videos\clip.mp4")).Length); // old untouched while asking
            review.GetVisualDescendants().OfType<RadioButton>().First(r => r.Content as string == "Delete old").IsChecked = true;
            Click(DialogButton(review, "Apply"));
            var del = await Dialog("Delete old video versions?");
            Shot(del, "08-delete-confirm");
            Click(DialogButton(del, "Delete 1 old version"));
            var done = await Dialog("Backup finished");
            Shot(done, "09-backup-done");
            Click(DialogButton(done, "OK"));
            await Until(() => !view.IsBusy && DialogWindow.Open.Count == 0, "re-compare");
            Pump();
            Shot(win, "10-after-backup");

            Assert.Equal(7 * 1024 * 1024, new FileInfo(Path.Combine(ssd, @"Videos\clip.mp4")).Length);
            Assert.Equal(140, new FileInfo(Path.Combine(ssd, @"Docs\report.txt")).Length);
            Assert.True(File.Exists(Path.Combine(ssd, @"Photos\2025\new2.jpg")));
            Assert.True(File.Exists(Path.Combine(ssd, "new.txt")));
            Assert.False(Directory.Exists(Path.Combine(ssd, "node_modules")));
            Assert.False(Directory.Exists(Path.Combine(ssd, "empty")));
            Assert.True(File.Exists(Path.Combine(ssd, @"Old\gone.txt"))); // never deleted
            var versions = Directory.GetFiles(Path.Combine(ssd, "_versions"), "*", SearchOption.AllDirectories);
            Assert.Single(versions); // report's old version; the old video was deleted as chosen
            Assert.StartsWith("report (", Path.GetFileName(versions[0]));
            Assert.Empty(Directory.GetFiles(ssd, "*.mcft-*", SearchOption.AllDirectories));
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(ssd, "_MCFileTracker", "logs")));
            rows = ((IEnumerable<ResultRow>)Find<DataGrid>(view, "ResultsGrid").ItemsSource!).ToList();
            Assert.DoesNotContain(rows, r => r.CanCheck);

            // ---- right-click › Add to ignored folders (Compare): "Old" only at the top, no new scan, settings list updated
            Find<ToggleButton>(view, "FGone").IsChecked = false; Click(Find<ToggleButton>(view, "FGone")); // on
            var cmpGrid = Find<DataGrid>(view, "ResultsGrid");
            rows = ((IEnumerable<ResultRow>)cmpGrid.ItemsSource!).ToList();
            Assert.Contains(rows, r => r.Item.RelPath == "Old");
            cmpGrid.SelectedItem = rows.First(r => r.Item.RelPath == "Old");
            cmpGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Add to ignored folders…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var ign = await Dialog("Add to ignored folders");
            Assert.True(ign.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == "IgnByPath").IsChecked);
            Assert.True(ign.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == "IgnTemporary").IsChecked); // temporary by default
            ign.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == "IgnPermanent").IsChecked = true;
            Shot(ign, "10b-ignore-dialog");
            Click(DialogButton(ign, "Ignore"));
            await Until(() => t.IgnoredFolders.Contains(@"\Old"), "ignored Old");
            rows = ((IEnumerable<ResultRow>)cmpGrid.ItemsSource!).ToList();
            Assert.DoesNotContain(rows, r => r.Item.RelPath.StartsWith("Old"));
            Assert.Contains(rows, r => r.Item.RelPath.StartsWith("Archive")); // other "only in backup" rows stay
            Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == @"\Old"); // Settings › Ignored folders
            t.IgnoredFolders.Remove(@"\Old"); // the restore steps below use Old\gone.txt
            store.SaveTargets();

            // ---- right-click › Add file to ignored files (Compare): this file only; then a full path typed in Settings
            Click(Find<ToggleButton>(view, "FSame")); // show unchanged files
            rows = ((IEnumerable<ResultRow>)cmpGrid.ItemsSource!).ToList();
            cmpGrid.SelectedItem = rows.First(r => r.Item.RelPath == "new.txt");
            cmpGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Add file to ignored files…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var ignF = await Dialog("Add to ignored files");
            Assert.DoesNotContain(ignF.GetVisualDescendants().OfType<ComboBox>(), c => c.IsEffectivelyVisible); // no folder levels for a file
            Assert.True(ignF.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == "IgnByPath").IsChecked);
            ignF.GetVisualDescendants().OfType<RadioButton>().First(r => r.Name == "IgnPermanent").IsChecked = true;
            Shot(ignF, "10c-ignore-file-dialog");
            Pump();
            Assert.True(ignF.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Name == "IgnGroupBox").IsVisible); // files go into a group
            Click(DialogButton(ignF, "Ignore"));
            await Until(() => t.IgnoreGroups.Any(g => g.Files.Contains(@"\new.txt")), "ignored new.txt in a group");
            var fileGroup = t.IgnoreGroups.Single(g => g.Files.Contains(@"\new.txt"));
            Assert.True(fileGroup.Compare && fileGroup.Name.StartsWith("Compare – "));
            Assert.DoesNotContain(@"\new.txt", t.IgnoredFiles); // the individual list isn't touched
            rows = ((IEnumerable<ResultRow>)cmpGrid.ItemsSource!).ToList();
            Assert.DoesNotContain(rows, r => r.Item.RelPath == "new.txt");
            Assert.Contains(rows, r => r.Item.RelPath == @"Docs\report.txt");
            // the steps below use \new.txt as an individual rule
            t.IgnoreGroups.Remove(fileGroup);
            t.IgnoredFiles.Add(@"\new.txt");
            store.SaveTargets();
            Find<TextBox>(view, "IgnoreFileBox").Text = Path.Combine(stage, "Docs", "report.txt"); // full path → from the download path
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add" && b.Parent is Grid g && g.Children.Contains(Find<TextBox>(view, "IgnoreFileBox"))));
            Assert.Contains(@"Docs\report.txt", t.IgnoredFiles);
            Assert.DoesNotContain(((IEnumerable<ResultRow>)cmpGrid.ItemsSource!).ToList(), r => r.Item.RelPath == @"Docs\report.txt");
            Find<TextBox>(view, "IgnoreFileBox").Text = @"C:\Windows\win.ini"; // outside every compared folder
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add" && b.Parent is Grid g && g.Children.Contains(Find<TextBox>(view, "IgnoreFileBox"))));
            Assert.True(Find<Border>(view, "IgnoreFileErr").IsVisible);
            Tab(view, "TabSettings");
            Shot(win, "10d-settings-ignored-files");
            // the table: each of your rules has its own ✕ on its row; built-in ones are locked
            var table = Find<Border>(view, "IgnoreTable");
            var removeBtns = table.GetVisualDescendants().OfType<Button>().ToList();
            Find<ScrollViewer>(view, "PanelSettings").ScrollToEnd();
            Pump();
            Shot(win, "10e-ignore-table");
            Assert.Equal(new[] { "ignore-remove:node_modules", @"ignore-remove:\new.txt", @"ignore-remove:Docs\report.txt" }, removeBtns.Select(b => b.Tag as string).Where(x => x != null && x.StartsWith("ignore-remove:")));
            Assert.Contains(table.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "Thumbs.db");
            Assert.Contains(table.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "only this file, right inside the compared folder");
            Click(removeBtns.Single(b => b.Tag as string == @"ignore-remove:\new.txt"));
            var stop = await Dialog("Stop ignoring?");
            Click(DialogButton(stop, "Remove rule"));
            await Until(() => !t.IgnoredFiles.Contains(@"\new.txt"), "file rule removed");
            Assert.Contains(@"Docs\report.txt", t.IgnoredFiles); // only that row's rule
            Assert.DoesNotContain(Find<Border>(view, "IgnoreTable").GetVisualDescendants().OfType<Button>(), b => b.Tag as string == @"ignore-remove:\new.txt");

            // edit a rule in its row: a bad one shows the error and changes nothing; a good one replaces it in place
            Button TableBtn(string tag) => Find<Border>(view, "IgnoreTable").GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == tag);
            TextBox EditBox() => Find<Border>(view, "IgnoreTable").GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "IgnEditBox");
            Click(TableBtn(@"ignore-edit:Docs\report.txt"));
            Pump();
            Assert.Equal(@"Docs\report.txt", EditBox().Text);
            EditBox().Text = "bad|name";
            Click(TableBtn("ignore-save"));
            Pump();
            Assert.Contains(Find<Border>(view, "IgnoreTable").GetVisualDescendants().OfType<Border>(), b => b.Name == "IgnEditErr");
            Assert.Equal("bad|name", EditBox().Text); // what you typed stays
            Assert.Contains(@"Docs\report.txt", t.IgnoredFiles);
            Shot(win, "10f-ignore-edit-error");
            EditBox().Text = "Docs/report2.txt";
            Click(TableBtn("ignore-save"));
            Pump();
            Assert.Equal(new[] { @"Docs\report2.txt" }, t.IgnoredFiles);
            Assert.DoesNotContain(Find<Border>(view, "IgnoreTable").GetVisualDescendants().OfType<TextBox>(), x => x.Name is "IgnEditBox" or "IgnEditWithin");
            Assert.Contains(Find<Border>(view, "IgnoreTable").GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == @"Docs\report2.txt");
            // cancel leaves it as it was
            Click(TableBtn("ignore-edit:node_modules"));
            Pump();
            EditBox().Text = "something_else";
            Click(TableBtn("ignore-cancel"));
            Pump();
            Assert.Equal(new[] { "node_modules" }, t.IgnoredFolders);
            Tab(view, "TabCompare");
            t.IgnoredFiles.Clear(); // later steps use these files
            store.SaveTargets();
            Click(Find<ToggleButton>(view, "FSame")); // back off

            // ---- restore one file from the target into the download path
            Tab(view, "TabRestore");
            var tree = (List<TreeNode>)Find<TreeView>(view, "Tree").ItemsSource!;

            // folder path box: jump to a folder (relative, with /), to a file (full path), and a missing one
            var pathBox = Find<TextBox>(view, "RestorePathBox");
            var treeView = Find<TreeView>(view, "Tree");
            pathBox.Text = "photos/2025";
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Go"));
            Pump();
            var sel = Assert.IsType<TreeNode>(treeView.SelectedItem);
            Assert.Equal(@"Photos\2025", sel.RelPath);
            Assert.True(tree.Single(n => n.Name == "Photos").IsExpanded);
            Assert.Equal(@"Photos\2025", pathBox.Text);
            Assert.DoesNotContain(tree, n => n.IsChecked != false); // nothing ticked
            Shot(win, "11a-restore-go-to");
            Assert.True(view.GoToPath(Path.Combine(ssd, "Videos", "clip.mp4")));
            Assert.Equal(@"Videos\clip.mp4", ((TreeNode)treeView.SelectedItem!).RelPath);
            Assert.False(view.GoToPath(@"Photos\nope\deeper"));
            Assert.Equal("Photos", ((TreeNode)treeView.SelectedItem!).RelPath); // opened as far as it got
            Assert.False(view.GoToPath(@"C:\Windows"));
            foreach (var n in tree.Where(n => n.IsDir)) n.IsExpanded = false;
            Pump();
            var oldNode = tree.Single(n => n.Name == "Old");
            oldNode.IsExpanded = true;
            oldNode.Children.Single(c => c.Name == "gone.txt").IsChecked = true;
            Pump();
            Shot(win, "11-restore");
            Click(Find<Button>(view, "RestoreBtn"));
            var rp = await Dialog("Restore to the download path");
            Shot(rp, "12-restore-preview");
            Click(DialogButton(rp, "Restore 1 file"));
            var rdone = await Dialog("Restore finished");
            Click(DialogButton(rdone, "OK"));
            await Until(() => !view.IsBusy && DialogWindow.Open.Count == 0, "restore");
            Assert.True(File.Exists(Path.Combine(stage, @"Old\gone.txt")));

            // ---- minimize the progress while a task runs: restore the same file again with "Ask", so it waits on a question
            Find<RadioButton>(view, "ConflictAsk").IsChecked = true;
            Click(Find<Button>(view, "RestoreBtn"));
            var rp2 = await Dialog("Restore to the download path");
            Click(DialogButton(rp2, "Restore 1 file"));
            var ask = await Dialog("File already exists");
            Assert.True(view.IsBusy);
            var overlay = Find<Border>(view, "Overlay");
            var mini = win.FindControl<Border>("MiniBar")!;
            var host = win.FindControl<ContentControl>("Host")!;
            Assert.True(overlay.IsVisible && !mini.IsVisible);
            Click(Find<Button>(view, "OvMin"));
            Pump();
            Assert.False(overlay.IsVisible);
            Assert.True(mini.IsVisible);
            Assert.Equal("Restoring from Test SSD…", win.FindControl<TextBlock>("MiniTitle")!.Text);
            // looking around works, starting or changing things doesn't
            Assert.False(Find<Button>(view, "CompareBtn").IsEnabled);
            Assert.False(Find<Button>(view, "RestoreBtn").IsEnabled);
            Assert.False(Find<Button>(view, "BackupBtn").IsEnabled);
            Assert.False(Find<StackPanel>(view, "SettingsBody").IsEnabled);
            Assert.False(Find<MenuItem>(view, "CtxQBk").IsEnabled);
            Tab(view, "TabHistory");
            Assert.True(Find<Control>(view, "PanelHistory").IsVisible);
            Tab(view, "TabRestore");
            Assert.False(Find<Button>(view, "RestoreBtn").IsEnabled); // ticking doesn't re-enable it
            Shot(win, "11b-progress-minimized");
            // home: the task keeps running, the bar stays; adding/removing targets waits
            Click(win.FindControl<Button>("CrumbHome")!);
            await Until(() => host.Content is HomeView, "home while busy");
            Assert.True(view.IsBusy && mini.IsVisible);
            Assert.True(win.BlockedByWork());
            Shot(win, "11c-home-while-busy");
            win.ShowTarget(t); // back to the same page, not a new one
            Assert.Same(view, host.Content);
            Click(win.FindControl<Button>("CrumbHome")!);
            await Until(() => host.Content is HomeView, "home again");
            Click(win.FindControl<Button>("MiniShow")!); // Show: back to the page with the full progress
            Pump();
            Assert.Same(view, host.Content);
            Assert.True(overlay.IsVisible && !mini.IsVisible);
            Shot(win, "11d-progress-shown");
            // minimized when it finishes: the bar goes, the page comes back, buttons work again
            Click(Find<Button>(view, "OvMin"));
            Click(win.FindControl<Button>("CrumbHome")!);
            await Until(() => host.Content is HomeView, "home a third time");
            Click(DialogButton(ask, "Skip"));
            var rdone2 = await Dialog("Restore finished");
            Click(DialogButton(rdone2, "OK"));
            await Until(() => !view.IsBusy && DialogWindow.Open.Count == 0, "restore 2");
            Assert.Same(view, host.Content);
            Assert.False(mini.IsVisible || overlay.IsVisible);
            Assert.False(win.BlockedByWork());
            Assert.True(Find<Button>(view, "RestoreBtn").IsEnabled && Find<Button>(view, "CompareBtn").IsEnabled);
            Assert.True(Find<StackPanel>(view, "SettingsBody").IsEnabled && Find<MenuItem>(view, "CtxQBk").IsEnabled);
            Find<RadioButton>(view, "ConflictSkip").IsChecked = true;
            Assert.False(Directory.Exists(Path.Combine(stage, "_versions")));

            // ---- create folders only: the path down to a ticked folder, no files, not its subfolders
            MakeFile(Path.Combine(ssd, @"Deep\Level1\Level2\Inner\x.txt"), 10, 1, Old);
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "↻ Reload"));
            Pump();
            tree = (List<TreeNode>)Find<TreeView>(view, "Tree").ItemsSource!;
            var deep = tree.Single(n => n.Name == "Deep");
            deep.IsExpanded = true;
            var l1 = deep.Children.Single(c => c.Name == "Level1");
            l1.IsExpanded = true;
            l1.Children.Single(c => c.Name == "Level2").IsChecked = true;
            Pump();
            Click(Find<Button>(view, "FoldersBtn"));
            var fd = await Dialog("Create folders only");
            Shot(fd, "12b-folders-only");
            Click(DialogButton(fd, "Create folders"));
            await Until(() => DialogWindow.Open.Count == 0, "folders created");
            Assert.True(Directory.Exists(Path.Combine(stage, @"Deep\Level1\Level2")));
            Assert.False(Directory.Exists(Path.Combine(stage, @"Deep\Level1\Level2\Inner")));
            Assert.Empty(Directory.GetFiles(Path.Combine(stage, "Deep"), "*", SearchOption.AllDirectories));

            // ---- Find copies tab: every file of the download path against the whole target
            Tab(view, "TabFind");
            Find<TextBox>(view, "FindB").Text = "";
            Click(Find<Button>(view, "FindBtn"));
            await Until(() => !view.IsBusy && (Find<DataGrid>(view, "FindGrid").ItemsSource as List<FindRow>) != null, "find copies");
            Click(Find<ToggleButton>(view, "FfSame"));
            Pump();
            Shot(win, "12c-find-copies");
            var frows = (List<FindRow>)Find<DataGrid>(view, "FindGrid").ItemsSource!;
            Assert.Contains(frows, r => r.PathText == @"Photos\2025\new1.jpg" && r.Item.Status == FindStatus.SamePlace && r.Item.Locations.Count == 2 && r.Item.Locations[0] == r.PathText);
            // the target's Ignored folders (node_modules) don't apply in Find copies: its file shows up as not found
            Assert.Equal(new[] { @"node_modules\x.js" }, frows.Where(r => r.Item.Status == FindStatus.NotFound).Select(r => r.PathText));
            // ...until it's put in this search's own ignore list (one button on the tab, edited in a dialog)
            Button FindIgnBtn() => Find<StackPanel>(view, "FindIgnoreGroup").GetVisualDescendants().OfType<Button>().Single();
            string FindIgnSummary() => Find<StackPanel>(view, "FindIgnoreGroup").GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "FindIgnoreSummary").Text ?? "";
            async Task FindIgnoreAdd(string rule, bool sideB = false, bool file = false)
            {
                Click(FindIgnBtn());
                var dlg = await Dialog("Ignored folders and files for Find copies");
                dlg.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == (sideB ? "IgnSideB" : "IgnSideA")).IsChecked = true;
                dlg.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == (file ? "IgnKindFile" : "IgnKindFolder")).IsChecked = true;
                dlg.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "IgnName").Text = rule;
                Click(dlg.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "IgnAdd"));
                Pump();
                Click(DialogButton(dlg, "Close"));
                await Until(() => DialogWindow.Open.Count == 0, "ignore dialog closed");
                Pump();
            }
            async Task FindIgnoreRemove(string tag)
            {
                Click(FindIgnBtn());
                var dlg = await Dialog("Ignored folders and files for Find copies");
                Click(dlg.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == tag));
                Pump();
                Click(DialogButton(dlg, "Close"));
                await Until(() => DialogWindow.Open.Count == 0, "ignore dialog closed");
                Pump();
            }
            Assert.Equal("Ignored folders and files… (0)", FindIgnBtn().Content);
            Assert.Equal("Nothing ignored.", FindIgnSummary());
            Assert.Empty(Find<StackPanel>(view, "FindIgnoreGroup").GetVisualDescendants().OfType<TextBox>()); // no boxes on the tab
            await FindIgnoreAdd("node_modules");
            Assert.Equal("Ignored folders and files… (1)", FindIgnBtn().Content);
            Assert.Equal("A: node_modules", FindIgnSummary());
            Click(Find<Button>(view, "FindBtn"));
            await Until(() => !view.IsBusy && view.FindView.All(r => !r.PathText.StartsWith("node_modules")), "find with ignore");
            frows = view.FindView;
            Assert.DoesNotContain(frows, r => r.Item.Status == FindStatus.NotFound);
            Assert.True(frows.Count > 0);

            // right-click › Ignore this folder in A / found copy's folder in B (this session's lists)
            var fGrid = Find<DataGrid>(view, "FindGrid");
            MenuItem FMenu(string header) => fGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == header);
            // right-click › Open found copy: a read-only copy of the copy in Path B
            fGrid.SelectedItem = frows.First(r => r.PathText == @"Photos\2025\new1.jpg");
            OpenMenu(fGrid);
            Assert.True(FMenu("Open PC file").IsEnabled && FMenu("Open found copy (read-only)").IsEnabled);
            opened.Clear();
            FMenu("Open found copy (read-only)").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => opened.Count == 1, "opened the found copy");
            Assert.StartsWith(ReadOnlyCopy.Folder, opened[0]);
            Assert.Equal("new1.jpg", Path.GetFileName(opened[0]));
            FMenu("Open PC file").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(Path.Combine(stage, @"Photos\2025\new1.jpg"), opened[1]);
            TargetView.Launcher = null;
            ReadOnlyCopy.CleanUp(TimeSpan.Zero);
            fGrid.SelectedItem = frows.First(r => r.PathText == @"Photos\2025\new1.jpg");
            FMenu("Ignore this folder in A…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var ia = await Dialog("Ignore in A");
            // no dropdowns: the folder list, each with a tick
            Assert.Equal(new[] { @"Photos\2025" }, ((List<IgnorePickItem>)ia.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "IgnPickList").ItemsSource!).Select(i => i.Path));
            Click(DialogButton(ia, "Ignore"));
            await Until(() => view.FindIgnores(null).A.SequenceEqual(new[] { "node_modules", @"Photos\2025" }), "ignore in A list");
            Assert.Equal(@"A: node_modules, Photos\2025", FindIgnSummary()); // the summary updates at once
            Assert.DoesNotContain(view.FindView, r => r.PathText.StartsWith(@"Photos\2025"));
            Assert.Contains(view.FindView, r => r.PathText == "new.txt");
            fGrid.SelectedItem = view.FindView.First(r => r.PathText == @"Docs\report.txt");
            FMenu("Ignore found copy's folder in B…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var ib = await Dialog("Ignore in B");
            Click(DialogButton(ib, "Ignore"));
            await Until(() => view.FindIgnores(null).B.SequenceEqual(new[] { @"\Docs" }), "ignore in B list");
            // B: searched again by itself (those copies no longer count)
            await Until(() => !view.IsBusy && view.FindView.Any(r => r.PathText == @"Docs\report.txt" && r.Item.Status == FindStatus.NotFound), "find with B ignore");
            Shot(win, "12c1-find-ignore-summary");
            await FindIgnoreRemove(@"find-ign-remove:A:Folder:Photos\2025");
            await FindIgnoreRemove(@"find-ign-remove:B:Folder:\Docs");
            Assert.Equal(new[] { "node_modules" }, view.FindIgnores(null).A);
            Assert.Empty(view.FindIgnores(null).B);
            Click(Find<Button>(view, "FindBtn"));
            await Until(() => !view.IsBusy && view.FindView.Any(r => r.PathText == @"Docs\report.txt" && r.Item.Status != FindStatus.NotFound), "find again");
            frows = view.FindView;

            // right-click › Ignore this file in A (this session's "Ignore files in A")
            fGrid.SelectedItem = frows.First(r => r.PathText == "new.txt");
            FMenu("Ignore this file in A…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var ifa = await Dialog("Ignore files in A");
            Click(DialogButton(ifa, "Ignore"));
            await Until(() => view.FindIgnores(null).FileA.SequenceEqual(new[] { @"\new.txt" }), "ignore file in A list");
            Assert.Equal(@"A: node_modules, \new.txt", FindIgnSummary());
            Assert.DoesNotContain(view.FindView, r => r.PathText == "new.txt");
            Shot(win, "12c2-find-ignore-file");
            Click(Find<Button>(view, "FindBtn")); // the search itself skips it too
            await Until(() => !view.IsBusy, "find with file ignore");
            Assert.DoesNotContain(view.FindView, r => r.PathText == "new.txt");
            await FindIgnoreRemove(@"find-ign-remove:A:File:\new.txt");
            Click(Find<Button>(view, "FindBtn"));
            await Until(() => !view.IsBusy && view.FindView.Any(r => r.PathText == "new.txt"), "find without file ignore");
            frows = view.FindView;

            // ---- delete queue: add from Find copies (right-click), remove one, delete the rest after confirming
            var findGrid = Find<DataGrid>(view, "FindGrid");
            MenuItem FindMenu(string header) => findGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == header);
            findGrid.SelectedItem = frows.First(r => r.PathText == "new.txt");
            FindMenu("Add backup copy to delete queue").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => t.DeleteQueue.Count == 1, "queued backup copy");
            findGrid.SelectedItem = frows.First(r => r.PathText == @"Docs\report.txt");
            FindMenu("Add PC file to delete queue").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => t.DeleteQueue.Count == 2, "queued PC file");
            Assert.Equal(DeleteSide.Backup, t.DeleteQueue[0].Side);
            Assert.Equal("new.txt", t.DeleteQueue[0].Path);
            Assert.False(t.DeleteQueue[1].OnlyCopy); // same place in the backup

            Tab(view, "TabDelete");
            Assert.Equal("Delete queue (2)", Find<RadioButton>(view, "TabDelete").Content);
            Shot(win, "12d-delete-queue");
            var dq = Find<DataGrid>(view, "DqGrid");
            dq.SelectedItem = ((List<DeleteRow>)dq.ItemsSource!).First(r => r.Entry.Side == DeleteSide.Pc);
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Remove from queue"));
            Assert.Single(t.DeleteQueue);
            Assert.True(File.Exists(Path.Combine(stage, @"Docs\report.txt"))); // removing from the queue deletes nothing

            Click(Find<Button>(view, "DqDeleteBtn"));
            var delDlg = await Dialog("Delete these items?");
            Shot(delDlg, "12e-delete-confirm");
            var delBtn = DialogButton(delDlg, "Delete 1 item");
            Assert.False(delBtn.IsEnabled); // permanent in tests: must tick "I understand" first
            delDlg.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
            Assert.True(delBtn.IsEnabled);
            Click(delBtn);
            var delDone = await Dialog("Deleted");
            Click(DialogButton(delDone, "OK"));
            await Until(() => !view.IsBusy && DialogWindow.Open.Count == 0, "deleted");
            Assert.False(File.Exists(Path.Combine(ssd, "new.txt")));
            Assert.True(File.Exists(Path.Combine(stage, "new.txt"))); // the PC side was not touched
            Assert.Empty(t.DeleteQueue);

            // ---- Folder pairs tab: add a folder pair through its dialog, sub-tabs, Compare dropdown wording
            Tab(view, "TabPairs");
            Assert.True(Find<DockPanel>(view, "PanelRecords").IsVisible);
            Assert.False(Find<DockPanel>(view, "PanelPresets").IsVisible);
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Folder pair"));
            var pairDlg = await Dialog("New folder pair");
            var boxes = pairDlg.GetVisualDescendants().OfType<TextBox>().ToList();
            boxes[0].Text = "Photos";
            boxes[1].Text = Path.Combine(stage, "Photos");
            boxes[2].Text = "Photos";
            Shot(pairDlg, "13a-new-folder-pair");
            Click(DialogButton(pairDlg, "Save"));
            var sameDrive = await Dialog("Same drive"); // the test folders share one drive: the warning is expected
            Click(DialogButton(sameDrive, "Save anyway"));
            await Until(() => DialogWindow.Open.Count == 0, "pair saved");
            Assert.Single(t.Records);
            Assert.Equal("Folder pairs (1)", Find<RadioButton>(view, "SubPairs").Content);
            Shot(win, "13b-folder-pairs");
            var sub = Find<RadioButton>(view, "SubGroups");
            sub.IsChecked = true;
            sub.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.False(Find<DockPanel>(view, "PanelRecords").IsVisible);
            Assert.True(Find<DockPanel>(view, "PanelPresets").IsVisible);
            Shot(win, "13c-pair-groups");
            var sources = (List<SourceOption>)Find<ComboBox>(view, "SourceBox").ItemsSource!;
            Assert.Contains(sources, o => o.Display == "Folder pair: Photos");

            // ---- Find copies for a folder pair (its own folder in the target and subfolders) and for a pair group (sections)
            async Task AddPair(string name, string pcSub, string targetSub)
            {
                Tab(view, "TabPairs");
                var sp = Find<RadioButton>(view, "SubPairs");
                sp.IsChecked = true; sp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
                Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Folder pair"));
                var dlg = await Dialog("New folder pair");
                var tb = dlg.GetVisualDescendants().OfType<TextBox>().ToList();
                tb[0].Text = name; tb[1].Text = Path.Combine(stage, pcSub); tb[2].Text = targetSub;
                Click(DialogButton(dlg, "Save"));
                Click(DialogButton(await Dialog("Same drive"), "Save anyway"));
                await Until(() => DialogWindow.Open.Count == 0, "pair " + name);
            }
            await AddPair("Docs", "Docs", "Docs");
            MakeFile(Path.Combine(ssd, @"Photos\Archive\Deep\new2.jpg"), 4000, 2, New); // a copy deeper inside the pair's folder
            MakeFile(Path.Combine(stage, @"Photos\only-on-pc.jpg"), 500, 7, New);

            var recList = Find<ListBox>(view, "RecordList");
            recList.SelectedItem = ((List<RecordRow>)recList.ItemsSource!).First(r => r.Name == "Photos");
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "🔍 Find copies" && b.IsEffectivelyVisible));
            await Until(() => !view.IsBusy && view.FindView.Count > 0 && Find<RadioButton>(view, "TabFind").IsChecked == true, "find for pair");
            Assert.Equal(Path.Combine(stage, "Photos"), Find<TextBox>(view, "FindA").Text);
            Assert.True(Find<TextBox>(view, "FindA").IsReadOnly);
            Assert.All(view.FindView, r => Assert.StartsWith(Path.Combine(ssd, "Photos"), r.BRoot));
            Assert.Contains(view.FindView, r => r.PathText == "only-on-pc.jpg" && r.Item.Status == FindStatus.NotFound);
            Assert.Contains(view.FindView, r => r.PathText == @"2025\new2.jpg" && r.Item.Locations.Contains(@"Archive\Deep\new2.jpg"));
            Shot(win, "13d-find-folder-pair");

            // a pair group with both folder pairs
            Tab(view, "TabPairs");
            var sg = Find<RadioButton>(view, "SubGroups");
            sg.IsChecked = true; sg.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Pair group"));
            var gdlg = await Dialog("New pair group");
            gdlg.GetVisualDescendants().OfType<TextBox>().First().Text = "Weekly";
            foreach (var cb in gdlg.GetVisualDescendants().OfType<CheckBox>()) cb.IsChecked = true;
            Click(DialogButton(gdlg, "Save"));
            await Until(() => DialogWindow.Open.Count == 0 && t.Presets.Count == 1, "group saved");
            var preList = Find<ListBox>(view, "PresetList");
            preList.SelectedItem = ((List<PresetRow>)preList.ItemsSource!).Single();
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "🔍 Find copies" && b.IsEffectivelyVisible));
            await Until(() => !view.IsBusy && view.FindView.Select(r => r.PairName).Distinct().Count() == 2, "find for group");
            var cv = Assert.IsType<Avalonia.Collections.DataGridCollectionView>(Find<DataGrid>(view, "FindGrid").ItemsSource);
            Assert.Equal(2, cv.Groups!.Count);
            Assert.All(view.FindView, r => Assert.Contains(" not found · ", r.Group));

            // folder pair chips in Find copies: show one pair, then all again
            var fChips = Find<WrapPanel>(view, "FindPairChips");
            Assert.True(fChips.IsVisible);
            var firstPair = view.FindView.First().PairName;
            int pairIndex = t.Records.Where(r => t.Presets[0].RecordIds.Contains(r.Id)).ToList().FindIndex(r => r.Name == firstPair);
            Click((ToggleButton)fChips.Children.OfType<ToggleButton>().Single(b => b.Name == "FindPair" + pairIndex));
            Pump();
            Assert.All(view.FindView, r => Assert.Equal(firstPair, r.PairName));
            Assert.Contains("of 2 folder pairs", Find<TextBlock>(view, "FindTotals").Text);
            Shot(win, "13e2-find-pair-chip");
            Click((ToggleButton)fChips.Children.OfType<ToggleButton>().Single(b => b.Name == "FindPairAll"));
            Pump();
            Assert.Equal(2, view.FindView.Select(r => r.PairName).Distinct().Count());

            // the tickbox on a section header ticks that pair's shown Not found files, and unticks them again;
            // a section without Not found files can't be ticked
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump();
            var fBoxes = view.FindHeaderTicks.Boxes().ToList();
            var fBox = fBoxes.Single(b => view.FindView.Any(r => r.Group == b.Key && r.CanTick));
            Assert.All(fBoxes.Where(b => b.Key != fBox.Key), b => Assert.False(b.Box.IsEnabled));
            var fSection = view.FindView.Where(r => r.Group == fBox.Key && r.CanTick).ToList();
            fBox.Box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.All(fSection, r => Assert.True(r.IsChecked));
            Assert.DoesNotContain(view.FindView, r => r.Group != fBox.Key && r.IsChecked);
            Assert.True(fBox.Box.IsChecked);
            Assert.StartsWith($"Ticked: {Ui.N(fSection.Count, "file", "files")}", Find<TextBlock>(view, "FindTickedText").Text);
            Shot(win, "13e3-find-section-tick");
            fBox.Box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.DoesNotContain(view.FindView, r => r.IsChecked);
            Assert.False(fBox.Box.IsChecked);

            // Compare with the pair group: one section per folder pair, chips, and Back up takes only the pairs shown
            Tab(view, "TabCompare");
            var srcBox = Find<ComboBox>(view, "SourceBox");
            srcBox.SelectedItem = ((List<SourceOption>)srcBox.ItemsSource!).First(o => o.Kind == "preset");
            Pump();
            Click(Find<Button>(view, "CompareBtn"));
            await Until(() => !view.IsBusy && Find<DataGrid>(view, "ResultsGrid").ItemsSource is Avalonia.Collections.DataGridCollectionView, "group compare");
            // every comparison starts with New and Modified only
            Assert.True(Find<ToggleButton>(view, "FNew").IsChecked == true && Find<ToggleButton>(view, "FMod").IsChecked == true);
            Assert.False(Find<ToggleButton>(view, "FSame").IsChecked == true || Find<ToggleButton>(view, "FGone").IsChecked == true);
            Click(Find<ToggleButton>(view, "FGone")); // show the "only in backup" folder used below
            var gcv = (Avalonia.Collections.DataGridCollectionView)Find<DataGrid>(view, "ResultsGrid").ItemsSource!;
            Assert.True(gcv.Groups!.Count >= 1);
            Assert.False(Find<DataGrid>(view, "ResultsGrid").Columns.First(c => c.SortMemberPath == "Record").IsVisible); // the section says it
            var cChips = Find<WrapPanel>(view, "CmpPairChips");
            Assert.True(cChips.IsVisible);
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Tick all shown"));
            Pump();
            var allTicked = int.Parse(System.Text.RegularExpressions.Regex.Match(Find<TextBlock>(view, "SelectedText").Text!, @"Ticked: (\d+)").Groups[1].Value);
            Click((ToggleButton)cChips.Children.OfType<ToggleButton>().Single(b => b.Name == "CmpPair0"));
            Pump();
            var shownRows = ((System.Collections.IEnumerable)gcv).Cast<object>().ToList();
            var onlyPair = t.Records.Where(r => t.Presets[0].RecordIds.Contains(r.Id)).First().Name;
            var nowSource = (Avalonia.Collections.DataGridCollectionView)Find<DataGrid>(view, "ResultsGrid").ItemsSource!;
            Assert.All(((System.Collections.IEnumerable)nowSource).Cast<ResultRow>(), r => Assert.Equal(onlyPair, r.RecordName));
            Assert.Contains("(1 of 2 pairs)", Find<Button>(view, "BackupBtn").Content as string ?? "Back up ticked… (1 of 2 pairs)");
            var shownTicked = int.Parse(System.Text.RegularExpressions.Regex.Match(Find<TextBlock>(view, "SelectedText").Text!, @"Ticked: (\d+)").Groups[1].Value);
            Assert.True(shownTicked <= allTicked);
            Shot(win, "13h-compare-pair-group");
            // opening a folder inside a pair section: its rows come right under it, in the same section
            var gFolder = ((System.Collections.IEnumerable)nowSource).Cast<ResultRow>().First(r => r.HasChildren);
            Find<DataGrid>(view, "ResultsGrid").ScrollIntoView(gFolder, null);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump();
            var gExp = Find<DataGrid>(view, "ResultsGrid").GetVisualDescendants().OfType<Button>().First(b => b.DataContext == gFolder && b.Content as string == gFolder.Expander);
            Click(gExp);
            Pump();
            Assert.Same(nowSource, Find<DataGrid>(view, "ResultsGrid").ItemsSource);
            var section = nowSource.Groups!.OfType<Avalonia.Collections.DataGridCollectionViewGroup>().Single(g => g.Items.Contains(gFolder));
            var items = section.Items.Cast<ResultRow>().ToList();
            int gi = items.IndexOf(gFolder);
            Assert.Equal(gFolder.Children.Count, items.Skip(gi + 1).TakeWhile(r => r.Parent == gFolder).Count());
            Click(gExp);
            Pump();
            Assert.DoesNotContain(section.Items.Cast<ResultRow>(), r => r.Parent == gFolder);
            Click((ToggleButton)cChips.Children.OfType<ToggleButton>().Single(b => b.Name == "CmpPairAll"));
            Pump();
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Untick all"));
            Pump();
            // the tickbox on a pair's section header: ticks its shown files, then (clicked again) unticks all of them
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Pump();
            var cBox = view.CompareHeaderTicks.Boxes().First(b => b.Box.IsEnabled);
            Assert.False(cBox.Box.IsChecked);
            cBox.Box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            var gRows = ((System.Collections.IEnumerable)Find<DataGrid>(view, "ResultsGrid").ItemsSource!).Cast<ResultRow>().ToList();
            var pairName = gRows.First(r => r.Group == cBox.Key).RecordName;
            Assert.All(gRows.Where(r => r.Group == cBox.Key && r.CanCheck && !r.HasChildren), r => Assert.True(r.IsChecked));
            Assert.All(gRows.Where(r => r.Group != cBox.Key && r.CanCheck), r => Assert.False(r.IsChecked == true)); // other pairs untouched
            Assert.True(cBox.Box.IsChecked);
            Assert.StartsWith("Ticked: ", Find<TextBlock>(view, "SelectedText").Text);
            Assert.DoesNotContain("Ticked: 0 files", Find<TextBlock>(view, "SelectedText").Text);
            Shot(win, "13i-compare-section-tick");
            cBox.Box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.All(gRows.Where(r => r.RecordName == pairName && r.CanCheck), r => Assert.False(r.IsChecked == true));
            Assert.False(cBox.Box.IsChecked);
            Tab(view, "TabFind");

            // a pair group: the same button; its dialog also asks which folder pair
            Assert.Empty(Find<StackPanel>(view, "FindIgnoreGroup").GetVisualDescendants().OfType<TextBox>());
            var ignBtn = Find<StackPanel>(view, "FindIgnoreGroup").GetVisualDescendants().OfType<Button>().Single();
            Assert.Equal("Ignored folders and files… (0)", ignBtn.Content);
            Click(ignBtn);
            var igd = await Dialog("Ignored folders and files for Find copies");
            Assert.True(igd.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "IgnPair").IsVisible);
            Assert.Contains(igd.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "Nothing ignored yet. Add a folder or file below.");
            igd.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "IgnPair").SelectedIndex =
                t.Records.Where(r => t.Presets[0].RecordIds.Contains(r.Id)).ToList().FindIndex(r => r.Name == "Photos");
            Assert.True(igd.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnSideA").IsChecked); // A by default
            igd.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "IgnName").Text = "2025";
            Click(igd.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "IgnAdd"));
            Pump();
            // a file too: Photos, B side, a name that matches nothing here
            igd.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnSideB").IsChecked = true;
            igd.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnKindFile").IsChecked = true;
            igd.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "IgnName").Text = "*.none";
            Click(igd.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "IgnAdd"));
            Pump();
            Assert.Contains(igd.GetVisualDescendants().OfType<Button>(), b => b.Tag as string == "find-ign-remove:B:File:*.none");
            Shot(igd, "13g-ignore-dialog");
            // the table lists only rules, so only the folder pair that has some appears in it
            var listed = igd.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FindIgnTable").GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToList();
            Assert.Contains("Photos", listed);
            Assert.DoesNotContain("Docs", listed);
            Click(DialogButton(igd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "ignore dialog closed");
            Assert.Equal("Ignored folders and files… (2)", Find<StackPanel>(view, "FindIgnoreGroup").GetVisualDescendants().OfType<Button>().Single().Content);
            Assert.Equal("Photos: A: 2025 · B: *.none", FindIgnSummary());
            Click(Find<Button>(view, "FindBtn"));
            await Until(() => !view.IsBusy && view.FindView.Where(r => r.PairName == "Photos").All(r => !r.PathText.StartsWith("2025")), "group find with ignore");
            Assert.Contains(view.FindView, r => r.PairName == "Docs"); // the other pair isn't affected
            Assert.Contains(view.FindView, r => r.PairName == "Photos" && r.PathText == @"2024\a.jpg");

            // the single folder pair shares Photos' lists
            var fsb = Find<ComboBox>(view, "FindSourceBox");
            fsb.SelectedItem = ((List<SourceOption>)fsb.ItemsSource!).First(x => x.Display == "Folder pair: Photos");
            Pump();
            var photosId = t.Records.First(r => r.Name == "Photos").Id;
            Assert.Equal(new[] { "2025" }, view.FindIgnores(photosId).A);
            Assert.Equal(new[] { "*.none" }, view.FindIgnores(photosId).FileB);
            Assert.Equal("A: 2025 · B: *.none", FindIgnSummary());
            Click(FindIgnBtn());
            var single = await Dialog("Ignored folders and files for Find copies");
            Assert.False(single.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "IgnPair").IsVisible); // no pair to choose
            Click(DialogButton(single, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "single dialog closed");
            fsb.SelectedItem = ((List<SourceOption>)fsb.ItemsSource!).First(x => x.Kind == "preset");
            Pump();
            Shot(win, "13f-find-group-ignores");
            Shot(win, "13e-find-pair-group");
            Find<ComboBox>(view, "FindSourceBox").SelectedIndex = 0; // back to Custom for the rest of the flow
            Pump();

            // ---- history, dark theme, home
            Tab(view, "TabHistory");
            Pump();
            Shot(win, "13-history");
            Assert.True(store.LoadHistory(t.Id).Count >= 3);

            McFileTracker.App.App.Instance.ApplyTheme("Dark");
            Tab(view, "TabCompare");
            Click(Find<ToggleButton>(view, "FSame"));
            Pump();
            Shot(win, "14-compare-dark");
            win.ShowHome();
            Pump();
            Shot(win, "15-home-dark");
            McFileTracker.App.App.Instance.ApplyTheme("System");
            win.Close();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
            try
            {
                var parent = Path.GetDirectoryName(root)!;
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            }
            catch { }
        }
    }
}
