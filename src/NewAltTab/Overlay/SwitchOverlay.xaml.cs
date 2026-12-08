using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NewAltTab.Native;
using NewAltTab.Switching;
using NewAltTab.Windows;
using Point = System.Windows.Point;

namespace NewAltTab.Overlay;

internal partial class SwitchOverlay : Window
{
    private sealed record Card(Border Frame, Border Outline, Border? Preview, Image Icon, WindowRef Window,
        double AspectRatio);

    private readonly AppPresentation presentation = new();
    private readonly List<Card> cards = [];
    private readonly Dictionary<nint, DwmThumbnails> thumbnails = [];
    private nint hwnd;
    private nint monitor;
    private SwitchMode mode;
    private Brush text = Brushes.Black;
    private Brush accent = Brushes.DodgerBlue;
    private Brush selected = Brushes.LightBlue;
    private Brush hoverBackground = Brushes.LightBlue;
    private Brush hoverBorder = Brushes.Gray;
    private Brush previewBackground = Brushes.LightGray;
    private bool refreshQueued;
    private bool awaitingFrame;
    private int selectedIndex = -1;

    internal event Action<int>? OptionClicked;
    internal event Action<int>? OptionPressed;

    internal SwitchOverlay()
    {
        InitializeComponent();
        Scroller.ScrollChanged += (_, _) => QueueThumbnails();
        DpiChanged += (_, _) => QueueThumbnails();
        Closed += (_, _) => { StopFrameWait(); ReleaseThumbnails(); };

        hwnd = new WindowInteropHelper(this).EnsureHandle();
        var style = Win32.GetWindowLongPtr(hwnd, -20);
        Win32.SetWindowLongPtr(hwnd, -20, style | 0x80);
        var round = 2;
        Win32.DwmSetWindowAttribute(hwnd, 33, in round, sizeof(int));
        const int DwmTransitionsForcedDisabled = 3;
        var disableTransitions = 1;
        Win32.DwmSetWindowAttribute(hwnd, DwmTransitionsForcedDisabled, in disableTransitions, sizeof(int));
    }

    internal void WarmUp(WindowSnapshot snapshot)
    {
        foreach (var window in snapshot.Windows)
            presentation.Get(window);

        monitor = Win32.MonitorFromWindow(snapshot.ForegroundHandle, 1);
        ApplyTheme();
        foreach (var warmMode in new[] { SwitchMode.Apps, SwitchMode.Windows })
        {
            var warmSnapshot = warmMode == SwitchMode.Apps
                ? snapshot with { ForegroundWindow = null }
                : snapshot with { ForegroundWindow = snapshot.ForegroundWindow ??
                    System.Linq.Enumerable.FirstOrDefault(snapshot.Windows) };
            if (SwitchSession.Start(warmMode, warmSnapshot, false) is not { } session)
                continue;

            mode = warmMode;
            BuildCards(session);
            Position();
            UpdateCardVisual(session.SelectedIndex, session.SelectedIndex);
            var size = new Size(Width, Height);
            Surface.Measure(size);
            Surface.Arrange(new Rect(size));
            var frame = new RenderTargetBitmap((int)Math.Ceiling(Width), (int)Math.Ceiling(Height),
                96, 96, PixelFormats.Pbgra32);
            frame.Render(Surface);
        }
        cards.Clear();
        Scroller.Content = null;
    }

    internal void ShowSession(SwitchSession session, nint originalForeground)
    {
        mode = session.Mode;
        monitor = Win32.MonitorFromWindow(originalForeground, 0);
        if (monitor == 0)
        {
            Win32.GetCursorPos(out var cursor);
            monitor = Win32.MonitorFromPoint(cursor, 2);
        }

        ApplyTheme();
        BuildCards(session);
        Position();
        SetCloaked(true);
        WindowState = WindowState.Minimized;
        Show();
        WindowState = WindowState.Normal;
        Position();
        UpdateSession(session);
        awaitingFrame = true;
        CompositionTarget.Rendering += OnFirstRender;
    }

    private void OnFirstRender(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnFirstRender;
        CompositionTarget.Rendering += RevealFrame;
    }

    private void RevealFrame(object? sender, EventArgs e)
    {
        StopFrameWait();
        SetCloaked(false);
    }

    private void StopFrameWait()
    {
        if (!awaitingFrame)
            return;
        awaitingFrame = false;
        CompositionTarget.Rendering -= OnFirstRender;
        CompositionTarget.Rendering -= RevealFrame;
    }

    private void SetCloaked(bool cloaked)
    {
        const int DwmCloak = 13;
        int value = cloaked ? 1 : 0;
        Win32.DwmSetWindowAttribute(hwnd, DwmCloak, in value, sizeof(int));
    }

    internal void UpdateSession(SwitchSession session, bool rebuild = false)
    {
        if (rebuild)
        {
            BuildCards(session);
            Position();
        }
        for (var index = 0; index < cards.Count; index++)
            UpdateCardVisual(index, session.SelectedIndex);

        var card = cards[session.SelectedIndex];
        UpdateLayout();
        EnsureVisible(card.Frame);
        QueueThumbnails();
    }

    internal void HideSession()
    {
        StopFrameWait();
        ReleaseThumbnails();
        Hide();
        SetCloaked(false);
    }

    private void ApplyTheme()
    {
        var dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;
        var highContrast = SystemParameters.HighContrast;
        Surface.Background = highContrast ? SystemColors.WindowBrush : dark ? Brush(0x20252e) : Brush(0xf2f5f9);
        Surface.BorderBrush = highContrast ? SystemColors.WindowTextBrush : dark ? Brush(0x414955) : Brush(0xd6dde6);
        Background = Surface.Background;
        text = highContrast ? SystemColors.WindowTextBrush : dark ? Brush(0xf1f5fb) : Brush(0x192434);
        accent = highContrast ? SystemColors.HighlightBrush : dark ? Brush(0x72b8ff) : Brush(0x0078d4);
        selected = highContrast ? SystemColors.WindowBrush : dark ? Brush(0x283e55) : Brush(0xe0edfb);
        hoverBackground = highContrast ? SystemColors.HighlightBrush : dark ? Brush(0x30465f) : Brush(0xe7f2ff);
        hoverBorder = highContrast ? SystemColors.HighlightTextBrush : dark ? Brush(0x8cc4ff) : Brush(0x9ecbf7);
        previewBackground = highContrast ? SystemColors.ControlBrush : dark ? Brush(0x171b22) : Brush(0xe6ebf1);
    }

    private void BuildCards(SwitchSession session)
    {
        ReleaseThumbnails();
        cards.Clear();
        selectedIndex = -1;
        var appMode = mode == SwitchMode.Apps;
        Scroller.HorizontalScrollBarVisibility = appMode ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        Scroller.VerticalScrollBarVisibility = appMode ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
        Panel deck = appMode ? new StackPanel { Orientation = Orientation.Horizontal } : new WrapPanel();
        Scroller.Content = deck;
        foreach (var option in session.Options)
        {
            var optionIndex = cards.Count;
            var window = option.Windows[0];
            var (_, image) = presentation.Get(window);
            var icon = new Image { Source = image, Width = appMode ? 45 : 42, Height = appMode ? 45 : 42 };
            var frame = new Border { Margin = new Thickness(4), Padding = new Thickness(5),
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(11),
                Background = Brushes.Transparent };
            frame.PreviewMouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                frame.CaptureMouse();
                OptionPressed?.Invoke(optionIndex);
            };
            frame.PreviewMouseLeftButtonUp += (_, args) =>
            {
                if (!frame.IsMouseCaptured)
                    return;
                args.Handled = true;
                frame.ReleaseMouseCapture();
                OptionClicked?.Invoke(optionIndex);
            };
            frame.MouseEnter += (_, _) => UpdateCardVisual(optionIndex, selectedIndex);
            frame.MouseLeave += (_, _) => UpdateCardVisual(optionIndex, selectedIndex);
            Border? preview = null;
            var outline = frame;
            var aspect = 16.0 / 9;

            if (appMode)
            {
                icon.Width = 45;
                icon.Height = 45;
                frame.Width = 76;
                frame.Height = 76;
                var tile = new Grid();
                tile.Children.Add(icon);
                if (option.Windows.Count > 1)
                {
                    var badge = new Border
                    {
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, -2, -2, 0), Padding = new Thickness(5, 1, 5, 1),
                        MinWidth = 20, CornerRadius = new CornerRadius(10),
                        Background = Brush(0x006cc3), BorderBrush = Surface.Background, BorderThickness = new Thickness(1),
                        Child = new TextBlock { Text = option.Windows.Count.ToString(), Foreground = Brushes.White,
                            TextAlignment = TextAlignment.Center, FontSize = 12, FontWeight = FontWeights.SemiBold }
                    };
                    tile.Children.Add(badge);
                }
                frame.Child = tile;
            }
            else
            {
                frame.Padding = new Thickness(0);
                frame.BorderThickness = new Thickness(0);
                using var thumbnail = DwmThumbnails.TryRegister(hwnd, window.Handle);
                if (thumbnail is not null && thumbnail.TryGetSize(out var size))
                    aspect = (double)size.X / size.Y;
                var content = new Grid();
                content.RowDefinitions.Add(new RowDefinition());
                content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(29) });
                preview = new Border { Background = previewBackground, CornerRadius = new CornerRadius(5), Child = icon };
                outline = new Border { BorderThickness = new Thickness(2), Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(9), Child = preview };
                content.Children.Add(outline);
                var title = new TextBlock { Text = window.Title, Foreground = text, TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(3, 6, 3, 1) };
                Grid.SetRow(title, 1);
                content.Children.Add(title);
                frame.Child = content;
                ToolTipService.SetToolTip(frame, window.Title);
            }

            cards.Add(new Card(frame, outline, preview, icon, window, aspect));
            deck.Children.Add(frame);
        }
    }

    private void UpdateCardVisual(int index, int currentSelection)
    {
        if (index < 0 || index >= cards.Count)
            return;

        selectedIndex = currentSelection;
        var card = cards[index];
        var isSelected = index == currentSelection;
        var isHovered = card.Frame.IsMouseOver;
        card.Frame.Background = isHovered && !isSelected ? hoverBackground : Brushes.Transparent;
        card.Outline.Background = isSelected ? selected : isHovered ? hoverBackground : Brushes.Transparent;
        card.Outline.BorderBrush = isSelected ? accent : isHovered ? hoverBorder : Brushes.Transparent;
    }

    private void Position()
    {
        var info = new Win32.MonitorInfo { Size = Marshal.SizeOf<Win32.MonitorInfo>() };
        Win32.GetMonitorInfo(monitor, ref info);
        var scale = Win32.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        var maxWidth = Math.Max(1, info.Work.Width / scale - 32);
        var maxHeight = Math.Max(1, info.Work.Height / scale - 32);
        var appMode = mode == SwitchMode.Apps;
        if (appMode)
        {
            var card = cards[0].Frame;
            Width = Math.Min(maxWidth, Surface.Padding.Left + Surface.Padding.Right + 2 +
                cards.Count * (card.Width + card.Margin.Left + card.Margin.Right));
            Height = Math.Min(maxHeight, Surface.Padding.Top + Surface.Padding.Bottom + 2 +
                card.Height + card.Margin.Top + card.Margin.Bottom);
        }
        else
        {
            var available = Math.Max(19, Math.Floor(maxWidth - 38));
            var previewHeight = 170.0;
            foreach (var card in cards)
                previewHeight = Math.Min(previewHeight, (available - 18) / card.AspectRatio);
            previewHeight = Math.Max(1, Math.Floor(previewHeight));
            var rows = 1;
            var rowWidth = 0.0;
            var widestRow = 0.0;
            foreach (var card in cards)
            {
                card.Frame.Width = Math.Min(available - 8, Math.Round(previewHeight * card.AspectRatio) + 4);
                card.Frame.Height = previewHeight + 33;
                var span = card.Frame.Width + 8;
                if (rowWidth + span > available)
                {
                    rows++;
                    rowWidth = 0;
                }
                rowWidth += span;
                widestRow = Math.Max(widestRow, rowWidth);
            }
            Width = Math.Min(maxWidth, widestRow + 40);
            Height = Math.Min(maxHeight, 34 + rows * (previewHeight + 41));
        }
        var width = (int)Math.Round(Width * scale);
        var height = (int)Math.Round(Height * scale);
        Win32.SetWindowPos(hwnd, 0, info.Work.Left + (info.Work.Width - width) / 2,
            info.Work.Top + (info.Work.Height - height) / 2, width, height, 0x14);
    }

    private void EnsureVisible(Border frame)
    {
        var location = frame.TranslatePoint(new Point(0, 0), Scroller);
        if (mode == SwitchMode.Apps)
        {
            if (location.X < 0)
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + location.X - 4);
            else if (location.X + frame.ActualWidth > Scroller.ViewportWidth)
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + location.X + frame.ActualWidth - Scroller.ViewportWidth + 4);
        }
        else if (location.Y < 0)
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + location.Y - 4);
        else if (location.Y + frame.ActualHeight > Scroller.ViewportHeight)
            Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + location.Y + frame.ActualHeight - Scroller.ViewportHeight + 4);
    }

    private void QueueThumbnails()
    {
        if (refreshQueued || mode != SwitchMode.Windows)
            return;
        refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            refreshQueued = false;
            if (IsVisible && mode == SwitchMode.Windows)
                RefreshThumbnails();
        }));
    }

    private void RefreshThumbnails()
    {
        var client = new Win32.Point();
        Win32.ClientToScreen(hwnd, ref client);
        var viewport = ClientBounds(Scroller, client);
        foreach (var card in cards)
        {
            var rect = ClientBounds(card.Preview!, client);
            var window = card.Window.Handle;
            if (rect.Width > 0 && rect.Height > 0 && rect.Right > viewport.Left && rect.Left < viewport.Right &&
                rect.Bottom > viewport.Top && rect.Top < viewport.Bottom)
            {
                if (!thumbnails.TryGetValue(window, out var thumbnail) &&
                    (thumbnail = DwmThumbnails.TryRegister(hwnd, window)) is not null)
                    thumbnails.Add(window, thumbnail);
                if (thumbnail?.Draw(rect, viewport) == true)
                {
                    card.Icon.Visibility = Visibility.Hidden;
                    continue;
                }
            }

            if (thumbnails.Remove(window, out var unused))
                unused.Dispose();
            card.Icon.Visibility = Visibility.Visible;
        }
    }

    private static Win32.Rect ClientBounds(FrameworkElement element, Win32.Point client)
    {
        var start = element.PointToScreen(new Point(0, 0));
        var end = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new Win32.Rect((int)start.X - client.X, (int)start.Y - client.Y,
            (int)end.X - client.X, (int)end.Y - client.Y);
    }

    private void ReleaseThumbnails()
    {
        foreach (var thumbnail in thumbnails.Values)
            thumbnail.Dispose();
        thumbnails.Clear();
    }

    private static SolidColorBrush Brush(uint rgb) => new(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
}
