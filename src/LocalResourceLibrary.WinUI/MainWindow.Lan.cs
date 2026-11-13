using System.Runtime.InteropServices.WindowsRuntime;
using LocalResourceLibrary.Lan;
using LocalResourceLibrary.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;
using Windows.ApplicationModel.DataTransfer;

namespace LocalResourceLibrary.WinUI;

public sealed partial class MainWindow
{
    private LanPreviewService _lanPreview = null!;
    private Task _lanStartupTask = Task.CompletedTask;
    private bool _lanStartedOnLoad;
    private bool _lanTokenPersisted;

    private void InitializeLanPreview()
    {
        var token = LanPreviewSettingsStore.LoadOrCreateToken(_library.DatabasePath, out _lanTokenPersisted);
        _lanPreview = new LanPreviewService(_library, new LanPreviewOptions { PairingToken = token });
        // Actual tray exit awaits disposal before closing; this also covers other window teardown paths.
        Closed += async (_, _) => await _lanPreview.DisposeAsync();
    }

    private async Task StartLanOnLoadAsync()
    {
        if (_lanStartedOnLoad) return;
        _lanStartedOnLoad = true;
        _lanStartupTask = StartLanAsync();
        await _lanStartupTask;
    }

    private async Task StartLanAsync()
    {
        try
        {
            await _lanPreview.StartAsync();
            if (!_lanPreview.IsRunning) _vm.Status = _text["LanUnavailable"];
        }
        catch (Exception)
        {
            // LAN startup must not prevent local resource management or display an unexpected startup dialog.
            _vm.Status = _text["LanUnavailable"];
        }
    }

    private async Task StopLanForExitAsync()
    {
        await _lanStartupTask;
        await _lanPreview.DisposeAsync();
    }

    private async void SendToTablet_Click(object sender, RoutedEventArgs e)
    {
        if (!_vm.HasSingleSelection || _vm.IsBusy || _dialogOpen) return;
        var itemId = _vm.Selected!.Id;
        if (!await EnsureEditsAsync()) return;
        _vm.IsBusy = true;
        try
        {
            await _lanStartupTask;
            var result = await _lanPreview.SendAsync(itemId);
            _vm.Status = _text[result.HasReceiver ? "LanSent" : "LanQueued"];
        }
        catch (Exception exception) { await ShowErrorAsync(exception); }
        finally { _vm.IsBusy = false; UpdateInteractionCommands(); }
    }

    private string PairingAddress(string address) => address.TrimEnd('/') + "/#pair=" + _lanPreview.PairingToken;

    private async void LanPreview_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || _vm.IsBusy) return;
        _dialogOpen = true;
        UpdateInteractionCommands();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        try
        {
            await _lanStartupTask;
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            var adapter = new ComboBox { Header = _text["LanAdapter"], HorizontalAlignment = HorizontalAlignment.Stretch };
            var address = new TextBox { Header = _text["LanAddress"], IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
            var qr = new Image { Width = 210, Height = 210, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
            var copy = new Button { Content = _text["LanCopyAddress"] };
            var refresh = new Button { Content = _text["LanRefresh"] };
            var toggle = new Button();
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            controls.Children.Add(copy);
            controls.Children.Add(refresh);
            controls.Children.Add(toggle);
            var body = new StackPanel { Spacing = 12, MinWidth = 400, MaxWidth = 470 };
            body.Children.Add(status);
            body.Children.Add(new TextBlock { Text = _text["LanHelp"], TextWrapping = TextWrapping.Wrap, FontSize = 13 });
            body.Children.Add(adapter);
            body.Children.Add(address);
            body.Children.Add(qr);
            body.Children.Add(controls);
            body.Children.Add(message);
            body.Children.Add(new TextBlock { Text = _text["LanPrivateLink"], TextWrapping = TextWrapping.Wrap, FontSize = 12 });
            AutomationProperties.SetAutomationId(status, "LanServiceStatus");
            AutomationProperties.SetAutomationId(adapter, "LanAddressSelector");
            AutomationProperties.SetAutomationId(address, "LanPairingAddress");
            AutomationProperties.SetAutomationId(qr, "LanPairingQrCode");
            AutomationProperties.SetName(qr, _text["LanAddress"]);
            AutomationProperties.SetAutomationId(copy, "LanCopyAddressButton");
            AutomationProperties.SetAutomationId(refresh, "LanRefreshAddressButton");
            AutomationProperties.SetAutomationId(toggle, "LanToggleServiceButton");
            var dialog = new ContentDialog
            {
                Title = _text["LanPreview"],
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
                Content = new ScrollViewer { Content = body, MaxHeight = 590, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
                CloseButtonText = _text["LanClose"]
            };
            AutomationProperties.SetAutomationId(dialog, "LanPreviewDialog");
            string? operationMessage = null;
            string? renderedAddress = null;
            var updating = false;
            void UpdateStatus()
            {
                status.Text = _lanPreview.IsRunning ? _text.Format("LanRunning", _lanPreview.ConnectedReceivers) : _text["LanStopped"];
                toggle.Content = _text[_lanPreview.IsRunning ? "LanStop" : "LanStart"];
                copy.IsEnabled = !updating && _lanPreview.IsRunning && !string.IsNullOrEmpty(address.Text);
                var messages = new List<string>();
                if (!string.IsNullOrEmpty(operationMessage)) messages.Add(operationMessage);
                if (!string.IsNullOrEmpty(_lanPreview.LastError)) messages.Add(ErrorText.FormatMessage(_lanPreview.LastError, _text));
                if (_lanPreview.IsRunning && adapter.Items.Count == 0) messages.Add(_text["LanNoAddress"]);
                if (!_lanTokenPersisted) messages.Add(_text["LanTokenWarning"]);
                message.Text = string.Join("\n", messages);
            }
            async Task UpdateAddressAsync()
            {
                var pairingAddress = _lanPreview.IsRunning && adapter.SelectedItem is string selected ? PairingAddress(selected) : "";
                address.Text = pairingAddress;
                UpdateStatus();
                if (renderedAddress == pairingAddress) return;
                renderedAddress = pairingAddress;
                qr.Source = null;
                qr.Visibility = pairingAddress.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (pairingAddress.Length == 0) return;
                var bytes = PngByteQRCodeHelper.GetQRCode(pairingAddress, QRCodeGenerator.ECCLevel.Q, 6);
                var bitmap = new BitmapImage();
                using var memory = new MemoryStream(bytes, writable: false);
                using var stream = memory.AsRandomAccessStream();
                await bitmap.SetSourceAsync(stream);
                if (renderedAddress == pairingAddress) qr.Source = bitmap;
            }
            async Task UpdateAddressesAsync(bool refreshNetwork)
            {
                if (updating) return;
                updating = true;
                refresh.IsEnabled = toggle.IsEnabled = adapter.IsEnabled = false;
                UpdateStatus();
                try
                {
                    if (refreshNetwork) await _lanPreview.RefreshAddressesAsync();
                    var previous = adapter.SelectedItem as string;
                    adapter.Items.Clear();
                    foreach (var available in _lanPreview.ReceiverAddresses) adapter.Items.Add(available);
                    adapter.SelectedItem = previous != null && adapter.Items.Contains(previous) ? previous : adapter.Items.FirstOrDefault();
                    await UpdateAddressAsync();
                }
                catch (Exception exception)
                {
                    operationMessage = ErrorText.Format(exception, _text);
                    if (!_lanPreview.IsRunning)
                    {
                        adapter.Items.Clear();
                        await UpdateAddressAsync();
                    }
                }
                finally
                {
                    updating = false;
                    refresh.IsEnabled = toggle.IsEnabled = adapter.IsEnabled = true;
                    UpdateStatus();
                }
            }
            adapter.SelectionChanged += async (_, _) =>
            {
                if (updating) return;
                try { await UpdateAddressAsync(); }
                catch (Exception exception) { operationMessage = ErrorText.Format(exception, _text); UpdateStatus(); }
            };
            refresh.Click += async (_, _) => { operationMessage = null; await UpdateAddressesAsync(true); };
            toggle.Click += async (_, _) =>
            {
                if (updating) return;
                updating = true;
                toggle.IsEnabled = refresh.IsEnabled = false;
                operationMessage = null;
                try
                {
                    if (_lanPreview.IsRunning) await _lanPreview.StopAsync();
                    else await _lanPreview.StartAsync();
                }
                catch (Exception exception) { operationMessage = ErrorText.Format(exception, _text); }
                finally { updating = false; toggle.IsEnabled = refresh.IsEnabled = true; }
                await UpdateAddressesAsync(false);
            };
            copy.Click += (_, _) =>
            {
                try
                {
                    var data = new DataPackage();
                    data.SetText(address.Text);
                    Clipboard.SetContent(data);
                    operationMessage = _text["LanAddressCopied"];
                }
                catch (Exception exception) { operationMessage = ErrorText.Format(exception, _text); }
                UpdateStatus();
            };
            timer.Tick += (_, _) => UpdateStatus();
            await UpdateAddressesAsync(false);
            timer.Start();
            await dialog.ShowAsync();
        }
        catch (Exception exception)
        {
            _dialogOpen = false;
            await ShowErrorAsync(exception);
        }
        finally
        {
            timer.Stop();
            _dialogOpen = false;
            UpdateInteractionCommands();
        }
    }
}
