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
            d.GetVisualDescendants().OfType<CheckBox>().First(c => (c.Content as string ?? "").StartsWith("New one")).IsChecked = false;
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
}
