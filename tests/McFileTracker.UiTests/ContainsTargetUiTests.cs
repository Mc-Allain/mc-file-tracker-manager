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

public class ContainsTargetUiTests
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

    static void MakeFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
    }

    [AvaloniaFact]
    public async Task A_folder_pair_and_Path_A_may_contain_the_target_which_is_skipped()
    {
        var root = Path.Combine(TestApp.Root, "contains-test");
        var pc = Path.Combine(root, "pc");
        var ssd = Path.Combine(pc, "ssd");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            MakeFile(Path.Combine(pc, "a.txt"));
            MakeFile(Path.Combine(pc, @"Photos\p.jpg"));
            MakeFile(Path.Combine(ssd, @"All\old.txt"));
            var t = TargetLocator.Create(ssd, "Inside SSD", TargetKind.Folder, store.Targets, out _)!;
            t.DownloadPath = Path.Combine(root, "dl");
            Directory.CreateDirectory(t.DownloadPath);
            var all = new McFileTracker.Core.Record { Name = "All", PcFolder = pc, TargetSubPath = "All" };
            t.Records.Add(all);
            store.Targets.Add(t);
            store.SaveTargets();

            var win = new MainWindow { Width = 1300, Height = 900 };
            win.Show();
            win.ShowTarget(t);
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Dispatcher.UIThread.RunJobs();
            void Tab(string name) { var tb = view.FindControl<RadioButton>(name)!; tb.IsChecked = true; Click(tb); Dispatcher.UIThread.RunJobs(); }

            // ---- the folder pair dialog explains it instead of refusing
            Tab("TabPairs");
            var recList = view.FindControl<ListBox>("RecordList")!;
            recList.SelectedItem = ((List<RecordRow>)recList.ItemsSource!).First(r => r.Name == "All");
            Click(view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Edit" && b.IsEffectivelyVisible));
            DialogWindow? pd = null;
            await Until(() => (pd = DialogWindow.Open.LastOrDefault(x => x.Title == "Edit folder pair")) != null, "pair dialog");
            Render();
            var note = pd!.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "PairContainsTarget");
            Assert.True(note.IsVisible);
            Assert.Contains("is inside this folder", note.Text);
            Click(pd.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save"));
            DialogWindow? same = null;
            await Until(() => (same = DialogWindow.Open.LastOrDefault(x => x.Title == "Same drive")) != null, "same drive");
            Click(same!.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save anyway"));
            await Until(() => DialogWindow.Open.Count == 0, "pair saved");

            // ---- Compare the pair: the target isn't read on the PC side
            Tab("TabCompare");
            var csb = view.FindControl<ComboBox>("SourceBox")!;
            csb.SelectedItem = ((List<SourceOption>)csb.ItemsSource!).First(o => o.Kind == "record" && o.Id == all.Id);
            Render();
            Click(view.FindControl<Button>("CompareBtn")!);
            await Until(() => !view.IsBusy && view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource is IEnumerable<ResultRow> rr && rr.Any(), "compare");
            var rows = ((IEnumerable<ResultRow>)view.FindControl<DataGrid>("ResultsGrid")!.ItemsSource!).SelectMany(r => r.Leaves).ToList();
            Assert.Contains(rows, r => r.Item.RelPath == "a.txt");
            Assert.DoesNotContain(rows, r => r.Item.RelPath.StartsWith("ssd", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("contains the target", view.FindControl<TextBlock>("CompareInfo")!.Text);

            // ---- Find copies, Custom: Path A contains the target
            Tab("TabFind");
            var fsb = view.FindControl<ComboBox>("FindSourceBox")!;
            fsb.SelectedItem = ((List<SourceOption>)fsb.ItemsSource!).First(o => o.Kind == "custom");
            view.FindControl<TextBox>("FindA")!.Text = pc;
            view.FindControl<TextBox>("FindB")!.Text = "All";
            Render();
            Click(view.FindControl<Button>("FindBtn")!);
            await Until(() => !view.IsBusy && view.FindView.Count > 0, "find");
            Assert.Contains(view.FindView, r => r.PathText == "a.txt");
            Assert.DoesNotContain(view.FindView, r => r.PathText.StartsWith("ssd", StringComparison.OrdinalIgnoreCase));
            var findNote = view.FindControl<TextBlock>("FindNote")!;
            Assert.True(findNote.IsVisible);
            Assert.Contains("Path A contains the target", findNote.Text);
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
