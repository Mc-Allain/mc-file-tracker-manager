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

public class ImportUiTests
{
    [AvaloniaFact]
    public async Task Import_dialog_adds_new_and_replaces_only_when_chosen()
    {
        var root = Path.Combine(TestApp.Root, "import-test");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "t1"));
            Directory.CreateDirectory(Path.Combine(root, "t2"));
            var store = McFileTracker.App.App.Instance.Store;
            var existing = TargetLocator.Create(Path.Combine(root, "t1"), "Existing", TargetKind.Folder, store.Targets, out _)!;
            store.Targets.Add(existing);
            var keepId = existing.Id;

            var same = TargetLocator.Create(Path.Combine(root, "t1"), "From file", TargetKind.Folder, Array.Empty<Target>(), out _)!;
            same.Records.Add(new McFileTracker.Core.Record { Name = "R", PcFolder = Path.Combine(root, "missing") });
            var fresh = TargetLocator.Create(Path.Combine(root, "t2"), "New one", TargetKind.Folder, Array.Empty<Target>(), out _)!;
            var file = Path.Combine(root, "export.json");
            TargetTransfer.Export(new[] { same, fresh }, file);

            var win = new MainWindow { Width = 1200, Height = 800 };
            win.Show();
            win.ShowHome();
            var home = (HomeView)win.FindControl<ContentControl>("Host")!.Content!;
            var task = home.ImportChoose(TargetTransfer.Read(file), "export.json");
            DialogWindow? d = null;
            for (int i = 0; i < 200 && d == null; i++) { Dispatcher.UIThread.RunJobs(); d = DialogWindow.Open.LastOrDefault(); await Task.Delay(10); }
            Assert.NotNull(d);
            d!.Width = 680;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
            if (shots != null) { Directory.CreateDirectory(shots); d.CaptureRenderedFrame()?.Save(Path.Combine(shots, "20-import-dialog.png")); }

            // default for the existing one is Skip
            var import = d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Import");
            import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await task;
            Assert.Equal("Existing", store.Targets.Single(t => t.Id == keepId).Label);
            Assert.Contains(store.Targets, t => t.Label == "New one");
            Assert.Single(store.Targets, t => TargetTransfer.FindExisting(new[] { t }, same) != null);

            // again, choosing Replace
            task = home.ImportChoose(TargetTransfer.Read(file), "export.json");
            d = null;
            for (int i = 0; i < 200 && d == null; i++) { Dispatcher.UIThread.RunJobs(); d = DialogWindow.Open.LastOrDefault(); await Task.Delay(10); }
            d!.GetVisualDescendants().OfType<RadioButton>().First(r => (r.Content as string ?? "").StartsWith("Replace")).IsChecked = true;
            d.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Content as string ?? (c.Content as TextBlock)?.Text ?? "").StartsWith("New one")).IsChecked = false;
            d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Import").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await task;
            var replaced = store.Targets.Single(t => t.Id == keepId);
            Assert.Equal("From file", replaced.Label);
            Assert.Single(replaced.Records);
            Assert.Single(store.Targets, t => t.Label == "New one"); // unticked: not added twice
            win.Close();
            store.Targets.RemoveAll(t => t.LastKnownPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            store.SaveTargets();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    static async Task<DialogWindow> WaitDialog(string title)
    {
        for (int i = 0; i < 300; i++)
        {
            Dispatcher.UIThread.RunJobs();
            var d = DialogWindow.Open.LastOrDefault(x => x.Title == title);
            if (d != null) { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); return d; }
            await Task.Delay(10);
        }
        throw new Exception("No dialog " + title);
    }

    static void Press(DialogWindow d, string name) =>
        d.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public async Task History_and_logs_are_optional_per_target_on_export_and_import()
    {
        var root = Path.Combine(TestApp.Root, "history-test");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "h1"));
            Directory.CreateDirectory(Path.Combine(root, "h2"));
            var store = McFileTracker.App.App.Instance.Store;
            var existing = TargetLocator.Create(Path.Combine(root, "h1"), "Has history", TargetKind.Folder, store.Targets, out _)!;
            store.Targets.Add(existing);
            var log = Path.Combine(root, "run.log");
            File.WriteAllText(log, "full log text");
            store.AddHistory(existing.Id, new HistoryEntry { Title = "backup run", Kind = HistoryKind.Backup, LogFile = log });
            store.AddHistory(existing.Id, new HistoryEntry { Title = "compare run", Kind = HistoryKind.Compare });

            var win = new MainWindow { Width = 1200, Height = 800 };
            win.Show();
            win.ShowHome();
            var home = (HomeView)win.FindControl<ContentControl>("Host")!.Content!;
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");

            // ---- export dialog: history and logs unticked; logs only once history is ticked; All ticks every row
            Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(home).OfType<Button>().First(b => (b.Content as string ?? "").EndsWith("Export…")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var ex = await WaitDialog("Export targets");
            CheckBox Box(DialogWindow d, string start) => d.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Content as string ?? (c.Content as TextBlock)?.Text ?? "").StartsWith(start));
            var hist = Box(ex, "Include history (2 entries)");
            var logs = Box(ex, "Include full log files (1 file");
            Assert.False(hist.IsChecked == true);
            Assert.False(logs.IsEnabled);
            Press(ex, "AllHistory");
            Dispatcher.UIThread.RunJobs();
            Assert.True(hist.IsChecked);
            Assert.True(logs.IsEnabled);
            Assert.False(logs.IsChecked == true);
            Press(ex, "AllLogs");
            Dispatcher.UIThread.RunJobs();
            Assert.True(logs.IsChecked);
            hist.IsChecked = false; // unticking history unticks its logs
            Dispatcher.UIThread.RunJobs();
            Assert.False(logs.IsChecked == true || logs.IsEnabled);
            hist.IsChecked = true; logs.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            if (shots != null) { Directory.CreateDirectory(shots); ex.CaptureRenderedFrame()?.Save(Path.Combine(shots, "21-export-history.png")); }
            ex.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // ---- a file with history for the existing target and for a new one
            var file = Path.Combine(root, "with-history.json");
            var fresh = TargetLocator.Create(Path.Combine(root, "h2"), "New with history", TargetKind.Folder, Array.Empty<Target>(), out _)!;
            var freshHistory = new List<HistoryEntry> { new() { Title = "old run", Kind = HistoryKind.Backup, LogFile = log } };
            var report = TargetTransfer.Export(new[] { new ExportItem(existing, store.LoadHistory(existing.Id), Logs: true), new ExportItem(fresh, freshHistory, Logs: true) }, file);
            Assert.Equal(2, report.LogsIncluded);

            var task = home.ImportChoose(TargetTransfer.ReadFile(file), "with-history.json");
            var im = await WaitDialog("Import targets");
            var hExisting = Box(im, "Also import history (2 entries), merged");
            var hNew = Box(im, "Also import history (1 entry)");
            Assert.False(hExisting.IsEnabled); // Skip is the default for a target already here: nothing changes
            Assert.True(hNew.IsEnabled);
            Assert.False(hNew.IsChecked == true);
            Press(im, "AllHistory");
            Press(im, "AllLogs");
            Dispatcher.UIThread.RunJobs();
            Assert.True(hNew.IsChecked);
            Assert.False(hExisting.IsChecked == true);
            if (shots != null) im.CaptureRenderedFrame()?.Save(Path.Combine(shots, "22-import-history.png"));
            im.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Import").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await task;

            var added = store.Targets.Single(t => t.Label == "New with history");
            var addedHistory = store.LoadHistory(added.Id);
            var entry = Assert.Single(addedHistory);
            Assert.Equal("old run", entry.Title);
            Assert.NotNull(entry.LogFile);
            Assert.StartsWith(store.LogsFolder, entry.LogFile);
            Assert.Equal("full log text", File.ReadAllText(entry.LogFile!));
            Assert.Equal(2, store.LoadHistory(existing.Id).Count); // skipped: unchanged

            win.Close();
            File.Delete(entry.LogFile!);
            store.Targets.RemoveAll(t => t.LastKnownPath.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            store.SaveTargets();
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
