using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LocalResourceLibrary.Core;

namespace LocalResourceLibrary.Clothesline;

internal sealed partial class ShelfWindow : Window
{
    private readonly LibraryService service;
    private readonly string dataDirectory;
    private readonly Canvas surface = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), ClipToBounds = true };
    private readonly DispatcherTimer pointerTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private readonly HashSet<string> selected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> cards = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImageSource?> images = new(StringComparer.Ordinal);
    private IReadOnlyList<ResourceItem> items = [];
    private string signature = "";
    private nint handle;
    private HwndSource? hwndSource;
    private NativeMethods.Rect monitor;
    private double scale = 1;
    private bool manuallyExpanded;
    private bool suppressed;
    private bool closed;
    private bool refreshing;
    private bool pendingRender;
    private bool draggingOut;
    private bool draggingIn;
    private int busy;
    private int menuCount;
    private int refreshCount;
    private int pointerCount;
    private int page;
    private int parentPid;
    private int hotkeyId;
    private int activeHotkeyId;
    private DateTime parentStart;
    private DateTime lastInteraction = DateTime.UtcNow;
    private DateTime lastDragOver;
    private DateTime dragExitRelease;
    private DateTime rightClickProtectionUntil;
    private Point dragStart;
    private string? pressedCard;
    private bool collapseSelectionAfterClick;
    private string hotkey = "Ctrl+Alt+L";
    private string? status;
    private DateTime statusUntil;
    private Window? settingsWindow;

    internal ShelfWindow(LibraryService service, string dataDirectory)
    {
        this.service = service;
        this.dataDirectory = dataDirectory;
        Title = "晾衣绳";
        Name = "ClotheslineWindow";
        AutomationProperties.SetAutomationId(this, "ClotheslineWindow");
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Height = 3;
        Content = surface;
        AllowDrop = true;
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => { PositionOnPrimaryMonitor(); Render(); _ = RefreshAsync(); pointerTimer.Start(); refreshTimer.Start(); };
        Closed += (_, _) => Cleanup();
        pointerTimer.Tick += (_, _) => PointerTick();
        refreshTimer.Tick += (_, _) => _ = RefreshAsync();
        PreviewDragEnter += OnDragOver;
        PreviewDragOver += OnDragOver;
        PreviewDragLeave += (_, _) => { dragExitRelease = DateTime.UtcNow.AddMilliseconds(850); };
        PreviewDrop += OnDrop;
        MouseEnter += (_, _) => { UpdateHover(); Touch(); };
        MouseMove += (_, _) => { UpdateHover(); Touch(); };
        MouseLeave += (_, _) => UpdateHover();
        PreviewMouseRightButtonDown += (_, _) => { rightClickProtectionUntil = DateTime.UtcNow.AddMilliseconds(500); Touch(); };
        PreviewMouseRightButtonUp += (_, _) => { rightClickProtectionUntil = DateTime.UtcNow.AddMilliseconds(300); Touch(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Collapse(); e.Handled = true; }
            if (!reveal.Interactive) { e.Handled = true; return; }
            if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            { foreach (var item in items) selected.Add(item.Id); UpdateSelection(); e.Handled = true; }
            if (e.Key == Key.Delete) { _ = UnmountAsync(selected.ToArray()); e.Handled = true; }
        };
        MouseWheel += (_, e) => { if (reveal.Interactive && items.Count > PageSize) { ChangePage(e.Delta < 0 ? 1 : -1); e.Handled = true; } };
    }

    internal void ProcessCommand(string[] args)
    {
        if (int.TryParse(Program.Value(args, "--parent-pid"), out var ownerPid))
        {
            try { using var owner = Process.GetProcessById(ownerPid); parentPid = ownerPid; parentStart = owner.StartTime; }
            catch (ArgumentException) { Close(); return; }
        }
        if (args.Contains("--quit")) { Close(); return; }
        var mountIndex = Array.IndexOf(args, "--mount");
        if (mountIndex >= 0)
        {
            var references = args.Skip(mountIndex + 1).TakeWhile(x => !x.StartsWith("--", StringComparison.Ordinal)).ToArray();
            if (references.Length > 0) { Expand(true); _ = MountAsync(references); }
        }
        if (args.Contains("--settings")) ShowSettings();
        else if (args.Contains("--toggle")) { if (expanded && !hiding) Collapse(); else Expand(true); }
        else if (args.Contains("--show")) Expand(true);
        else if (args.Contains("--hide")) Collapse();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        handle = new WindowInteropHelper(this).Handle;
        hwndSource = HwndSource.FromHwnd(handle);
        hwndSource?.AddHook(WindowMessage);
        // WPF owns layered-window styles. Do not rewrite them: that can break per-pixel transparency.
        try
        {
            var file = System.IO.Path.Combine(dataDirectory, "clothesline-settings.json");
            if (File.Exists(file)) hotkey = JsonSerializer.Deserialize<ShelfSettings>(File.ReadAllText(file))?.Hotkey ?? hotkey;
            if (!SetHotkey(hotkey, out var error)) { SetStatus(error); Log.Write(error); }
        }
        catch (Exception error) { Log.Write("读取快捷键设置：" + error.Message); SetHotkey("Ctrl+Alt+L", out _); }
    }

    private nint WindowMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam.ToInt32() == activeHotkeyId)
        {
            if (expanded && !hiding) Collapse(); else Expand(true);
            handled = true;
        }
        if (message is 0x02E0 or 0x007E) Dispatcher.BeginInvoke(PositionOnPrimaryMonitor);
        return 0;
    }

    private int PageSize => Math.Max(1, (int)((Width - 100) / 174));
    private void PositionOnPrimaryMonitor()
    {
        if (handle == 0 || closed) return;
        var oldMonitor = monitor;
        var oldScale = scale;
        monitor = NativeMethods.PrimaryMonitor();
        scale = Math.Max(1, NativeMethods.GetDpiForWindow(handle)) / 96d;
        Left = monitor.Left / scale;
        var width = Math.Max(320, (monitor.Right - monitor.Left) / scale);
        var changed = Math.Abs(Width - width) > .1 || double.IsNaN(Width) || oldScale != scale ||
            oldMonitor.Left != monitor.Left || oldMonitor.Top != monitor.Top || oldMonitor.Bottom != monitor.Bottom;
        Width = width;
        Top = monitor.Top / scale;
        if (!expanded && changed) Render();
        if (expanded && changed)
        {
            if (!draggingOut && pressedCard == null && menuCount == 0 && busy == 0) Render(); else pendingRender = true;
        }
    }

    private void PointerTick()
    {
        if (closed) return;
        pointerCount++;
        if (pointerCount % 20 == 0 && parentPid > 0)
        {
            try
            {
                using var parent = Process.GetProcessById(parentPid);
                if (parent.HasExited || parent.StartTime != parentStart) { Close(); return; }
            }
            catch (ArgumentException) { Close(); return; }
            catch (InvalidOperationException) { Close(); return; }
        }
        if (pointerCount % 50 == 0) PositionOnPrimaryMonitor();
        if (status != null && DateTime.UtcNow >= statusUntil) { status = null; pendingRender = true; }
        if (draggingIn && DateTime.UtcNow - lastDragOver > TimeSpan.FromMilliseconds(1000) && DateTime.UtcNow > dragExitRelease)
            draggingIn = false;
        var fullScreen = NativeMethods.FullScreen(handle);
        if (fullScreen && !manuallyExpanded && busy == 0 && menuCount == 0 && !draggingOut && !draggingIn)
        {
            reveal.Reset(); StopFrames();
            if (!suppressed) { suppressed = true; Hide(); Log.Write("全屏应用：暂时隐藏顶部热区。"); }
            return;
        }
        if (suppressed && !fullScreen)
        {
            suppressed = false;
            reveal.Reset();
            Height = 3;
            Top = monitor.Top / scale;
            Render();
            Show();
        }
        if (pressedCard != null && NativeMethods.GetAsyncKeyState(0x01) >= 0) pressedCard = null;
        if (pendingRender && !draggingOut && pressedCard == null && menuCount == 0) Render();
        UpdateHover();
        if (!NativeMethods.GetCursorPos(out var point)) return;
        var inside = expanded && point.X >= monitor.Left && point.X < monitor.Right &&
                     point.Y >= monitor.Top && point.Y < monitor.Top + Height * scale;
        if (inside) Touch();
        if (expanded && !hiding && !inside && busy == 0 && menuCount == 0 && !draggingOut && !draggingIn &&
            NativeMethods.GetAsyncKeyState(0x01) >= 0 && DateTime.UtcNow - lastInteraction > TimeSpan.FromMilliseconds(750)) Collapse();
    }

    private void Touch() => lastInteraction = DateTime.UtcNow;
    private bool IsWakeX(double x) => x >= monitor.Left + (monitor.Right - monitor.Left) * .25 &&
        x < monitor.Left + (monitor.Right - monitor.Left) * .75;
    private bool PointerInWakeRegion => NativeMethods.GetCursorPos(out var point) && IsWakeX(point.X);
    private bool RightClickInProgress => NativeMethods.GetAsyncKeyState(0x02) < 0 || DateTime.UtcNow < rightClickProtectionUntil;
    private void Expand(bool manual)
    {
        if (closed) return;
        if (!manual && NativeMethods.FullScreen(handle)) return;
        manuallyExpanded |= manual;
        suppressed = false;
        Touch();
        if (reveal.Phase is RevealPhase.Open or RevealPhase.Opening) { if (!IsVisible) Show(); return; }
        reveal.Open(Now);
        ropeMotion.Impulse(.5, 24);
        Render(); StartFrames();
        if (!IsVisible) Show();
        _ = RefreshAsync();
        Log.Write("展开" + (manual ? "（手动）" : "（顶部触发）"));
    }

    private void Collapse()
    {
        if (closed || hiding || busy > 0 || menuCount > 0 || draggingOut || draggingIn || pressedCard != null || RightClickInProgress) return;
        manuallyExpanded = false;
        reveal.Close(Now); StartFrames();
        Log.Write("收起");
    }

    private async Task RefreshAsync()
    {
        if (refreshing || closed) return;
        refreshing = true;
        try
        {
            var checkPaths = ++refreshCount % 8 == 1;
            var latest = await Task.Run(() => service.GetClotheslineItems(checkPaths));
            if (closed) return;
            if (!checkPaths)
            {
                var old = items.ToDictionary(x => x.Id, StringComparer.Ordinal);
                latest = latest.Select(item => old.TryGetValue(item.Id, out var previous) && item.Target == previous.Target
                    ? item with { IsMissing = previous.IsMissing } : item).ToArray();
            }
            var nextSignature = string.Join("\n", latest.Select(item => $"{item.Id}\t{item.Target}\t{item.DisplayName}\t{item.UpdatedAt:O}\t{item.IsMissing}\t{string.Join(',', item.Projects.Select(x => x.Id))}"));
            if (signature == nextSignature) return;
            signature = nextSignature;
            items = latest;
            selected.IntersectWith(items.Select(x => x.Id));
            page = Math.Min(page, Math.Max(0, (items.Count - 1) / PageSize));
            if (!draggingOut && pressedCard == null && menuCount == 0) Render(); else pendingRender = true;
        }
        catch (Exception error) { Log.Write("同步：" + error.Message); SetStatus("同步暂时不可用，稍后自动重试"); }
        finally { refreshing = false; }
    }

    private void Render()
    {
        if (closed) return;
        if (expanded && (draggingOut || pressedCard != null || menuCount > 0 || RightClickInProgress))
        { pendingRender = true; return; }
        pendingRender = false;
        InitializeScene();
        page = Math.Min(page, Math.Max(0, (items.Count - 1) / PageSize));
        ReconcileCards();
        chromeLayer.Children.Clear();
        if (items.Count == 0)
        {
            var empty = Label("把文件、文件夹或网页链接挂在这里", 15, Color.FromRgb(68, 74, 83));
            empty.Padding = new Thickness(22, 15, 22, 15);
            var hint = Pill(empty);
            hint.Width = 348;
            Canvas.SetLeft(hint, (Width - hint.Width) / 2); Canvas.SetTop(hint, 83); chromeLayer.Children.Add(hint);
        }
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        if (items.Count > PageSize)
        {
            controls.Children.Add(SmallButton("‹", "上一组", () => ChangePage(-1)));
            controls.Children.Add(Label($"{page + 1}/{Math.Max(1, (items.Count + PageSize - 1) / PageSize)}", 12, Color.FromRgb(78, 84, 92)));
            controls.Children.Add(SmallButton("›", "下一组", () => ChangePage(1)));
        }
        controls.Children.Add(Label($"晾衣绳 · {items.Count}", 12, Color.FromRgb(78, 84, 92)));
        controls.Children.Add(SmallButton("⚙", "设置全局快捷键", ShowSettings));
        controls.Children.Add(SmallButton("⌃", "收起", Collapse));
        var controlsPill = Pill(controls);
        controlsPill.Measure(new Size(double.PositiveInfinity, 30));
        Canvas.SetLeft(controlsPill, (Width - controlsPill.DesiredSize.Width) / 2); Canvas.SetTop(controlsPill, 204);
        chromeLayer.Children.Add(controlsPill);
        if (status != null && DateTime.UtcNow < statusUntil)
        {
            var message = Label(status, 12, Color.FromRgb(124, 60, 24));
            message.MaxWidth = Math.Max(300, Width - 600);
            message.TextTrimming = TextTrimming.CharacterEllipsis;
            var messagePill = Pill(message);
            Canvas.SetLeft(messagePill, 20); Canvas.SetTop(messagePill, 204); chromeLayer.Children.Add(messagePill);
        }
        UpdateSelection();
        ApplyMotion(Now);
        if (reveal.Phase != RevealPhase.Hidden) StartFrames();
    }

    private FrameworkElement CreateCard(ResourceItem item, int index)
    {
        var tilt = (index % 3 - 1) * 1.2;
        var rotation = new RotateTransform(tilt);
        var scaleTransform = new ScaleTransform(1, 1);
        var translation = new TranslateTransform();
        var transforms = new TransformGroup(); transforms.Children.Add(rotation); transforms.Children.Add(scaleTransform); transforms.Children.Add(translation);
        var root = new ShelfCard { Width = 150, Height = 158, RenderTransformOrigin = new Point(.5, 10d / 158), RenderTransform = transforms,
            ToolTip = item.Target + (item.IsMissing ? "\n路径暂时不可用；原引用已保留" : "\n双击打开 · 拖出使用 · Ctrl+单击多选") };
        AutomationProperties.SetName(root, item.DisplayName);
        AutomationProperties.SetAutomationId(root, "Card_" + item.Id);
        AutomationProperties.SetHelpText(root, item.Target + (item.IsMissing ? " · 路径不存在" : ""));
        var paper = new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromArgb(247, 249, 249, 247)),
            Padding = new Thickness(5), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)),
            Margin = new Thickness(0, 21, 0, 0), Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 4, Direction = 270, Opacity = .26 } };
        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(98) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(27) });
        var pictureFrame = new Border { CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromRgb(234, 237, 237)), ClipToBounds = true };
        var picture = new Grid();
        var fallback = Label(item.IsUrl ? "↗" : item.Type == "folder" ? "▰" : System.IO.Path.GetExtension(item.Target).Trim('.').ToUpperInvariant(), 27, Color.FromRgb(89, 110, 117));
        fallback.HorizontalAlignment = HorizontalAlignment.Center; fallback.VerticalAlignment = VerticalAlignment.Center;
        picture.Children.Add(fallback);
        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(12), IsHitTestVisible = false };
        picture.Children.Add(image);
        pictureFrame.Child = picture;
        content.Children.Add(pictureFrame);
        var title = Label(item.DisplayName, 12, item.IsMissing ? Color.FromRgb(161, 73, 52) : Color.FromRgb(47, 56, 65));
        title.TextTrimming = TextTrimming.CharacterEllipsis; title.VerticalAlignment = VerticalAlignment.Center;
        title.TextAlignment = TextAlignment.Center; title.Margin = new Thickness(2, 1, 2, 0); title.Padding = new Thickness(0);
        Grid.SetRow(title, 1); content.Children.Add(title);
        paper.Child = content; root.Children.Add(paper);
        var peg = new Border { Width = 10, Height = 28, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Top,
            Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(226, 229, 227), 0), new(Color.FromRgb(162, 168, 165), .45), new(Color.FromRgb(232, 234, 230), .6), new(Color.FromRgb(151, 156, 151), 1) }, 0),
            BorderBrush = new SolidColorBrush(Color.FromRgb(111, 119, 114)), BorderThickness = new Thickness(.6),
            Effect = new DropShadowEffect { BlurRadius = 2, ShadowDepth = 1, Opacity = .4 }, IsHitTestVisible = false };
        peg.Child = new Border { Height = 2, Width = 5, Background = new SolidColorBrush(Color.FromRgb(107, 117, 111)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
        root.Children.Add(peg);
        var missing = new Border { Background = new SolidColorBrush(Color.FromRgb(167, 75, 51)), CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 29, 7, 0), Child = Label("路径失效", 10, Colors.White),
            Visibility = item.IsMissing ? Visibility.Visible : Visibility.Collapsed };
        root.Children.Add(missing);
        var visual = new CardVisual(item, root, rotation, scaleTransform, translation, title, image, fallback, missing, peg);
        visuals.Add(item.Id, visual);
        root.Tag = paper;
        _ = LoadImageAsync(item, image, fallback);
        root.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!reveal.Interactive) { e.Handled = true; return; }
            Touch(); pressedCard = item.Id; dragStart = e.GetPosition(this);
            collapseSelectionAfterClick = false;
            if (e.ClickCount == 2) { pressedCard = null; _ = RunAsync(() => service.Open(item.Id)); e.Handled = true; return; }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            { if (!selected.Add(item.Id)) selected.Remove(item.Id); }
            else if (!selected.Contains(item.Id)) { selected.Clear(); selected.Add(item.Id); }
            else collapseSelectionAfterClick = selected.Count > 1;
            UpdateSelection();
        };
        root.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (pressedCard == item.Id && collapseSelectionAfterClick) { selected.Clear(); selected.Add(item.Id); UpdateSelection(); }
            pressedCard = null; collapseSelectionAfterClick = false;
        };
        root.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || pressedCard != item.Id || draggingOut) return;
            var location = e.GetPosition(this);
            if (Math.Abs(location.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(location.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressedCard = null; StartNativeDrag(visual.Item, root);
        };
        root.MouseEnter += (_, _) =>
        {
            if (!reveal.Interactive) return;
            visual.Zoom.Target = 1.015; visual.Angle.Velocity += 5;
            ropeMotion.Impulse((visual.X.Value + 75) / Width, 5); StartFrames();
        };
        root.MouseLeave += (_, _) => { visual.Zoom.Target = 1; StartFrames(); };
        root.ContextMenu = CreateMenu(item);
        root.ContextMenuOpening += (_, e) =>
        {
            if (!reveal.Interactive || visual.Removing.HasValue) { e.Handled = true; return; }
            selected.Add(item.Id); UpdateSelection();
        };
        return root;
    }

    private void UpdateSelection()
    {
        foreach (var entry in cards)
            if (entry.Value.Tag is Border border)
            {
                border.BorderBrush = selected.Contains(entry.Key) ? new SolidColorBrush(Color.FromRgb(59, 133, 159)) : new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
                border.BorderThickness = new Thickness(selected.Contains(entry.Key) ? 2 : 1);
            }
    }

    private async Task LoadImageAsync(ResourceItem item, Image image, TextBlock fallback)
    {
        var imageKey = item.Target + "\t" + item.UpdatedAt.ToString("O", CultureInfo.InvariantCulture);
        try
        {
            var photo = !item.IsUrl && item.Type == "file" && new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff" }.Contains(System.IO.Path.GetExtension(item.Target).ToLowerInvariant());
            if (!images.TryGetValue(imageKey, out var source))
            {
                source = await Task.Run<ImageSource?>(() =>
                {
                    try
                    {
                        if (item.IsUrl && item.Favicon is { Length: > 0 })
                        { using var stream = new MemoryStream(item.Favicon); return Decode(stream, 64); }
                        if (photo && File.Exists(item.Target) && new FileInfo(item.Target).Length < 64_000_000)
                        { using var stream = new FileStream(item.Target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Decode(stream, 300); }
                        return item.IsUrl ? null : NativeMethods.Icon(item.Target, item.Type == "folder");
                    }
                    catch { return item.IsUrl ? null : NativeMethods.Icon(item.Target, item.Type == "folder"); }
                });
                if (images.Count > 256) images.Clear();
                images[imageKey] = source;
            }
            if (closed || source == null || !visuals.TryGetValue(item.Id, out var current) || current.Image != image ||
                current.Item.Target != item.Target || current.Item.UpdatedAt != item.UpdatedAt) return;
            image.Source = source; fallback.Visibility = Visibility.Collapsed;
            if (photo && source.Width > 64) { image.Margin = new Thickness(0); image.Stretch = Stretch.UniformToFill; }
            else { image.Width = 48; image.Height = 48; }
        }
        catch (Exception error) { Log.Write("缩略图：" + error.Message); }
    }

    private static BitmapImage Decode(Stream stream, int pixels)
    {
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = pixels; image.StreamSource = stream; image.EndInit(); image.Freeze(); return image;
    }

    private ContextMenu CreateMenu(ResourceItem item)
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => { menuCount++; Touch(); };
        menu.Closed += (_, _) => { menuCount = Math.Max(0, menuCount - 1); Touch(); };
        menu.Items.Add(Menu("打开", () => _ = RunAsync(() => service.Open(item.Id))));
        if (!item.IsUrl) menu.Items.Add(Menu("在资源管理器中定位", () => _ = RunAsync(() => service.OpenLocation(item.Id))));
        menu.Items.Add(Menu(item.IsUrl ? "复制链接" : "复制路径", () =>
        { try { Clipboard.SetText(item.Target); SetStatus("已复制"); } catch (Exception error) { SetStatus(error.Message); } }));
        var favorites = new MenuItem { Header = "收藏到其他项目" };
        favorites.SubmenuOpened += async (_, _) =>
        {
            favorites.Items.Clear(); favorites.Items.Add(new MenuItem { Header = "正在读取…", IsEnabled = false });
            try
            {
                var projects = await Task.Run(() => service.GetSnapshot(false).Projects.Where(p => !ClotheslineProject.Is(p)).ToArray());
                favorites.Items.Clear();
                foreach (var project in projects)
                    favorites.Items.Add(Menu(project.Name, () => _ = RunAsync(() => service.AddToProject(item.Id, project.Id), "已收藏到「" + project.Name + "」")));
                if (projects.Length == 0) favorites.Items.Add(new MenuItem { Header = "请先在资源库创建项目", IsEnabled = false });
            }
            catch (Exception error) { favorites.Items.Clear(); favorites.Items.Add(new MenuItem { Header = error.Message, IsEnabled = false }); }
        };
        favorites.Items.Add(new MenuItem { Header = "读取项目…", IsEnabled = false }); menu.Items.Add(favorites);
        menu.Items.Add(new Separator());
        var unmount = Menu("从晾衣绳取下", () => _ = UnmountAsync([item.Id]));
        AutomationProperties.SetAutomationId(unmount, "ClotheslineUnmountMenu"); menu.Items.Add(unmount);
        return menu;
    }

    private void StartNativeDrag(ResourceItem clicked, FrameworkElement source)
    {
        if (!selected.Contains(clicked.Id)) { selected.Clear(); selected.Add(clicked.Id); UpdateSelection(); }
        var chosen = items.Where(item => selected.Contains(item.Id)).ToArray();
        // Never supply stale paths to the destination. No resolution scans or file mutations run during OLE capture.
        var available = chosen.Where(item => item.IsUrl || File.Exists(item.Target) || Directory.Exists(item.Target)).ToArray();
        if (available.Length == 0) { SetStatus("路径已失效，请在资源库修复引用"); return; }
        draggingOut = true;
        foreach (var id in selected)
            if (visuals.TryGetValue(id, out var v)) { v.Lift.Target = -9; v.Angle.Velocity += 8; }
        StartFrames();
        if (available.Length != chosen.Length) SetStatus("已跳过路径失效的资源");
        try
        {
            var result = DragDrop.DoDragDrop(source, DragPayload.Create(available), DragDropEffects.Copy | DragDropEffects.Link);
            Log.Write($"原生拖出 {available.Length} 项；目标效果={result}；挂载保留。");
        }
        catch (Exception error) { Log.Write(error.ToString()); SetStatus(error.Message); }
        finally
        {
            draggingOut = false; draggingIn = false; pressedCard = null;
            foreach (var id in selected)
                if (visuals.TryGetValue(id, out var v)) { v.Lift.Target = 0; v.Angle.Velocity -= 6; }
            Touch(); Render(); StartFrames();
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!expanded && !PointerInWakeRegion) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        if (draggingOut) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        var references = DragPayload.Read(e.Data);
        var itemIds = DragPayload.ReadItemIds(e.Data, service.DatabasePath);
        var accepted = references.Length > 0 || itemIds.Length > 0;
        e.Effects = accepted && e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy :
            accepted && e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.None;
        if (e.Effects != DragDropEffects.None)
        {
            draggingIn = true; lastDragOver = DateTime.UtcNow; Touch();
            // ShowActivated=false: activation during OLE drag would steal Explorer's mouse capture.
            Expand(false);
        }
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!expanded && !PointerInWakeRegion) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        e.Handled = true;
        if (draggingOut) { e.Effects = DragDropEffects.None; return; }
        var references = DragPayload.Read(e.Data);
        var itemIds = DragPayload.ReadItemIds(e.Data, service.DatabasePath);
        var accepted = references.Length > 0 || itemIds.Length > 0;
        e.Effects = accepted && e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy :
            accepted && e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.None;
        draggingIn = false; Touch();
        if (e.Effects == DragDropEffects.None) return;
        Log.Write("接受放置：" + reveal.Phase);
        Expand(false);
        if (itemIds.Length > 0) await RunAsync(() => service.MountClotheslineItems(itemIds), "已挂到晾衣绳");
        else if (references.Length > 0) await MountAsync(references);
    }

    private async Task MountAsync(string[] references)
    {
        await RunAsync(() =>
        {
            var result = service.MountClotheslineReferences(references);
            Log.Write($"挂载：引用 {references.Length} 项，新资源 {result.Added}，新增挂载 {result.AddedMemberships}。");
        }, "已挂到晾衣绳");
    }

    private Task UnmountAsync(string[] ids) => ids.Length == 0 ? Task.CompletedTask : RunAsync(() =>
    {
        service.UnmountClotheslineItems(ids);
        Log.Write($"取下 {ids.Length} 项，仅解除晾衣绳挂载。");
    }, "已取下，原文件和其他收藏保留");

    private async Task RunAsync(Action action, string? success = null)
    {
        busy++; Touch();
        try { await Task.Run(action); if (success != null) SetStatus(success); await RefreshAsync(); }
        catch (Exception error) { Log.Write(error.ToString()); SetStatus(error.Message); }
        finally { busy--; Touch(); }
    }

    private void SetStatus(string message)
    {
        status = message; statusUntil = DateTime.UtcNow.AddSeconds(7);
        if (expanded && !draggingOut && pressedCard == null && menuCount == 0) Render();
    }

    private void ChangePage(int delta)
    { page = Math.Clamp(page + delta, 0, Math.Max(0, (items.Count - 1) / PageSize)); Touch(); Render(); }

    private static MenuItem Menu(string title, Action action)
    { var item = new MenuItem { Header = title }; item.Click += (_, _) => action(); return item; }

    private static TextBlock Label(string text, double size, Color color) => new()
    { Text = text, FontSize = size, Foreground = new SolidColorBrush(color), FontFamily = new FontFamily("Microsoft YaHei UI"), Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };

    private static Border Pill(UIElement content) => new()
    { Background = new SolidColorBrush(Color.FromArgb(236, 249, 250, 248)), CornerRadius = new CornerRadius(13), Child = content,
      Effect = new DropShadowEffect { BlurRadius = 7, ShadowDepth = 2, Opacity = .16 } };

    private static Button SmallButton(string title, string tooltip, Action click)
    {
        var button = new Button { Content = title, ToolTip = tooltip, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(9, 1, 9, 1), FontSize = 15, Cursor = Cursors.Hand, Focusable = false };
        button.Click += (_, _) => click(); return button;
    }

    private void ShowSettings()
    {
        Expand(true);
        if (settingsWindow != null) { settingsWindow.Activate(); return; }
        busy++;
        var input = new TextBox { Text = hotkey, Margin = new Thickness(0, 12, 0, 12), Padding = new Thickness(8), FontSize = 15 };
        var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        var save = new Button { Content = "保存快捷键", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(20, 7, 20, 7), IsDefault = true };
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "全局展开 / 收起快捷键", FontSize = 17 }); panel.Children.Add(input);
        panel.Children.Add(new TextBlock { Text = "例如 Ctrl+Alt+L、Ctrl+Shift+F10。\n更改立即生效。顶部热区默认位于主显示器。", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(error); panel.Children.Add(save);
        var window = new Window { Title = "晾衣绳设置", Width = 410, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = panel, Topmost = true, ShowInTaskbar = false, Owner = this };
        settingsWindow = window;
        save.Click += (_, _) =>
        {
            var previous = hotkey;
            if (!SetHotkey(input.Text, out var message)) { error.Text = message; return; }
            try
            {
                var file = System.IO.Path.Combine(dataDirectory, "clothesline-settings.json");
                File.WriteAllText(file, JsonSerializer.Serialize(new ShelfSettings(hotkey), new JsonSerializerOptions { WriteIndented = true }));
                window.Close(); SetStatus("快捷键已保存：" + hotkey);
            }
            catch (Exception exception) { SetHotkey(previous, out _); error.Text = "保存失败：" + exception.Message; }
        };
        window.Closed += (_, _) => { settingsWindow = null; busy--; Touch(); };
        window.Show(); window.Activate(); input.Focus();
    }

    private bool SetHotkey(string text, out string error)
    {
        error = "";
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) { error = "请包含 Ctrl、Alt、Shift 或 Win 修饰键。"; return false; }
        uint modifiers = 0;
        foreach (var part in parts[..^1])
        {
            modifiers |= part.ToUpperInvariant() switch { "CTRL" or "CONTROL" => 2u, "ALT" => 1u, "SHIFT" => 4u, "WIN" or "WINDOWS" => 8u, _ => 0u };
            if (!new[] { "CTRL", "CONTROL", "ALT", "SHIFT", "WIN", "WINDOWS" }.Contains(part.ToUpperInvariant())) { error = "无法识别快捷键修饰键。"; return false; }
        }
        if (!Enum.TryParse<Key>(parts[^1], true, out var key) || key == Key.None || KeyInterop.VirtualKeyFromKey(key) == 0)
        { error = "请输入字母或 F1–F24 等有效按键。"; return false; }
        var nextId = ++hotkeyId;
        // The same combination need not be re-registered; Windows rejects duplicate registration.
        if (activeHotkeyId > 0 && string.Equals(text, hotkey, StringComparison.OrdinalIgnoreCase)) return true;
        if (!NativeMethods.RegisterHotKey(handle, nextId, modifiers | 0x4000u, (uint)KeyInterop.VirtualKeyFromKey(key)))
        { error = "快捷键已被其他程序占用，请换一个组合。"; return false; }
        if (activeHotkeyId > 0) NativeMethods.UnregisterHotKey(handle, activeHotkeyId);
        activeHotkeyId = nextId; hotkey = text.Trim(); Log.Write("注册全局快捷键：" + hotkey); return true;
    }

    private void Cleanup()
    {
        closed = true; StopFrames(); pointerTimer.Stop(); refreshTimer.Stop();
        if (activeHotkeyId > 0) NativeMethods.UnregisterHotKey(handle, activeHotkeyId);
        hwndSource?.RemoveHook(WindowMessage); hwndSource = null;
        images.Clear(); surface.Children.Clear();
    }

    private sealed record ShelfSettings(string Hotkey);
}

internal sealed class ShelfCard : Grid
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ShelfCardAutomationPeer(this);
    private sealed class ShelfCardAutomationPeer(ShelfCard owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => "ClotheslineCard";
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
