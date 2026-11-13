using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalResourceLibrary.Clothesline;
using LocalResourceLibrary.Core;
using Microsoft.Data.Sqlite;

namespace LocalResourceLibrary.ClotheslineUiChecks;

internal static class Program
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static int assertions;
    private static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, Private)!.GetValue(instance)!;
    private static object? Call(object instance, string method, params object?[] args) => instance.GetType().GetMethod(method, Private | BindingFlags.DeclaredOnly)!.Invoke(instance, args);
    private static void Assert(bool ok, string message)
    { if (!ok) throw new InvalidOperationException(message); assertions++; Console.WriteLine("PASS " + message); }
    private static void Await(Task task)
    {
        var frame = new DispatcherFrame();
        var dispatcher = Dispatcher.CurrentDispatcher;
        _ = task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false));
        Dispatcher.PushFrame(frame); task.GetAwaiter().GetResult();
    }
    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    [STAThread]
    private static int Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root = Path.Combine(Path.GetTempPath(), "ClotheslineUiChecks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ShelfWindow? window = null;
        try
        {
            var service = new LibraryService(Path.Combine(root, "library.db"));
            service.EnsureClotheslineProject();
            var path = Path.Combine(root, "one.txt"); File.WriteAllText(path, "fixture");
            service.MountClotheslineReferences([path]);
            var item = service.GetClotheslineItems(false).Single();
            window = new ShelfWindow(service, root) { Width = 1280 };
            Await((Task)Call(window, "RefreshAsync")!);
            var cards = Field<Dictionary<string, FrameworkElement>>(window, "cards");
            var original = cards[item.Id];
            var reveal = Field<ShelfReveal>(window, "reveal");
            var cardLayer = Field<Canvas>(window, "cardLayer");
            var chrome = Field<Canvas>(window, "chromeLayer");
            var t = Now;
            reveal.Hover(true, t); reveal.Advance(t + .2); Call(window, "ApplyMotion", t + .2);
            Assert(cardLayer.Visibility == Visibility.Hidden && chrome.Visibility == Visibility.Hidden && !original.IsEnabled,
                "Peek hides and disables actual card and control trees");
            Assert(window.Height == 32, "Peek window uses 32 logical pixels");
            reveal.Hover(true, t + .751); reveal.Advance(t + .85); Call(window, "ApplyMotion", t + .85);
            Assert(cardLayer.Visibility == Visibility.Visible && !original.IsEnabled && !cardLayer.IsHitTestVisible,
                "Opening shows cards but blocks ordinary input");
            reveal.Advance(t + 1.04); Call(window, "ApplyMotion", t + 1.04);
            Assert(original.IsEnabled && cardLayer.IsHitTestVisible && window.Height == 238, "Full reveal enables the existing card");
            Call(window, "SetStatus", "fixture status");
            Assert(ReferenceEquals(original, cards[item.Id]), "Status update preserves card identity");
            Field<HashSet<string>>(window, "selected").Add(item.Id); Call(window, "UpdateSelection");
            Assert(ReferenceEquals(original, cards[item.Id]), "Selection preserves card identity");

            using var db = new SqliteConnection("Data Source=" + service.DatabasePath); db.Open();
            void Sql(string sql) { using var command = db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }
            Sql("UPDATE Item SET alias='renamed fixture' WHERE id='" + item.Id + "'");
            Await((Task)Call(window, "RefreshAsync")!);
            Assert(ReferenceEquals(original, cards[item.Id]) && System.Windows.Automation.AutomationProperties.GetName(original) == "renamed fixture",
                "Metadata refresh updates text in the same card");

            Sql("CREATE TRIGGER fail_test_unmount BEFORE DELETE ON ProjectItem BEGIN SELECT RAISE(ABORT,'fixture failure'); END");
            Await((Task)Call(window, "UnmountAsync", (object)new[] { item.Id })!);
            Assert(service.GetClotheslineItems(false).Count == 1 && ReferenceEquals(original, cards[item.Id]) && original.IsEnabled,
                "Failed unmount retains membership and usable card");
            Sql("DROP TRIGGER fail_test_unmount");

            typeof(ShelfWindow).GetField("menuCount", Private)!.SetValue(window, 1);
            service.UnmountClotheslineItems([item.Id]);
            Await((Task)Call(window, "RefreshAsync")!);
            Assert(ReferenceEquals(original, cards[item.Id]) && Field<bool>(window, "pendingRender"),
                "External removal defers reconciliation while a menu owns the card");
            typeof(ShelfWindow).GetField("menuCount", Private)!.SetValue(window, 0);
            Call(window, "Render");
            Assert(!cards.ContainsKey(item.Id) && cardLayer.Children.Contains(original) && !original.IsEnabled,
                "Successful unmount keeps a non-interactive departing visual");
            Assert(File.Exists(path) && service.GetResource(item.Id, false).Id == item.Id, "Take-down retains original file and library resource");
            Await(Task.Delay(270)); Call(window, "OnFrame", null, EventArgs.Empty);
            Assert(!cardLayer.Children.Contains(original), "Departing visual is removed after animation");

            reveal.Reset(); Call(window, "Render");
            service.MountClotheslineItems([item.Id]); Await((Task)Call(window, "RefreshAsync")!);
            var visual = Field<System.Collections.IDictionary>(window, "visuals")[item.Id]!;
            Assert(Field<MotionSpring>(visual, "Lift").Value == 0, "Hidden changes settle without playing a mount animation");
            reveal.Open(Now); reveal.Advance(Now + .3); Call(window, "ApplyMotion", Now + .3);
            for (var i = 0; i < 8; i++) { var file = Path.Combine(root, "extra" + i + ".txt"); File.WriteAllText(file, "fixture"); service.MountClotheslineReferences([file]); }
            Await((Task)Call(window, "RefreshAsync")!);
            Assert(cards.Count == 6, "Batch mount respects visible page capacity");
            Call(window, "ChangePage", 1);
            Assert(cards.Count == 3 && cardLayer.Children.Count == 3, "Pagination replaces off-page cards without take-down ghosts");

            // WPF constructs these routed arguments internally for OLE. Exercise the real handler
            // while its ordinary card input is disabled by the opening state.
            DragEventArgs DropArgs(DataObject data)
            {
                var constructor = typeof(DragEventArgs).GetConstructor(Private, null,
                    [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)], null)!;
                var args = (DragEventArgs)constructor.Invoke([data, DragDropKeyStates.None, DragDropEffects.Copy, window, new Point(600, 1)]);
                args.RoutedEvent = DragDrop.PreviewDropEvent;
                return args;
            }
            void FinishOperation()
            {
                var deadline = Now + 5;
                while (Field<int>(window, "busy") > 0 && Now < deadline) Await(Task.Delay(10));
                Assert(Field<int>(window, "busy") == 0, "Drop operation completes");
            }
            reveal.Reset(); reveal.Open(Now); Call(window, "ApplyMotion", Now);
            var invalid = DropArgs(new DataObject(DataFormats.UnicodeText, "ordinary text"));
            Call(window, "OnDrop", window, invalid);
            Assert(invalid.Handled && invalid.Effects == DragDropEffects.None && service.GetClotheslineItems(false).Count == 9,
                "Unsupported text drop changes no memberships");
            var quickPath = Path.Combine(root, "quick.txt"); File.WriteAllText(quickPath, "quick drop fixture");
            var quick = DropArgs(new DataObject(DataFormats.FileDrop, new[] { quickPath }));
            Assert(reveal.Phase == RevealPhase.Opening && !cardLayer.IsEnabled, "Quick-drop fixture begins before controls become interactive");
            Call(window, "OnDrop", window, quick); FinishOperation();
            Assert(quick.Effects == DragDropEffects.Copy && service.GetClotheslineItems(false).Count == 10,
                "Opening accepts a quick file drop through the real handler");
            Call(window, "OnDrop", window, DropArgs(new DataObject(DataFormats.FileDrop, new[] { quickPath }))); FinishOperation();
            Assert(service.GetClotheslineItems(false).Count == 10, "Repeated quick drop does not duplicate a membership");
            var idleDeadline = Now + 3;
            while (Field<bool>(window, "frameAttached") && Now < idleDeadline)
            { Await(Task.Delay(12)); Call(window, "OnFrame", null, EventArgs.Empty); }
            Assert(!Field<bool>(window, "frameAttached"), "Settled scene unsubscribes from frame updates");
            Call(window, "Cleanup");
            Assert(!Field<bool>(window, "frameAttached"), "Cleanup detaches frame updates");
            Console.WriteLine($"{assertions} UI behavior assertions passed; no window displayed or visual inspection performed.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            if (window != null) Call(window, "Cleanup");
            SqliteConnection.ClearAllPools();
            // All paths are generated below the unique test root.
            Directory.Delete(root, true);
        }
    }
}
