using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using NewAltTab.Native;
using NewAltTab.Switching;
using NewAltTab.Windows;
using Windows.Foundation;
using Windows.Graphics;
using WinRT;
using WinRT.Interop;

namespace NewAltTab.Overlay;

public sealed partial class SwitchOverlay : Window
{
    private sealed record Card(Grid Container, Border Outline, Border? Preview, Image Icon,
        WindowRef Window, double AspectRatio, TextBlock? Label);

    // 应用卡片的自适应尺寸：图标最大 64，数量多时整体等比缩小以始终铺满一行。
    private const double AppIconMax = 64;
    private const double AppIconMin = 24;
    private const double AppCardInset = 26;   // 卡片比图标大出来的部分（描边 + 留白）
    private const double AppCardGap = 8;      // 卡片间距
    private const double AppNameHeight = 26;  // 图标下方放应用名的固定行高（只在选中项显示文字）
    private const double AppNameGap = 2;      // 应用名与图标之间的间距
    private const double PanelHorizontal = 46; // Surface 左右内边距 + 边框
    private const double PanelVertical = 34;   // Surface 上下内边距 + 边框

    // 窗口缩略图：单张最大高度 240，按可用空间尽量取大，放不下再逐档缩小。
    private const double PreviewMax = 240;
    private const double PreviewMin = 90;
    private const double PreviewInset = 6;                  // 缩略图与卡片边框之间的留白
    private const double PreviewPad = PreviewInset * 2 + 4; // 卡片里缩略图以外的宽/高（留白 + 描边）
    private const double PreviewChrome = PreviewPad + 29;   // 再加上标题行

    // 面板不透明度（%）：100 = 不透明，越低越透，低于 100 时走亚克力。
    private int opacity = 100;
    private readonly AppPresentation presentation = new();
    private readonly List<Card> cards = [];
    private readonly List<(int Row, double Center)> previewPositions = [];
    private readonly Dictionary<nint, DwmThumbnails> thumbnails = [];
    private readonly SolidColorBrush transparent = new(Colors.Transparent);
    private readonly SolidColorBrush accent = new(ColorHelper.FromArgb(255, 0, 120, 212));
    private readonly SolidColorBrush selection = new(ColorHelper.FromArgb(28, 0, 120, 212));
    private readonly SolidColorBrush previewOutline = new(ColorHelper.FromArgb(144, 128, 128, 128));
    private readonly SolidColorBrush labelOnLight = new(ColorHelper.FromArgb(255, 32, 32, 32));
    private readonly SolidColorBrush labelOnDark = new(Colors.White);
    private readonly DispatcherTimer frameTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly AppWindow appWindow;
    private DesktopAcrylicController? acrylic;
    private SystemBackdropConfiguration? config;
    private readonly OverlappedPresenter presenter;
    private SwitchMode mode;
    private int selectedIndex;
    private int pressedIndex = -1;
    private PointerSelection pointer;
    private int renderFrames;
    private bool refreshQueued;
    private bool disposed;
    private double scale = 1;
    private double appCard = AppIconMax + AppCardInset;
    private double appIcon = AppIconMax;
    private Win32.Rect workArea;

    internal event Action? ForegroundActivated;
    internal event Action<int>? OptionSelected;
    internal event Action<int>? OptionClicked;
    internal nint Handle { get; }
    internal bool IsVisible { get; private set; }
    internal bool IsActive => Win32.GetForegroundWindow() == Handle;

    public SwitchOverlay()
    {
        InitializeComponent();
        Handle = WindowNative.GetWindowHandle(this);
        appWindow = AppWindow;
        presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        appWindow.SetPresenter(presenter);
        appWindow.IsShownInSwitchers = false;
        appWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        Win32.SetWindowLongPtr(Handle, -20, Win32.GetWindowLongPtr(Handle, -20) | 0x80);
        var disabled = 1;
        Win32.DwmSetWindowAttribute(Handle, 3, in disabled, sizeof(int));
        var round = 2;
        Win32.DwmSetWindowAttribute(Handle, 33, in round, sizeof(int));
        ApplyBackdrop();
        Scroller.ViewChanged += (_, _) => QueueThumbnails();
        Surface.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnPointerMoved), true);
        Surface.SizeChanged += (_, _) => QueueThumbnails();
        Surface.ActualThemeChanged += (_, _) =>
        {
            PaintSelection();
            ApplyBackdrop();
        };
        frameTimer.Tick += (_, _) => PresentFrame();
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
                ForegroundActivated?.Invoke();
        };
        Closed += (_, _) =>
        {
            disposed = true;
            frameTimer.Stop();
            ReleaseThumbnails();
        };
    }

    /// <summary>面板不透明度（%）：100 = 不透明，越低越透。</summary>
    internal int Opacity => opacity;

    internal void SetOpacity(int percent)
    {
        opacity = Math.Clamp(percent, 20, 100);
        ApplyBackdrop();
    }

    /// <summary>
    /// 按当前档位给面板上色：100% 用不透明纯色；更低档位交给亚克力，由 Tint 层控制染色浓度，
    /// 透过面板看到的是被模糊的背景。系统给不出亚克力时退回同档位的半透明纯色。
    /// </summary>
    private void ApplyBackdrop()
    {
        var dark = Surface.ActualTheme == ElementTheme.Dark;
        var tint = dark ? ColorHelper.FromArgb(255, 32, 32, 32) : ColorHelper.FromArgb(255, 249, 249, 249);
        var level = opacity / 100f;
        var controller = level < 1f ? EnsureAcrylic(dark) : null;

        if (controller is null)
        {
            Surface.Background = new SolidColorBrush(
                ColorHelper.FromArgb((byte)Math.Round(level * 255), tint.R, tint.G, tint.B));
            return;
        }
        controller.TintColor = tint;
        controller.TintOpacity = level;
        controller.LuminosityOpacity = level;
        Surface.Background = new SolidColorBrush(Colors.Transparent);
    }

    /// <summary>懒创建亚克力控制器；拿不到活动状态就返回 null，让调用方退回纯色。</summary>
    private DesktopAcrylicController? EnsureAcrylic(bool dark)
    {
        if (!DesktopAcrylicController.IsSupported())
            return null;

        if (acrylic is null)
        {
            // IsInputActive 必须显式给 true：面板是 NOACTIVATE 浮层，系统默认按「非活动窗口」
            // 处理亚克力，会直接退化成不透明纯色，这时 TintOpacity 调多少都看不出变化。
            config = new SystemBackdropConfiguration
            {
                IsInputActive = true,
                Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light
            };
            acrylic = new DesktopAcrylicController { Kind = DesktopAcrylicKind.Base };
            acrylic.SetSystemBackdropConfiguration(config);
            acrylic.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>());
        }
        else
        {
            config!.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        }
        return acrylic.State == SystemBackdropState.Active ? acrylic : null;
    }

    internal void WarmUp(WindowSnapshot snapshot)
    {
        foreach (var window in snapshot.Windows)
            presentation.Get(window);
        SetMonitor(snapshot.ForegroundHandle);
        var warmSnapshot = snapshot with { ForegroundWindow = null };
        if (SwitchSession.Start(SwitchMode.Apps, warmSnapshot, false) is not { } session)
            return;
        mode = SwitchMode.Apps;
        BuildCards(session);
        Position();
        Cloak(true);
        appWindow.Show(false);
        Surface.UpdateLayout();
        renderFrames = 0;
        frameTimer.Start();
    }

    internal void ShowSession(SwitchSession session, nint originalForeground)
    {
        Win32.GetCursorPos(out var position);
        pointer = new PointerSelection(position);
        mode = session.Mode;
        SetMonitor(originalForeground);
        BuildCards(session);
        Position();
        Cloak(true);
        IsVisible = true;
        renderFrames = 0;
        appWindow.Show();
        ApplyBackdrop();
        // Keep the normal Windows restore activation path used by the previous switcher.
        Win32.ShowWindow(Handle, 6);
        Win32.ShowWindow(Handle, 9);
        WindowActivation.Activate(Handle);
        UpdateSession(session);
        frameTimer.Start();
    }

    internal void UpdateSession(SwitchSession session, bool rebuild = false)
    {
        if (rebuild)
        {
            BuildCards(session);
            Position();
        }
        selectedIndex = session.SelectedIndex;
        PaintSelection();
        Surface.UpdateLayout();
        var card = cards[selectedIndex].Container;
        var point = card.TransformToVisual(Scroller).TransformPoint(new Point());
        var horizontal = mode == SwitchMode.Apps;
        var position = horizontal ? point.X : point.Y;
        var extent = horizontal ? card.ActualWidth : card.ActualHeight;
        var viewport = horizontal ? Scroller.ViewportWidth : Scroller.ViewportHeight;
        var offset = horizontal ? Scroller.HorizontalOffset : Scroller.VerticalOffset;
        if (position < 0)
            offset += position - 4;
        else if (position + extent > viewport)
            offset += position + extent - viewport + 4;
        Scroller.ChangeView(horizontal ? Math.Max(0, offset) : null,
            horizontal ? null : Math.Max(0, offset), null, true);
        QueueThumbnails();
    }

    internal void HideSession()
    {
        IsVisible = false;
        pressedIndex = -1;
        frameTimer.Stop();
        ReleaseThumbnails();
        appWindow.Hide();
        Cloak(false);
    }

    internal int? FindVerticalOption(int index, bool up) =>
        mode == SwitchMode.Windows ? PreviewNavigation.Find(previewPositions, index, up) : null;

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!IsVisible || !Win32.GetCursorPos(out var position) || !pointer.Moved(position))
            return;

        var point = e.GetCurrentPoint(null).Position;
        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(point, Surface))
        {
            var index = cards.FindIndex(card => card.Container == element);
            if (index < 0)
                continue;

            if (index != selectedIndex)
                OptionSelected?.Invoke(index);
            break;
        }
    }

    private void PresentFrame()
    {
        Surface.UpdateLayout();
        if (mode == SwitchMode.Windows)
            RefreshThumbnails();
        if (++renderFrames < 3)
            return;
        frameTimer.Stop();
        if (IsVisible)
            Cloak(false);
        else
        {
            appWindow.Hide();
            Cloak(false);
        }
    }

    private void Cloak(bool enabled)
    {
        int value = enabled ? 1 : 0;
        Win32.DwmSetWindowAttribute(Handle, 13, in value, sizeof(int));
    }

    private void BuildCards(SwitchSession session)
    {
        ReleaseThumbnails();
        cards.Clear();
        pressedIndex = -1;
        MeasureAppCards(session.Options.Count);
        Scroller.HorizontalScrollMode = mode == SwitchMode.Apps ? ScrollMode.Enabled : ScrollMode.Disabled;
        Scroller.VerticalScrollMode = mode == SwitchMode.Apps ? ScrollMode.Disabled : ScrollMode.Enabled;
        Panel deck = mode == SwitchMode.Apps
            ? new StackPanel { Orientation = Orientation.Horizontal, Spacing = AppCardGap }
            : new Canvas();
        Scroller.Content = deck;
        var badgeScale = appCard / (AppIconMax + AppCardInset);
        foreach (var option in session.Options)
        {
            var index = cards.Count;
            var window = option.Windows[0];
            var (name, source) = presentation.Get(window);
            var icon = new Image { Source = source, Width = mode == SwitchMode.Apps ? appIcon : 42,
                Height = mode == SwitchMode.Apps ? appIcon : 42 };
            var container = new Grid { Background = transparent };
            var outline = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10),
                Background = transparent, BorderBrush = transparent };
            container.Children.Add(outline);
            Border? preview = null;
            TextBlock? label = null;
            var aspect = 16.0 / 9;
            if (mode == SwitchMode.Apps)
            {
                container.Width = appCard;
                container.Height = appCard + AppNameHeight;
                container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(appCard) });
                container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(AppNameHeight) });
                var tile = new Grid();
                tile.Children.Add(icon);
                outline.Child = tile;
                if (option.Windows.Count > 1)
                {
                    var badge = 22 * badgeScale;
                    tile.Children.Add(new Border
                    {
                        Width = badge, Height = badge,
                        Background = accent, CornerRadius = new CornerRadius(badge / 2),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 2 * badgeScale, 2 * badgeScale, 0),
                        Child = new TextBlock
                        {
                            Text = option.Windows.Count.ToString(),
                            FontSize = Math.Max(9, 12 * badgeScale),
                            Foreground = new SolidColorBrush(Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    });
                }
                // 应用名只在选中项出现，位置在图标正下方的中线上；行高固定，切换时不跳动。
                // 宽度上限让长名字省略在面板内边距之内，而不是溢出面板外面。
                label = new TextBlock
                {
                    Text = name, FontSize = 15, MaxLines = 1,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = appCard + 40, Margin = new Thickness(0, AppNameGap, 0, 0),
                    Visibility = Visibility.Collapsed
                };
                Grid.SetRow(label, 1);
                container.Children.Add(label);
            }
            else
            {
                if (DwmThumbnails.TryRegister(Handle, window.Handle) is { } thumb)
                {
                    thumbnails.Add(window.Handle, thumb);
                    if (thumb.TryGetSize(out var size))
                        aspect = (double)size.X / size.Y;
                }
                container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(PreviewMax + PreviewPad) });
                container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(29) });
                outline.Padding = new Thickness(PreviewInset);
                preview = new Border { Background = transparent,
                    CornerRadius = new CornerRadius(7), Child = icon };
                outline.Child = preview;
                var title = new TextBlock { Text = window.Title, FontSize = 14, Margin = new Thickness(3, 5, 3, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
                Grid.SetRow(title, 1);
                container.Children.Add(title);
                ToolTipService.SetToolTip(container, window.Title);
            }
            container.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(container).Properties.IsLeftButtonPressed)
                    return;
                e.Handled = true;
                pressedIndex = index;
                container.CapturePointer(e.Pointer);
                OptionSelected?.Invoke(index);
            };
            container.PointerReleased += (_, e) =>
            {
                if (pressedIndex != index)
                    return;
                e.Handled = true;
                pressedIndex = -1;
                container.ReleasePointerCapture(e.Pointer);
                OptionClicked?.Invoke(index);
            };
            container.PointerCanceled += (_, _) => pressedIndex = -1;
            cards.Add(new Card(container, outline, preview, icon, window, aspect, label));
            deck.Children.Add(container);
        }
    }

    private void PaintSelection()
    {
        for (var i = 0; i < cards.Count; i++)
            PaintCard(i);
    }

    private void PaintCard(int index)
    {
        var card = cards[index];
        card.Outline.BorderBrush = index == selectedIndex ? accent :
            mode == SwitchMode.Windows ? previewOutline : transparent;
        card.Outline.Background = index == selectedIndex ? selection : transparent;
        if (card.Label is not { } label)
            return;
        label.Visibility = index == selectedIndex ? Visibility.Visible : Visibility.Collapsed;
        label.Foreground = Surface.ActualTheme == ElementTheme.Dark ? labelOnDark : labelOnLight;
    }

    /// <summary>
    /// 按当前分组数量决定应用卡片与图标尺寸：默认顶到 64，一行放不下时整体等比缩小，
    /// 缩到下限仍放不下才回退到横向滚动。
    /// </summary>
    private void MeasureAppCards(int count)
    {
        var maxWidth = Math.Max(60, workArea.Width / scale - 32);
        var card = AppIconMax + AppCardInset;
        if (count > 0)
        {
            // 面板宽度 = PanelHorizontal - AppCardGap + count * (card + AppCardGap)
            var fit = (maxWidth - (PanelHorizontal - AppCardGap)) / count - AppCardGap;
            card = Math.Min(card, fit);
        }
        appCard = Math.Floor(Math.Max(card, AppIconMin + AppCardInset));
        appIcon = appCard - AppCardInset;
    }

    private void SetMonitor(nint foreground)
    {
        var monitor = Win32.MonitorFromWindow(foreground, 0);
        if (monitor == 0)
        {
            Win32.GetCursorPos(out var point);
            monitor = Win32.MonitorFromPoint(point, 2);
        }
        var info = new Win32.MonitorInfo { Size = Marshal.SizeOf<Win32.MonitorInfo>() };
        Win32.GetMonitorInfo(monitor, ref info);
        workArea = info.Work;
        scale = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1;
    }

    /// <summary>
    /// 选出能塞进可用宽高的最大缩略图高度：从 <see cref="PreviewMax"/> 逐档下探，
    /// 第一个不产生纵向滚动的档位胜出；全部放不下时取下限并允许滚动。
    /// </summary>
    private double FitPreviewHeight(double innerWidth, double availableHeight)
    {
        for (var preview = PreviewMax; preview > PreviewMin; preview -= 4)
        {
            var rowWidth = 0.0;
            var rows = 1.0;
            var overflow = false;
            foreach (var card in cards)
            {
                var cardWidth = Math.Round(preview * card.AspectRatio) + PreviewPad;
                if (cardWidth > innerWidth)
                {
                    overflow = true;
                    break;
                }
                if (rowWidth > 0 && rowWidth + cardWidth > innerWidth)
                {
                    rows++;
                    rowWidth = 0;
                }
                rowWidth += cardWidth + AppCardGap;
            }
            if (!overflow && rows * (preview + PreviewChrome + AppCardGap) - AppCardGap <= availableHeight)
                return preview;
        }
        return PreviewMin;
    }

    private void Position()
    {
        previewPositions.Clear();
        var maxWidth = Math.Max(60, workArea.Width / scale - 32);
        double width, height;
        if (mode == SwitchMode.Apps)
        {
            width = Math.Min(maxWidth,
                PanelHorizontal - AppCardGap + cards.Count * (appCard + AppCardGap));
            height = Math.Min(workArea.Height / scale - 32, appCard + AppNameHeight + PanelVertical);
        }
        else
        {
            var innerWidth = maxWidth - PanelHorizontal;
            var availableHeight = Math.Max(PreviewMin + PreviewChrome, workArea.Height / scale - 32 - PanelVertical);
            var previewHeight = FitPreviewHeight(innerWidth, availableHeight);
            var sizes = new double[cards.Count];
            for (var i = 0; i < cards.Count; i++)
                sizes[i] = Math.Round(previewHeight * cards[i].AspectRatio) + PreviewPad;

            // 先按宽度折行，记录每行的起止与总宽，最后一行不能左对齐，要按最宽行居中。
            var rows = new List<(int Start, int Count, double Width)>();
            var rowWidth = 0.0;
            var rowStart = 0;
            for (var i = 0; i < cards.Count; i++)
            {
                if (rowWidth > 0 && rowWidth + sizes[i] > innerWidth)
                {
                    rows.Add((rowStart, i - rowStart, rowWidth - AppCardGap));
                    rowStart = i;
                    rowWidth = 0;
                }
                rowWidth += sizes[i] + AppCardGap;
            }
            if (cards.Count > 0)
                rows.Add((rowStart, cards.Count - rowStart, rowWidth - AppCardGap));

            var widestRow = rows.Count > 0 ? rows.Max(r => r.Width) : 0;
            for (var r = 0; r < rows.Count; r++)
            {
                var (start, count, rowTotal) = rows[r];
                var left = Math.Max(0, (widestRow - rowTotal) / 2);
                var top = r * (previewHeight + PreviewChrome + AppCardGap);
                for (var i = start; i < start + count; i++)
                {
                    var card = cards[i];
                    card.Container.Width = sizes[i];
                    card.Container.Height = previewHeight + PreviewChrome;
                    card.Container.RowDefinitions[0].Height = new GridLength(previewHeight + PreviewPad);
                    var glyph = Math.Clamp(Math.Round(previewHeight * 0.25), 42, 96);
                    card.Icon.Width = glyph;
                    card.Icon.Height = glyph;
                    Canvas.SetLeft(card.Container, left);
                    Canvas.SetTop(card.Container, top);
                    previewPositions.Add((r, left + sizes[i] / 2));
                    left += sizes[i] + AppCardGap;
                }
            }
            var canvas = (Canvas)Scroller.Content;
            canvas.Width = widestRow;
            canvas.Height = rows.Count * (previewHeight + PreviewChrome + AppCardGap) - AppCardGap;
            width = Math.Min(maxWidth, PanelHorizontal + widestRow);
            height = Math.Min(availableHeight + PanelVertical, canvas.Height + PanelVertical);
        }
        Surface.Width = width;
        Surface.Height = height;
        int pixelsWide = (int)Math.Ceiling(width * scale), pixelsHigh = (int)Math.Ceiling(height * scale);
        appWindow.MoveAndResize(new RectInt32(workArea.Left + (workArea.Width - pixelsWide) / 2,
            workArea.Top + (workArea.Height - pixelsHigh) / 2, pixelsWide, pixelsHigh));
    }

    private void QueueThumbnails()
    {
        if (disposed || refreshQueued || mode != SwitchMode.Windows)
            return;
        refreshQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            refreshQueued = false;
            if (IsVisible && mode == SwitchMode.Windows)
                RefreshThumbnails();
        });
    }

    private void RefreshThumbnails()
    {
        if (Surface.XamlRoot is not { } root)
            return;
        var scale = root.RasterizationScale;
        // XAML 以客户区左上角为原点，DWM 目标矩形以外窗左上角为原点。
        // 即使面板无标题栏、不可缩放，两者也可能有偏移。每次刷新读取一次，
        // 视口和所有卡片共用这个像素偏移，避免滚动裁切和缩略图位置不一致。
        var clientOrigin = new Win32.Point();
        var offset = Win32.GetWindowRect(Handle, out var window) && Win32.ClientToScreen(Handle, ref clientOrigin)
            ? new Win32.Point(clientOrigin.X - window.Left, clientOrigin.Y - window.Top)
            : default;
        var viewport = ThumbnailBounds(Scroller, scale, offset);
        foreach (var card in cards)
        {
            if (card.Preview is null)
                continue;
            var rect = ThumbnailBounds(card.Preview, scale, offset);
            var visible = rect.Right > viewport.Left && rect.Left < viewport.Right &&
                rect.Bottom > viewport.Top && rect.Top < viewport.Bottom;
            if (visible)
            {
                if (!thumbnails.TryGetValue(card.Window.Handle, out var thumb) &&
                    (thumb = DwmThumbnails.TryRegister(Handle, card.Window.Handle)) is not null)
                    thumbnails.Add(card.Window.Handle, thumb);
                if (thumb?.Draw(rect, viewport) == true)
                {
                    card.Icon.Visibility = Visibility.Collapsed;
                    continue;
                }
            }
            if (thumbnails.Remove(card.Window.Handle, out var hidden))
                hidden.Dispose();
            card.Icon.Visibility = Visibility.Visible;
        }
    }

    private Win32.Rect ThumbnailBounds(FrameworkElement element, double scale, Win32.Point offset)
    {
        // XAML 坐标先换算成物理像素，再加上已用像素表示的原点偏移。
        var rect = element.TransformToVisual(Surface).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return new Win32.Rect((int)Math.Round(rect.Left * scale) + offset.X,
            (int)Math.Round(rect.Top * scale) + offset.Y, (int)Math.Round(rect.Right * scale) + offset.X,
            (int)Math.Round(rect.Bottom * scale) + offset.Y);
    }

    private void ReleaseThumbnails()
    {
        foreach (var thumb in thumbnails.Values)
            thumb.Dispose();
        thumbnails.Clear();
    }
}
