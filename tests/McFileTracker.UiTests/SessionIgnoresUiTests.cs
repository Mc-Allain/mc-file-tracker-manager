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

public class SessionIgnoresUiTests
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
        Render();
        return d!;
    }

    static void Render() { AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    static Button DialogButton(DialogWindow d, string text) => d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
    static CheckBox Pick(DialogWindow d, string tag) => d.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "from-settings:" + tag);

    static void MakeFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
    }

    [AvaloniaFact]
    public async Task Rules_and_groups_from_Settings_can_be_added_for_a_session_in_Find_copies_and_Compare()
    {
        var root = Path.Combine(TestApp.Root, "session-test");
        var pc = Path.Combine(root, "pc");
        var ssd = Path.Combine(root, "ssd");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            MakeFile(Path.Combine(pc, @"Photos\a.jpg"));
            MakeFile(Path.Combine(pc, @"Docs\d.txt"));
            MakeFile(Path.Combine(pc, @"Docs\keep.md"));
            MakeFile(Path.Combine(pc, @"Docs\node_modules\y.js"));
            Directory.CreateDirectory(Path.Combine(ssd, "Photos"));
            Directory.CreateDirectory(Path.Combine(ssd, "Docs"));
            var t = TargetLocator.Create(ssd, "Session SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = pc;
            t.IgnoredFolders.Add("node_modules");         // Compare (Download path) on, Find copies (Custom) off
            t.IgnoredFiles.Add("d.txt");
            IgnoreSets.SetUse(t, "d.txt", true, find: true); // ticked Find copies (Custom) too
            var photos = new McFileTracker.Core.Record { Name = "Photos", PcFolder = Path.Combine(pc, "Photos"), TargetSubPath = "Photos" };
            var docs = new McFileTracker.Core.Record { Name = "Docs", PcFolder = Path.Combine(pc, "Docs"), TargetSubPath = "Docs" };
            IgnoreSets.SetLink(photos, false, IgnoreSets.FolderKey("node_modules"), compare: false, find: true); // Photos uses it for Find copies
            t.Records.Add(photos);
            t.Records.Add(docs);
            store.Targets.Add(t);
            store.SaveTargets();

            var win = new MainWindow { Width = 1300, Height = 900 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            void Tab(string name) { var tb = view.FindControl<RadioButton>(name)!; tb.IsChecked = true; Click(tb); Dispatcher.UIThread.RunJobs(); }
            var shots = Environment.GetEnvironmentVariable("MCFT_SHOTS");

            // ---- Find copies, folder pair Photos: what Photos already uses is greyed; Settings ticks don't count for a pair
            Tab("TabFind");
            var fsb = view.FindControl<ComboBox>("FindSourceBox")!;
            SourceOption Opt(ComboBox box, string display) => ((List<SourceOption>)box.ItemsSource!).First(o => o.Display == display);
            fsb.SelectedItem = Opt(fsb, "Folder pair: Photos");
            Render();
            Button FindIgnBtn() => view.FindControl<StackPanel>("FindIgnoreGroup")!.GetVisualDescendants().OfType<Button>().Single();
            Click(FindIgnBtn());
            var fd = await WaitDialog("Ignored folders and files for Find copies");
            Assert.False(Pick(fd, "folder:node_modules").IsEnabled);
            Assert.True(Pick(fd, "file:d.txt").IsEnabled);
            Assert.True(Pick(fd, "group:Dev junk").IsEnabled);
            Click(DialogButton(fd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");

            // ---- Find copies, Docs: add node_modules for Path A only; the search leaves Docs' node_modules out
            fsb.SelectedItem = Opt(fsb, "Folder pair: Docs");
            Render();
            Click(FindIgnBtn());
            fd = await WaitDialog("Ignored folders and files for Find copies");
            Pick(fd, "folder:node_modules").IsChecked = true;
            fd.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "FromSideA").IsChecked = true;
            Click(fd.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FromSettingsAdd"));
            Render();
            Assert.False(Pick(fd, "folder:node_modules").IsEnabled); // already added now
            Assert.Contains(fd.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == "A (PC)");
            if (shots != null) { Directory.CreateDirectory(shots); fd.CaptureRenderedFrame()?.Save(Path.Combine(shots, "60-find-from-settings.png")); }
            Click(DialogButton(fd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Render();
            Assert.Contains("node_modules", view.FindControl<StackPanel>("FindIgnoreGroup")!.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "FindIgnoreSummary").Text);
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count > 0, "find Docs");
            Assert.DoesNotContain(view.FindView, r => r.PathText.StartsWith("node_modules"));
            Assert.Contains(view.FindView, r => r.PathText == "d.txt"); // Settings' Find tick is for Custom only

            // ---- Find copies, Custom: only what's ticked Find copies (Custom) in Settings is greyed
            fsb.SelectedItem = Opt(fsb, "Custom (Path A / Path B below)");
            Render();
            Click(FindIgnBtn());
            fd = await WaitDialog("Ignored folders and files for Find copies");
            Assert.False(Pick(fd, "file:d.txt").IsEnabled);
            Assert.True(Pick(fd, "folder:node_modules").IsEnabled);
            Click(DialogButton(fd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");

            // ---- Compare, download path: what's ticked Compare (Download path) is greyed
            Tab("TabCompare");
            var csb = view.FindControl<ComboBox>("SourceBox")!;
            Render();
            Button CmpIgnBtn() => view.FindControl<StackPanel>("CmpIgnoreGroup")!.GetVisualDescendants().OfType<Button>().Single();
            Click(CmpIgnBtn());
            var cd = await WaitDialog("Ignored folders and files for Compare");
            Assert.False(Pick(cd, "folder:node_modules").IsEnabled);
            Assert.False(Pick(cd, "file:d.txt").IsEnabled);
            Assert.True(Pick(cd, "group:Dev junk").IsEnabled);
            Click(DialogButton(cd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");

            // ---- Compare, folder pair Docs: nothing used yet; a typed rule and one from Settings leave files out at once
            csb.SelectedItem = ((List<SourceOption>)csb.ItemsSource!).First(o => o.Kind == "record" && o.Id == docs.Id);
            Render();
            Click(view.FindControl<Button>("CompareBtn")!);
            List<ResultRow> Leaves() => ((IEnumerable<ResultRow>)view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource!).SelectMany(r => r.HasChildren ? r.Children : new List<ResultRow> { r }).ToList();
            await Until(() => !view.IsBusy && view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource is IEnumerable<ResultRow> rr && rr.Any(), "compare Docs");
            foreach (var r in ((IEnumerable<ResultRow>)view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource!).Where(r => r.HasChildren)) r.IsExpanded = true;
            Assert.Contains(Leaves(), r => r.Item.RelPath == "keep.md");
            Click(CmpIgnBtn());
            cd = await WaitDialog("Ignored folders and files for Compare");
            Assert.True(Pick(cd, "folder:node_modules").IsEnabled);
            cd.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "CmpIgnKindFile").IsChecked = true;
            cd.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "CmpIgnName").Text = "*.md";
            Click(cd.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CmpIgnAdd"));
            Pick(cd, "folder:node_modules").IsChecked = true;
            Click(cd.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FromSettingsAdd"));
            Render();
            if (shots != null) cd.CaptureRenderedFrame()?.Save(Path.Combine(shots, "61-compare-session-ignores.png"));
            Click(DialogButton(cd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Render();
            Assert.DoesNotContain(Leaves(), r => r.Item.RelPath == "keep.md" || r.Item.RelPath.StartsWith("node_modules"));
            Assert.Contains(Leaves(), r => r.Item.RelPath == "d.txt");
            var cmpSummary = view.FindControl<StackPanel>("CmpIgnoreGroup")!.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "CmpIgnoreSummary").Text;
            Assert.Contains("This session: *.md, node_modules", cmpSummary);
            Assert.Equal("Ignored folders and files… (2)", CmpIgnBtn().Content);

            // removing one asks for a new comparison (files come back)
            Click(CmpIgnBtn());
            cd = await WaitDialog("Ignored folders and files for Compare");
            Click(cd.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "cmp-ign-remove:File:*.md"));
            Click(DialogButton(cd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Assert.Empty((IEnumerable<ResultRow>)view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource!);
            Click(view.FindControl<Button>("CompareBtn")!);
            await Until(() => !view.IsBusy && view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource is IEnumerable<ResultRow> rr && rr.Any(), "compare again");
            Assert.Contains(Leaves(), r => r.Item.RelPath == "keep.md");
            // Photos (another source) has its own, empty list
            csb.SelectedItem = ((List<SourceOption>)csb.ItemsSource!).First(o => o.Kind == "record" && o.Id == photos.Id);
            Render();
            Assert.Equal("Ignored folders and files… (0)", CmpIgnBtn().Content);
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
