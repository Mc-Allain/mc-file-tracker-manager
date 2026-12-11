using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using McFileTracker.App;
using McFileTracker.Core;
using Xunit;

namespace McFileTracker.UiTests;

public class DownloadPromptUiTests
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

    static void Click(Control c) => c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    const string Title = "Pick this target's download path";

    [AvaloniaFact]
    public async Task Dont_show_again_stops_the_prompt_on_opening_that_target_only()
    {
        var root = Path.Combine(TestApp.Root, "prompt-test");
        var store = McFileTracker.App.App.Instance.Store;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "ssd"));
            var t = TargetLocator.Create(Path.Combine(root, "ssd"), "Prompt SSD", TargetKind.Folder, store.Targets, out _)!;
            store.Targets.Add(t);
            store.SaveTargets();
            var win = new MainWindow { Width = 1300, Height = 900 };
            win.Show();

            // opening it asks, with the tick; Later + tick: saved for this target
            win.ShowTarget(t);
            DialogWindow? d = null;
            await Until(() => (d = DialogWindow.Open.LastOrDefault(x => x.Title == Title)) != null, "prompt");
            var skip = d!.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "SkipDownloadPrompt");
            skip.IsChecked = true;
            Click(d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Later"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
            Assert.True(t.SkipDownloadPrompt);
            Assert.True(store.Targets.Single(x => x.Id == t.Id).SkipDownloadPrompt);

            // opening it again: no prompt
            win.ShowHome();
            win.ShowTarget(t);
            for (int i = 0; i < 40; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.DoesNotContain(DialogWindow.Open, x => x.Title == Title);

            // an action that needs the path still asks (without the tick)
            var view = (TargetView)win.FindControl<ContentControl>("Host")!.Content!;
            Click(view.FindControl<Button>("CompareBtn")!);
            await Until(() => (d = DialogWindow.Open.LastOrDefault(x => x.Title == Title)) != null, "asked by Compare");
            Assert.DoesNotContain(d!.GetVisualDescendants().OfType<CheckBox>(), c => c.Name == "SkipDownloadPrompt");
            Click(d.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Later"));
            await Until(() => DialogWindow.Open.Count == 0, "closed");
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
