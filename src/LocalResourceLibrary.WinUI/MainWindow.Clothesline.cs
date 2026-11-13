using LocalResourceLibrary.Core;
using LocalResourceLibrary.WinUI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace LocalResourceLibrary.WinUI;

public sealed partial class MainWindow
{
    private ClotheslineController _clothesline = null!;
    private DispatcherQueueTimer? _clotheslineSync;
    private bool _clotheslineReading;
    private bool _clotheslineStarted;
    private bool _clotheslineStarting;
    private bool _clotheslineClosed;
    private string? _clotheslineStamp;

    private void InitializeClothesline()
    {
        _clothesline = new ClotheslineController(_library.DatabasePath);
        _tray.ClotheslineShowRequested += () => DispatcherQueue.TryEnqueue(() => SendClothesline("--show"));
        _tray.ClotheslineHideRequested += () => DispatcherQueue.TryEnqueue(() => SendClothesline("--hide"));
        Closed += (_, _) =>
        {
            _clotheslineClosed = true;
            _clotheslineSync?.Stop();
            if (_clotheslineStarted) try { _clothesline.Send("--quit"); } catch { /* Parent exit is also monitored by the companion. */ }
        };
    }

    private async Task StartClotheslineAsync()
    {
        if (_clotheslineStarted || _clotheslineStarting || _clotheslineClosed) return;
        _clotheslineStarting = true;
        try
        {
            await Task.Run(() => _library.EnsureClotheslineProject());
            if (_clotheslineClosed) return;
            await RefreshClotheslineAsync();
            _clothesline.Send();
            _clotheslineStarted = true;
            _clotheslineSync = DispatcherQueue.CreateTimer();
            _clotheslineSync.Interval = TimeSpan.FromMilliseconds(750);
            _clotheslineSync.Tick += async (_, _) => await RefreshClotheslineAsync();
            _clotheslineSync.Start();
        }
        catch (Exception exception) { _vm.Status = _text["ClotheslineUnavailable"] + " " + exception.Message; }
        finally { _clotheslineStarting = false; }
    }

    private static string ClotheslineStamp(IReadOnlyList<ResourceItem> items) => string.Join("|", items
        .OrderBy(item => item.Id, StringComparer.Ordinal)
        .Select(item => $"{item.Id}:{item.UpdatedAt:O}:{item.LastOpenedAt:O}:{item.OpenCount}:{item.Target}:{item.Alias}:" +
            string.Join(",", item.Projects.Select(project => project.Id).Order(StringComparer.Ordinal))));

    private async Task RefreshClotheslineAsync()
    {
        if (_clotheslineClosed || _clotheslineReading || _vm.IsBusy || _dialogOpen || _selectionChanging || _rendering) return;
        SyncDraft();
        // Do not replace an edit baseline underneath the user's unsaved changes.
        // The next idle tick catches up after Save/Discard, using normal conflict-aware edits.
        if (_vm.IsDirty) return;
        var baseline = _vm.Snapshot;
        _clotheslineReading = true;
        try
        {
            var items = await Task.Run(() => _library.GetClotheslineItems(false));
            var stamp = ClotheslineStamp(items);
            if (stamp == _clotheslineStamp) return;
            var snapshot = await Task.Run(ReadMetadata);
            if (_clotheslineClosed || _vm.IsBusy || _dialogOpen || _selectionChanging || _rendering ||
                !ReferenceEquals(baseline, _vm.Snapshot)) return;
            SyncDraft();
            if (_vm.IsDirty) return;
            _clotheslineStamp = stamp;
            Render(snapshot, _vm.Selected?.Id, preserveSelection: true);
        }
        catch (Exception exception) { _vm.Status = _text["ClotheslineUnavailable"] + " " + exception.Message; }
        finally { _clotheslineReading = false; }
    }

    private void SendClothesline(string command)
    {
        try { _clothesline.Send(command); }
        catch (Exception exception) { _vm.Status = _text["ClotheslineUnavailable"] + " " + exception.Message; }
    }

    private async void Clothesline_Click(object sender, RoutedEventArgs e)
    {
        if (!_clotheslineStarted) await StartClotheslineAsync();
        if (_clotheslineStarted) SendClothesline("--toggle");
    }

    private async Task MountSelectionToClotheslineAsync(string[] ids)
    {
        if (ids.Length == 0 || !await EnsureEditsAsync()) return;
        if (await RunAsync(() => _library.MountClotheslineItems(ids), "ClotheslineMounted", checkPaths: false))
            SendClothesline("--show");
    }

    private async Task UnmountSelectionFromClotheslineAsync(string[] ids)
    {
        if (ids.Length == 0 || !await EnsureEditsAsync()) return;
        await RunAsync(() => _library.UnmountClotheslineItems(ids), "ClotheslineUnmounted", checkPaths: false);
    }
}
