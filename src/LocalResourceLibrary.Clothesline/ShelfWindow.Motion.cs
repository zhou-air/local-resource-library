using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LocalResourceLibrary.Core;

namespace LocalResourceLibrary.Clothesline;

internal sealed partial class ShelfWindow
{
    private readonly ShelfReveal reveal = new();
    private readonly RopeMotion ropeMotion = new();
    private readonly Canvas ropeLayer = new() { IsHitTestVisible = false };
    private readonly Canvas cardLayer = new();
    private readonly Canvas chromeLayer = new();
    private readonly Rectangle wakeStrip = new() { Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
    private readonly Path ropePath = new() { Stroke = new SolidColorBrush(Color.FromRgb(143, 147, 151)), StrokeThickness = 1.4 };
    private readonly Path ropeHighlight = new() { Stroke = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), StrokeThickness = .4 };
    private readonly Dictionary<string, CardVisual> visuals = new(StringComparer.Ordinal);
    private HashSet<string> renderedIds = new(StringComparer.Ordinal);
    private bool sceneInitialized, frameAttached;
    private double lastFrame, accumulator;
    private bool expanded => reveal.Phase is RevealPhase.Opening or RevealPhase.Open || (hiding && reveal.Contents > 0);
    private bool hiding => reveal.Phase == RevealPhase.Closing;
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private sealed class CardVisual(ResourceItem item, FrameworkElement root, RotateTransform rotation,
        ScaleTransform scaleTransform, TranslateTransform translation, TextBlock title, Image image, TextBlock fallback,
        FrameworkElement missing, FrameworkElement peg)
    {
        internal ResourceItem Item = item;
        internal readonly FrameworkElement Root = root, Missing = missing, Peg = peg;
        internal readonly RotateTransform Rotation = rotation;
        internal readonly ScaleTransform Scale = scaleTransform;
        internal readonly TranslateTransform Translation = translation;
        internal readonly TextBlock Title = title, Fallback = fallback;
        internal readonly Image Image = image;
        internal readonly MotionSpring X = new(), Lift = new(), Angle = new(), Zoom = new(1), PegAngle = new();
        internal double? Removing;
        internal double LastAnchorX, LastAnchorY;
        internal bool HasAnchor;
        internal bool Moving => X.Moving || Lift.Moving || Angle.Moving || Zoom.Moving || PegAngle.Moving || Removing.HasValue;
    }

    private void InitializeScene()
    {
        if (sceneInitialized) return;
        sceneInitialized = true;
        surface.Children.Add(wakeStrip);
        surface.Children.Add(ropeLayer); surface.Children.Add(cardLayer); surface.Children.Add(chromeLayer);
        ropeLayer.Children.Add(ropePath); ropeLayer.Children.Add(ropeHighlight);
        Canvas.SetTop(ropeHighlight, -.55);
    }

    private bool InHoverRegion()
    {
        if (!NativeMethods.GetCursorPos(out var p)) return false;
        var depth = reveal.Phase == RevealPhase.Peek ? Math.Max(3, Height) : 3;
        return IsWakeX(p.X) && p.Y >= monitor.Top && p.Y <= monitor.Top + depth * scale;
    }

    private void UpdateHover()
    {
        if (closed || suppressed || draggingIn || draggingOut || reveal.Phase is RevealPhase.Open or RevealPhase.Opening) return;
        var before = reveal.Phase;
        reveal.Hover(!NativeMethods.FullScreen(handle) && InHoverRegion(), Now);
        if (before != reveal.Phase)
        {
            Touch();
            ropeMotion.Impulse(.5, 24);
            if (reveal.Phase == RevealPhase.Opening) { Render(); _ = RefreshAsync(); }
            StartFrames();
        }
    }

    private void StartFrames()
    {
        if (frameAttached || closed || suppressed) return;
        lastFrame = Now; accumulator = 0;
        frameAttached = true; CompositionTarget.Rendering += OnFrame;
    }

    private void StopFrames()
    {
        if (!frameAttached) return;
        CompositionTarget.Rendering -= OnFrame; frameAttached = false;
    }

    private void OnFrame(object? sender, EventArgs args)
    {
        if (closed || suppressed) { StopFrames(); return; }
        var now = Now;
        UpdateHover();
        var previous = reveal.Phase;
        reveal.Advance(now);
        if (previous != reveal.Phase && reveal.Phase == RevealPhase.Hidden) Render();
        // Bound catch-up after suspension/debugger pauses; never integrate a large unstable step.
        accumulator += Math.Clamp(now - lastFrame, 0, 1d / 15);
        lastFrame = now;
        while (accumulator >= RopeMotion.StepSeconds)
        {
            ropeMotion.Step(RopeMotion.StepSeconds);
            foreach (var visual in visuals.Values)
            {
                visual.X.Step(RopeMotion.StepSeconds);
                visual.Lift.Step(RopeMotion.StepSeconds);
                visual.Angle.Step(RopeMotion.StepSeconds, 95, 13);
                visual.Zoom.Step(RopeMotion.StepSeconds);
                visual.PegAngle.Step(RopeMotion.StepSeconds);
            }
            accumulator -= RopeMotion.StepSeconds;
        }
        foreach (var entry in visuals.Where(x => x.Value.Removing.HasValue && now - x.Value.Removing.Value >= .24).ToArray())
            RemoveVisual(entry.Key);
        ApplyMotion(now);
        if (!reveal.Moving && reveal.Phase != RevealPhase.Peek && !ropeMotion.Moving && !visuals.Values.Any(v => v.Moving)) StopFrames();
    }

    private void ApplyMotion(double now)
    {
        InitializeScene();
        Height = reveal.Height;
        surface.Width = Width; surface.Height = Height;
        var full = reveal.Contents;
        var hasContents = full > .001 && reveal.Phase != RevealPhase.Peek;
        surface.Background = hasContents ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : Brushes.Transparent;
        wakeStrip.Width = Width / 2; wakeStrip.Height = Height; Canvas.SetLeft(wakeStrip, Width / 4);
        cardLayer.Visibility = chromeLayer.Visibility = hasContents ? Visibility.Visible : Visibility.Hidden;
        cardLayer.IsEnabled = chromeLayer.IsEnabled = reveal.Interactive;
        cardLayer.IsHitTestVisible = chromeLayer.IsHitTestVisible = reveal.Interactive;
        cardLayer.Opacity = chromeLayer.Opacity = full;
        chromeLayer.RenderTransform = new TranslateTransform(0, -24 * (1 - full));
        ropeLayer.Visibility = reveal.Phase == RevealPhase.Hidden ? Visibility.Hidden : Visibility.Visible;
        ropeLayer.Opacity = Math.Clamp((Height - 3) / 20, 0, 1);
        // Off-screen ends leave just the lower arc visible during peek.
        var offset = -22 * (1 - full);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(14, 14 + offset), false, false);
            var points = Enumerable.Range(1, RopeMotion.Count - 1).Select(i =>
            {
                var f = i / (double)(RopeMotion.Count - 1);
                return new Point(14 + (Width - 28) * f, 14 + ropeMotion.At(f) + offset);
            }).ToArray();
            context.PolyLineTo(points, true, true);
        }
        geometry.Freeze(); ropePath.Data = geometry; ropeHighlight.Data = geometry;
        foreach (var v in visuals.Values)
        {
            var fraction = Math.Clamp((v.X.Value + 75 - 14) / Math.Max(1, Width - 28), 0, 1);
            var anchorY = 14 + ropeMotion.At(fraction) + offset;
            if (v.HasAnchor)
            {
                // Horizontal support motion and changes in local slope give the hanging card inertia.
                var dx = v.X.Value - v.LastAnchorX;
                var dy = anchorY - v.LastAnchorY;
                v.Angle.Velocity += Math.Clamp(-dx * 1.2 + dy * (fraction - .5) * 2, -15, 15);
            }
            v.HasAnchor = true; v.LastAnchorX = v.X.Value; v.LastAnchorY = anchorY;
            v.Angle.Target = Math.Clamp((ropeMotion.At(Math.Min(1, fraction + .01)) - ropeMotion.At(Math.Max(0, fraction - .01))) * .15, -2, 2);
            Canvas.SetLeft(v.Root, v.X.Value); Canvas.SetTop(v.Root, anchorY - 10);
            v.Rotation.Angle = v.Angle.Value; v.Scale.ScaleX = v.Scale.ScaleY = v.Zoom.Value;
            v.Translation.Y = v.Lift.Value;
            v.Peg.RenderTransform = new RotateTransform(v.PegAngle.Value, 5, 10);
            v.Root.Opacity = v.Removing.HasValue ? Math.Clamp(1 - (now - v.Removing.Value) / .24, 0, 1) : draggingOut && selected.Contains(v.Item.Id) ? .6 : 1;
        }
        AutomationProperties.SetItemStatus(this, reveal.Phase.ToString());
    }

    private void RemoveVisual(string id)
    {
        if (visuals.Remove(id, out var v)) cardLayer.Children.Remove(v.Root);
        cards.Remove(id);
    }

    private void ReconcileCards()
    {
        var visible = items.Skip(page * PageSize).Take(PageSize).ToArray();
        var live = items.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var visibleIds = visible.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var animate = reveal.Phase is RevealPhase.Open or RevealPhase.Opening;
        var loadImpulses = new List<(double Fraction, double Speed)>();
        var releasedAt = new List<double>();
        foreach (var entry in visuals.ToArray())
        {
            if (visibleIds.Contains(entry.Key)) continue;
            if (!animate || live.Contains(entry.Key)) { RemoveVisual(entry.Key); continue; }
            if (entry.Value.Removing.HasValue) continue;
            entry.Value.Removing = Now;
            releasedAt.Add(entry.Value.X.Value);
            loadImpulses.Add(((entry.Value.X.Value + 75 - 14) / Math.Max(1, Width - 28), -180));
            entry.Value.Lift.Target = -20;
            entry.Value.Angle.Velocity += entry.Value.X.Value + 75 < Width / 2 ? -24 : 24;
            entry.Value.PegAngle.Target = -18;
            entry.Value.Root.IsHitTestVisible = false; entry.Value.Root.IsEnabled = false;
            cards.Remove(entry.Key);
        }
        var start = (Width - (visible.Length * 174 - 24)) / 2;
        for (var i = 0; i < visible.Length; i++)
        {
            var item = visible[i];
            var x = start + i * 174;
            if (!visuals.TryGetValue(item.Id, out var v))
            {
                var card = CreateCard(item, i);
                v = visuals[item.Id];
                cardLayer.Children.Add(card); cards[item.Id] = card;
                v.X.Value = v.X.Target = x;
                if (animate && !renderedIds.Contains(item.Id))
                {
                    var direction = i % 2 == 0 ? 1 : -1;
                    v.Lift.Value = -22; v.Angle.Value = direction * 2; v.Angle.Velocity = direction * 36;
                    loadImpulses.Add(((x + 75 - 14) / Math.Max(1, Width - 28), 180));
                }
            }
            if (v.Removing.HasValue)
            {
                v.Removing = null; v.Lift.Target = 0; v.PegAngle.Target = 0;
                v.Root.IsHitTestVisible = true; v.Root.IsEnabled = true; cards[item.Id] = v.Root;
            }
            if (v.Item != item) UpdateCard(v, item);
            v.X.Target = x;
            if (!animate) { v.X.Value = x; v.X.Velocity = 0; v.Lift.Value = v.Lift.Target = v.Lift.Velocity = 0; v.Angle.Value = v.Angle.Velocity = 0; v.HasAnchor = false; }
        }
        ropeMotion.SetLoads(visible.Select((_, i) => (start + i * 174 + 75 - 14) / Math.Max(1, Width - 28)), !animate);
        // One bounded impulse per actual membership change, never per metadata refresh.
        // Batch operations share the impulse budget instead of multiplying the bounce.
        var impulseScale = 1 / Math.Sqrt(Math.Max(1, loadImpulses.Count));
        foreach (var impulse in loadImpulses) ropeMotion.Impulse(impulse.Fraction, impulse.Speed * impulseScale);
        foreach (var v in visuals.Values.Where(v => !v.Removing.HasValue))
            v.Angle.Velocity += Math.Clamp(releasedAt.Sum(x =>
                (v.X.Value >= x ? 1 : -1) * 28 * Math.Max(0, 1 - Math.Abs(v.X.Value - x) / 400)), -32, 32);
        renderedIds = live;
    }

    private void UpdateCard(CardVisual v, ResourceItem item)
    {
        var imageChanged = v.Item.Target != item.Target || v.Item.UpdatedAt != item.UpdatedAt;
        v.Item = item;
        v.Title.Text = item.DisplayName;
        v.Title.Foreground = new SolidColorBrush(item.IsMissing ? Color.FromRgb(161, 73, 52) : Color.FromRgb(47, 56, 65));
        v.Missing.Visibility = item.IsMissing ? Visibility.Visible : Visibility.Collapsed;
        v.Root.ToolTip = item.Target + (item.IsMissing ? "\n路径暂时不可用；原引用已保留" : "\n双击打开 · 拖出使用 · Ctrl+单击多选");
        AutomationProperties.SetName(v.Root, item.DisplayName);
        AutomationProperties.SetHelpText(v.Root, item.Target + (item.IsMissing ? " · 路径不存在" : ""));
        v.Root.ContextMenu = CreateMenu(item);
        if (imageChanged)
        {
            v.Image.Source = null; v.Image.Width = v.Image.Height = double.NaN;
            v.Image.Margin = new Thickness(12); v.Image.Stretch = Stretch.Uniform;
            v.Fallback.Text = item.IsUrl ? "↗" : item.Type == "folder" ? "▰" : System.IO.Path.GetExtension(item.Target).Trim('.').ToUpperInvariant();
            v.Fallback.Visibility = Visibility.Visible;
            _ = LoadImageAsync(item, v.Image, v.Fallback);
        }
    }
}
