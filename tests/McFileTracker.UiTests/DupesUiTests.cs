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

public class DupesUiTests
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

    static void Render() { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static void MakeFile(string path, int size, DateTime? time = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)5, size).ToArray());
        if (time != null) File.SetLastWriteTimeUtc(path, time.Value);
    }

    [AvaloniaFact]
    public async Task Duplicates_inside_the_target_go_to_the_delete_queue_but_never_every_copy()
    {
        var root = Path.Combine(TestApp.Root, "dupes-test");
        var ssd = Path.Combine(root, "ssd");
        var pc = Path.Combine(root, "pc");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            MakeFile(Path.Combine(ssd, @"Photos\a.jpg"), 500, new DateTime(2024, 1, 1));
            MakeFile(Path.Combine(ssd, @"Old\Photos\a.jpg"), 500, new DateTime(2025, 1, 1));
            MakeFile(Path.Combine(ssd, @"Docs\x.txt"), 40, new DateTime(2025, 6, 1));
            MakeFile(Path.Combine(ssd, @"Docs\Copy\x.txt"), 40, new DateTime(2023, 6, 1));
            MakeFile(Path.Combine(ssd, @"Cache\x.txt"), 40);  // left out by a rule ticked Check duplicates
            MakeFile(Path.Combine(pc, @"one\n.txt"), 9);
            MakeFile(Path.Combine(pc, @"two\n.txt"), 9);
            var t = TargetLocator.Create(ssd, "Dupes SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = Path.Combine(root, "dl");
            Directory.CreateDirectory(t.DownloadPath);
            store.Targets.Add(t);
            store.SaveTargets();

            var win = new MainWindow { Width = 1300, Height = 900 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            void Tab(string name) { var tb = view.FindControl<RadioButton>(name)!; tb.IsChecked = true; Click(tb); Dispatcher.UIThread.RunJobs(); }

            // ---- Settings: a rule ticked Check duplicates
            Tab("TabSettings");
            t.IgnoredFolders.Add("Cache");
            store.SaveTargets();
            view.FindControl<TextBox>("IgnoreBox")!.Text = "Temp"; // adding one reloads the table
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Add" && b.Parent is Grid g && g.Children.Contains(view.FindControl<TextBox>("IgnoreBox")!)));
            Render();
            var tick = view.FindControl<Border>("IgnoreTable")!.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "use-dupes:Cache");
            Assert.False(tick.IsChecked);
            tick.IsChecked = true; Click(tick);
            Assert.True(IgnoreSets.UseOf(t, "Cache", false).Dupes);

            // ---- inside the target (the whole target), same name and size
            Tab("TabDupes");
            TextBlock DupSummary() => view.FindControl<StackPanel>("DupIgnoreGroup")!.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "DupIgnoreSummary");
            Button DupIgnBtn() => view.FindControl<StackPanel>("DupIgnoreGroup")!.GetVisualDescendants().OfType<Button>().Single();
            Render();
            Assert.Contains("From Settings: 1 rule", DupSummary().Text);
            Click(view.FindControl<Button>("DupBtn")!);
            await Until(() => !view.IsBusy && view.DupView.Count > 0, "checked");
            Assert.Equal(4, view.DupView.Count); // Cache\x.txt is left out
            Assert.DoesNotContain(view.DupView, r => r.PathText.StartsWith("Cache"));

            // tick all but one (keep the newest), then queue: backup side
            view.FindControl<ComboBox>("DupKeepBox")!.SelectedIndex = 1;
            Button DupButton(string text) => view.FindControl<DockPanel>("PanelDupes")!.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
            Click(DupButton("Tick all but one"));
            Assert.Equal(new[] { @"Docs\Copy\x.txt", @"Photos\a.jpg" }.OrderBy(x => x), view.DupView.Where(r => r.IsChecked).Select(r => r.PathText).OrderBy(x => x));
            Click(view.FindControl<Button>("DupQueueBtn")!);
            await Until(() => t.DeleteQueue.Count == 2, "queued");
            Assert.All(t.DeleteQueue, q => Assert.Equal(DeleteSide.Backup, q.Side));

            // every copy of a set: refused (counting the copy already queued)
            Click(DupButton("Untick all"));
            Assert.DoesNotContain(view.DupView, r => r.IsChecked);
            view.DupView.First(r => r.PathText == @"Old\Photos\a.jpg").IsChecked = true;
            Click(view.FindControl<Button>("DupQueueBtn")!);
            for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.Equal(2, t.DeleteQueue.Count);

            // ---- right-click › Add to ignored folders (temporary): Old holds only Photos\a.jpg, so it's Old; the set goes
            var dGrid = view.FindControl<DataGrid>("DupGrid")!;
            DialogWindow? dlg = null;
            async Task<DialogWindow> Wait(string title) { await Until(() => (dlg = DialogWindow.Open.LastOrDefault(x => x.Title == title)) != null, title); Render(); return dlg!; }
            Button In(DialogWindow d, string text) => d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
            dGrid.SelectedItems.Clear();
            dGrid.SelectedItems.Add(view.DupView.First(r => r.PathText == @"Old\Photos\a.jpg"));
            dGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Add to ignored folders…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var fd = await Wait("Add to ignored folders");
            Assert.Equal(new[] { "Old" }, ((List<IgnorePickItem>)fd.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "IgnPickList").ItemsSource!).Select(i => i.Path));
            Assert.DoesNotContain(fd.GetVisualDescendants().OfType<RadioButton>(), r => r.Name == "IgnPickBoth"); // no sides
            Click(In(fd, "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Assert.DoesNotContain(view.DupView, r => r.PathText.EndsWith("a.jpg")); // one copy left: not a duplicate any more
            Assert.Equal("Ignored folders and files… (1)", DupIgnBtn().Content);
            Assert.Contains(@"This session: \Old", DupSummary().Text);
            Assert.DoesNotContain(@"\Old", t.IgnoredFolders);

            // the tab's dialog is Compare's: removing it checks again by itself
            Click(DupIgnBtn());
            var sd = await Wait("Ignored folders and files for Check duplicates");
            Assert.False(sd.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "from-settings:folder:Cache").IsEnabled); // ticked Check duplicates
            Click(sd.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == @"cmp-ign-remove:Folder:\Old"));
            Click(In(sd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0 && !view.IsBusy && view.DupView.Any(r => r.PathText == @"Old\Photos\a.jpg"), "checked again");

            // ---- right-click › Add file to ignored files (permanent, one file: an individual rule with only Check duplicates)
            dGrid.SelectedItems.Clear();
            dGrid.SelectedItems.Add(view.DupView.First(r => r.PathText == @"Docs\Copy\x.txt"));
            dGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Add file to ignored files…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var ff = await Wait("Add to ignored files");
            ff.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnPermanent").IsChecked = true;
            Render();
            Assert.True(ff.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnIndividual").IsChecked);
            Click(In(ff, "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Assert.Contains(@"Docs\Copy\x.txt", t.IgnoredFiles);
            Assert.True(IgnoreSets.UseOf(t, @"Docs\Copy\x.txt", true) is { Dupes: true, Compare: false, Find: false });
            Assert.DoesNotContain(view.DupView, r => r.PathText.EndsWith("x.txt"));

            // ---- a custom path (on the PC), by content: PC side
            view.FindControl<ComboBox>("DupSourceBox")!.SelectedIndex = 1;
            view.FindControl<TextBox>("DupPath")!.Text = pc;
            view.FindControl<RadioButton>("DupByContent")!.IsChecked = true;
            Click(view.FindControl<Button>("DupBtn")!);
            await Until(() => !view.IsBusy && view.DupView.Count == 2 && view.DupView.All(r => !r.InTarget), "custom checked");
            view.DupView[1].IsChecked = true;
            Click(view.FindControl<Button>("DupQueueBtn")!);
            await Until(() => t.DeleteQueue.Count == 3, "queued from the PC");
            Assert.Equal(DeleteSide.Pc, t.DeleteQueue[2].Side);
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");
            if (shots != null) { Directory.CreateDirectory(shots); Render(); win.CaptureRenderedFrame()?.Save(Path.Combine(shots, "66-dupes.png")); }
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
