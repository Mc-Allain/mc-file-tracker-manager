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
            for (int n = 1; n <= 5; n++) MakeFile(Path.Combine(pc, $@"Docs\more{n}.txt"));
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
            Assert.True(fd.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "FromSideA").IsChecked); // A by default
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

            // right-click › Ignore this file in A…, saved in Settings for both sides: linked to Docs for Find copies only
            var fGrid = view.FindControl<DataGrid>("FindGrid")!;
            fGrid.SelectedItem = view.FindView.First(r => r.PathText == "keep.md");
            fGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Ignore this file in A…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var pf = await WaitDialog("Ignore files in A");
            Assert.True(pf.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnTemporary").IsChecked);
            Assert.True(pf.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnPickA").IsChecked); // the item's side
            pf.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnPermanent").IsChecked = true;
            pf.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnPickBoth").IsChecked = true;
            Assert.True(pf.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnIndividual").IsChecked); // one file: individual by default
            pf.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnNewGroup").IsChecked = true;
            await Task.Delay(100); Render(); Render();
            if (shots != null) pf.CaptureRenderedFrame()?.Save(Path.Combine(shots, "62-find-right-click-permanent.png"));
            Click(DialogButton(pf, "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            // files saved in Settings go into a new group, linked to Docs on both sides; the individual list isn't touched
            Assert.DoesNotContain(@"\keep.md", t.IgnoredFiles);
            var keepGroup = t.IgnoreGroups.Single(g => g.Files.Contains(@"\keep.md"));
            Assert.StartsWith("Find copies – ", keepGroup.Name);
            Assert.True(keepGroup is { Compare: false, Find: false }); // Settings' Custom: untouched
            Assert.True(IgnoreSets.LinkOf(docs, true, keepGroup.Id) is { Compare: false, Find: true, FindSide: "AB" }); // the pair's own side
            // a big selection: a fast list with Tick all / Untick all; saved into the existing group, which says where it's used
            await Until(() => !view.IsBusy, "searched");
            foreach (var r in view.FindView) fGrid.SelectedItems.Add(r);
            fGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Ignore this file in A…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var many = await WaitDialog("Ignore files in A");
            var pickList = many.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "IgnPickList");
            var pickItems = (List<IgnorePickItem>)pickList.ItemsSource!;
            Assert.Equal(view.FindView.Count, pickItems.Count);
            Click(many.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "IgnUntickAll"));
            Assert.All(pickItems, i => Assert.False(i.IsChecked));
            Click(many.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "IgnTickAll"));
            Assert.All(pickItems, i => Assert.True(i.IsChecked));
            Assert.Contains("ticked", many.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "IgnPickCount").Text);
            many.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnPermanent").IsChecked = true;
            Render();
            // more than 5 ticked: no individual choice, a group; 5 or fewer: individual comes back as the default
            RadioButton ManyRadio(string n) => many.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == n);
            Assert.True(pickItems.Count(i => i.IsChecked) > 5);
            Assert.False(ManyRadio("IgnIndividual").IsVisible);
            Assert.True(ManyRadio("IgnNewGroup").IsChecked);
            Assert.True(many.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "IgnTooMany").IsVisible);
            foreach (var it in pickItems.Where(i => i.Path.StartsWith("more"))) it.IsChecked = false;
            Assert.True(ManyRadio("IgnIndividual").IsVisible && ManyRadio("IgnIndividual").IsChecked == true);
            foreach (var it in pickItems.Where(i => i.Path.StartsWith("more"))) it.IsChecked = true;
            Assert.False(ManyRadio("IgnIndividual").IsVisible);
            Assert.True(ManyRadio("IgnNewGroup").IsChecked);
            pickItems.First(i => i.Path == "d.txt").IsChecked = false;
            var existingBox = many.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "IgnExistingGroupBox");
            existingBox.SelectedItem = keepGroup.Name;
            Render();
            Assert.True(many.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnExistingGroup").IsChecked);
            Assert.Contains("Also used by: Docs (Find copies, side A + B)", many.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "IgnGroupUsedBy").Text);
            Click(DialogButton(many, "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Assert.Equal(1, t.IgnoreGroups.Count(g => g.Name.StartsWith("Find copies – "))); // no second group
            Assert.DoesNotContain(@"\d.txt", keepGroup.Files); // unticked
            Assert.Equal(keepGroup.Files.Count, keepGroup.Files.Distinct(StringComparer.OrdinalIgnoreCase).Count()); // nothing twice
            Assert.DoesNotContain(@"\keep.md", t.IgnoredFiles);
            Assert.Equal(new[] { "d.txt" }, t.IgnoredFiles);
            await Until(() => !view.IsBusy && view.FindView.All(r => r.PathText == "d.txt"), "only d.txt left");

            // Path B changed too, so it searched again by itself
            await Until(() => !view.IsBusy && !view.FindView.Any(r => r.PathText == "keep.md"), "searched again");
            Assert.Contains(view.FindView, r => r.PathText == "d.txt");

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

            // removing one compares again by itself (files come back), keeping the ticks
            Leaves().First(r => r.Item.RelPath == "d.txt").IsChecked = true;
            Click(CmpIgnBtn());
            cd = await WaitDialog("Ignored folders and files for Compare");
            Click(cd.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "cmp-ign-remove:File:*.md"));
            Click(DialogButton(cd, "Close"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            await Until(() => !view.IsBusy && Leaves().Any(r => r.Item.RelPath == "keep.md"), "compared again by itself");
            Assert.True(Leaves().First(r => r.Item.RelPath == "d.txt").IsChecked);

            // right-click › Add file to ignored files…, temporary (the default): this source's session list only
            var cGrid = view.FindControl<DataGrid>("ResultsGrid")!;
            cGrid.SelectedItem = ((IEnumerable<ResultRow>)cGrid.ItemsSource!).First(r => r.Item.RelPath == "keep.md");
            cGrid.ContextMenu!.Items.OfType<MenuItem>().First(m => m.Header as string == "Add file to ignored files…").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var rc = await WaitDialog("Add to ignored files");
            Assert.True(rc.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == "IgnTemporary").IsChecked);
            Assert.DoesNotContain(rc.GetVisualDescendants().OfType<RadioButton>(), r => r.Name == "IgnPickBoth"); // no sides in Compare
            if (shots != null) rc.CaptureRenderedFrame()?.Save(Path.Combine(shots, "63-compare-right-click.png"));
            Click(DialogButton(rc, "Ignore"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Render();
            Assert.DoesNotContain(Leaves(), r => r.Item.RelPath == "keep.md");
            Assert.Equal("Ignored folders and files… (2)", CmpIgnBtn().Content);
            Assert.Equal(new[] { "d.txt" }, t.IgnoredFiles); // nothing new in Settings
            // Photos (another source) has its own, empty list
            csb.SelectedItem = ((List<SourceOption>)csb.ItemsSource!).First(o => o.Kind == "record" && o.Id == photos.Id);
            Render();
            Assert.Equal("Ignored folders and files… (0)", CmpIgnBtn().Content);

            // ---- Settings: the Find side follows the Find copies (Custom) tick, and the other way round
            Tab("TabSettings");
            Render();
            var table = view.FindControl<Border>("IgnoreTable")!;
            ComboBox SideBox(string rule) => table.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "IgnSide:" + rule);
            CheckBox FindTick(string rule) => table.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "use-find:" + rule);
            Assert.Equal("—", SideBox("node_modules").SelectedItem); // Find copies (Custom) off
            Assert.Equal("A", SideBox("d.txt").SelectedItem);
            SideBox("node_modules").SelectedIndex = 3; // A + B ticks it
            Assert.True(FindTick("node_modules").IsChecked);
            Assert.True(IgnoreSets.UseOf(t, "node_modules", false) is { Find: true, FindSide: "AB" });
            Assert.True(IgnoreSets.LinkOf(photos, false, IgnoreSets.FolderKey("node_modules")) is { FindSide: "A" }); // the pair's side stays
            var ft = FindTick("d.txt"); ft.IsChecked = false; Click(ft);
            Assert.Equal("—", SideBox("d.txt").SelectedItem);
            Assert.False(IgnoreSets.UseOf(t, "d.txt", true).Find);
            ft.IsChecked = true; Click(ft); // ticking starts on A
            Assert.Equal("A", SideBox("d.txt").SelectedItem);
            SideBox("d.txt").SelectedIndex = 0; // — unticks it
            Assert.False(FindTick("d.txt").IsChecked);
            Assert.False(IgnoreSets.UseOf(t, "d.txt", true).Find);
            // groups too
            var gSide = view.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "GroupSide:Dev junk");
            Assert.Equal("—", gSide.SelectedItem);
            gSide.SelectedIndex = 2;
            await Until(() => t.IgnoreGroups[0] is { Find: true, FindSide: "B" }, "group side");
            Render();
            Assert.True(view.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Tag as string == "group-find:Dev junk").IsChecked);
            if (shots != null) win.CaptureRenderedFrame()?.Save(Path.Combine(shots, "64-settings-sides.png"));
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
