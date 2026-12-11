using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

namespace McFileTracker.UiTests;

public class FindBackupUiTests
{
    static async Task Until(Func<bool> ok, string what)
    {
        for (int i = 0; i < 1500; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (ok()) return;
            await Task.Delay(10);
        }
        throw new Exception("Timed out: " + what);
    }

    static async Task<DialogWindow> WaitDialog(string titleStart)
    {
        DialogWindow? d = null;
        await Until(() => (d = DialogWindow.Open.LastOrDefault(x => x.Title!.StartsWith(titleStart))) != null, "dialog " + titleStart);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return d!;
    }

    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static Button DialogButton(DialogWindow d, string start) => d.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string ?? "").StartsWith(start));

    static void MakeFile(string path, int size, byte fill)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat(fill, size).ToArray());
    }

    [AvaloniaFact]
    public async Task Not_found_files_can_be_ticked_and_backed_up_into_Path_B()
    {
        var root = Path.Combine(TestApp.Root, "findbackup-test");
        var pc = Path.Combine(root, "pc");
        var ssd = Path.Combine(root, "ssd");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            MakeFile(Path.Combine(pc, @"a\dup.txt"), 10, 1);
            MakeFile(Path.Combine(pc, @"b\dup.txt"), 20, 2);
            MakeFile(Path.Combine(pc, @"keep\photo.jpg"), 30, 3);
            MakeFile(Path.Combine(pc, @"keep\same.txt"), 40, 4);
            MakeFile(Path.Combine(ssd, @"Old\same.txt"), 40, 4); // already in the backup elsewhere: not tickable
            var t = TargetLocator.Create(ssd, "Find backup SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = pc;
            store.Targets.Add(t);
            store.SaveTargets();

            var win = new MainWindow { Width = 1300, Height = 860 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            var tab = view.FindControl<RadioButton>("TabFind")!;
            tab.IsChecked = true;
            Click(tab);
            view.FindControl<TextBox>("FindA")!.Text = pc;
            view.FindControl<TextBox>("FindB")!.Text = "";
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count(r => r.Item.Status == FindStatus.NotFound) == 3, "search");
            Assert.Contains(view.FindView, r => r.PathText == @"keep\same.txt" && r.Item.Status == FindStatus.FoundElsewhere);

            // only Not found rows can be ticked; nothing is ticked at first
            Assert.All(view.FindView, r => Assert.Equal(r.Item.Status == FindStatus.NotFound, r.CanTick));
            Assert.DoesNotContain(view.FindView, r => r.IsChecked);

            // type filter: Images only
            var typeBox = view.FindControl<ComboBox>("FindTypeBox")!;
            typeBox.SelectedItem = "Images";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { @"keep\photo.jpg" }, view.FindView.Select(r => r.PathText));
            typeBox.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            // Tick all shown → Back up, files directly in the folder: the clash is warned about and renamed
            Click(view.FindControl<DockPanel>("PanelFind")!.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Tick all shown"));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, view.FindView.Count(r => r.IsChecked));
            Assert.StartsWith("Ticked: 3 files", view.FindControl<TextBlock>("FindTickedText")!.Text);
            Click(view.FindControl<Button>("FindBackupBtn")!);
            var d = await WaitDialog("Back up Not found files");
            var warn = d.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FbClashWarn");
            Assert.False(warn.IsVisible); // keeping the folders: nothing clashes
            d.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "FbFlat").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(warn.IsVisible);
            Assert.Contains("dup.txt", ((TextBlock)warn.Child!).Text);
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
            if (shots != null) { Directory.CreateDirectory(shots); d.CaptureRenderedFrame()?.Save(Path.Combine(shots, "40-find-backup-dialog.png")); }
            Click(DialogButton(d, "Back up 3 files"));
            var done = await WaitDialog("Backup finished");
            Click(DialogButton(done, "OK"));
            await Until(() => !view.IsBusy && DialogWindow.Open.Count == 0, "backup done");

            // in the target root, without their folders; the clash got a new name; nothing else touched
            Assert.Equal(new long[] { 10, 20 }, new[] { Path.Combine(ssd, "dup.txt"), Path.Combine(ssd, "dup (2).txt") }.Select(p => new FileInfo(p).Length).OrderBy(x => x));
            Assert.Equal(30, new FileInfo(Path.Combine(ssd, "photo.jpg")).Length);
            Assert.True(File.Exists(Path.Combine(ssd, @"Old\same.txt")));
            Assert.False(Directory.Exists(Path.Combine(ssd, "a")) || Directory.Exists(Path.Combine(ssd, "keep")));
            // the rows say where they went, and can't be ticked again
            Assert.All(view.FindView.Where(r => r.Item.Status == FindStatus.NotFound), r =>
            {
                Assert.True(r.BackedUp);
                Assert.False(r.CanTick || r.IsChecked);
                Assert.Equal("Backed up ✓", r.StatusText);
            });
            Assert.Contains(view.FindView, r => r.BackedUpTo == "photo.jpg");

            // right after backing up, "Open found copy" points at the backed-up file
            var fGrid = view.FindControl<DataGrid>("FindGrid")!;
            var photoRow = view.FindView.Single(r => r.BackedUpTo == "photo.jpg");
            fGrid.SelectedItem = photoRow;
            Dispatcher.UIThread.RunJobs();
            var openFound = fGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Open found copy (read-only)");
            Assert.True(openFound.IsEnabled);
            var opened = new List<string>();
            TargetView.Launcher = p => { opened.Add(p); return true; };
            try
            {
                openFound.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Until(() => opened.Count == 1, "opened the backed-up copy");
                Assert.Equal(File.ReadAllBytes(Path.Combine(ssd, "photo.jpg")), File.ReadAllBytes(opened[0]));
                Assert.Equal("photo.jpg", Path.GetFileName(opened[0]));
            }
            finally { TargetView.Launcher = null; ReadOnlyCopy.CleanUp(TimeSpan.Zero); }
            if (shots != null) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); win.CaptureRenderedFrame()?.Save(Path.Combine(shots, "41-find-backed-up.png")); }
            Assert.Contains(store.LoadHistory(t.Id), h => h.Kind == HistoryKind.Backup && h.Title.StartsWith("Back up Not found"));
            win.Close();
        }
        finally
        {
            store.Targets.RemoveAll(x => x.LastKnownPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            store.SaveTargets();
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
