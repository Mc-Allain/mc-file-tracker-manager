using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

namespace McFileTracker.UiTests;

public class DriveCopyUiTests
{
    static async Task Until(Func<bool> ok, string what)
    {
        for (int i = 0; i < 600; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (ok()) return;
            await Task.Delay(10);
        }
        throw new Exception("Timed out: " + what);
    }

    static async Task<DialogWindow> WaitDialog(string title)
    {
        DialogWindow? d = null;
        await Until(() => (d = DialogWindow.Open.LastOrDefault(x => x.Title == title)) != null, "dialog " + title);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return d!;
    }

    static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task Saved_settings_on_a_target_are_offered_restored_kept_up_to_date_and_versions_can_be_restored()
    {
        var root = Path.Combine(TestApp.Root, "drivecopy-test");
        var ssd = Path.Combine(root, "ssd");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            Directory.CreateDirectory(ssd);
            // settings saved on the "drive" by another PC (or before this PC's app data was lost)
            var t = TargetLocator.Create(ssd, "Travelling SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = Path.Combine(root, "pc");
            t.IgnoredFolders.Add("node_modules");
            t.IgnoredFiles.Add("*.tmp");
            t.Records.Add(new McFileTracker.Core.Record { Name = "Photos", PcFolder = Path.Combine(root, "pc", "Photos"), TargetSubPath = "Photos" });
            DriveCopy.Write(ssd, t, new[] { new HistoryEntry { Title = "old backup", Kind = HistoryKind.Backup } });
            HomeView.ExtraScanRoots.Add(ssd);

            var win = new MainWindow { Width = 1200, Height = 800 };
            win.Show();
            win.ShowHome();
            var home = (HomeView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            var restore = home.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "RestoreSavedBtn");
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
            if (shots != null) { Directory.CreateDirectory(shots); win.CaptureRenderedFrame()?.Save(Path.Combine(shots, "30-saved-settings-found.png")); }
            Click(restore);
            await Until(() => store.Targets.Any(x => x.Id == t.Id), "restored");
            var back = store.Targets.Single(x => x.Id == t.Id);
            Assert.Equal(t.DownloadPath, back.DownloadPath);
            Assert.Equal(new[] { "node_modules" }, back.IgnoredFolders);
            Assert.Equal(new[] { "*.tmp" }, back.IgnoredFiles);
            Assert.Single(back.Records);
            Assert.Equal("old backup", Assert.Single(store.LoadHistory(t.Id)).Title);
            Assert.Empty(home.GetLogicalDescendants().OfType<Button>().Where(b => b.Name == "RestoreSavedBtn")); // no longer offered

            // a change in the app is copied onto the target shortly after
            back.IgnoredFolders.Add("Temp");
            store.SaveTargets();
            await Until(() => DriveCopy.Read(ssd)?.Target.IgnoredFolders.Contains("Temp") == true, "copied to the target");
            store.AddHistory(back.Id, new HistoryEntry { Title = "new compare", Kind = HistoryKind.Compare });
            await Until(() => DriveCopy.Read(ssd)?.History.Count == 2, "history copied to the target");

            // earlier versions: put one back
            store.BackUpTargets(force: true); // keep the version with "Temp"
            back.IgnoredFolders.Clear();
            store.SaveTargets();
            var task = win.RestoreEarlierVersion();
            var vd = await WaitDialog("Restore an earlier version");
            if (shots != null) vd.CaptureRenderedFrame()?.Save(Path.Combine(shots, "31-restore-version.png"));
            Click(vd.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Restore…"));
            var confirm = await WaitDialog("Restore this version?");
            Click(confirm.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Restore"));
            await task;
            Assert.Contains("Temp", store.Targets.Single(x => x.Id == t.Id).IgnoredFolders);
            win.Close();
        }
        finally
        {
            HomeView.ExtraScanRoots.Clear();
            store.Targets.RemoveAll(x => x.LastKnownPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            store.SaveTargets();
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
