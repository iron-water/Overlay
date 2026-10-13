using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace DesktopOverlay.Native;

public sealed partial class MainWindow : Window
{
    private const int ZoneRows = 4;
    private const int ZoneColumns = 6;
    private const int VkLeftButton = 0x01;
    private const double DockMargin = 12;

    private List<OverlaySection> _sections = [];
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _reloadTimer;
    private readonly Dictionary<string, ImageSource> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FrameworkElement> _zoneElements = [];
    private readonly List<FileSystemWatcher> _watchers = [];

    private OverlaySection? _activeSection;
    private OverlaySection? _hoveredSection;
    private bool _isRemoteSuspended;
    private bool _wasLeftButtonDown;
    private bool _ignoreClicksUntilRelease;
    private bool _topmostApplied;
    private DateTime _lastTopmostCheck = DateTime.MinValue;
    private bool _overlayShouldBeVisible;
    private int _visibilityPendingTicks;
    private bool _visibilityInitialized;
    private bool? _passthroughApplied;
    private readonly IntPtr _hwnd;

    public MainWindow()
    {
        InitializeComponent();

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ConfigureOverlayWindow();

        // The window stays transparent for its whole life and only the hover/dock cards are ever
        // painted. There is deliberately no HWND show/hide and no root collapse: both proved
        // unreliable (island repaint / flicker) and neither is needed when the idle window
        // paints nothing.

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _pollTimer.Tick += (_, _) => PollDesktopState();

        _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            ReloadSections();
        };

        Closed += (_, _) => DisposeWatchers();

        ReloadSections();
        _pollTimer.Start();
    }

    // WinUI 3 没有现成的 TransparentBackdrop 类型，但 SystemBackdrop 可扩展：
    // 挂一个全透明的合成画刷，DWM 就会直接透出桌面壁纸（与 Mica 同一机制，只是画刷透明）。
    private sealed class FullyTransparentBackdrop : SystemBackdrop
    {
        private Windows.UI.Composition.Compositor? _systemCompositor;

        protected override void OnTargetConnected(
            Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop connectedTarget,
            XamlRoot xamlRoot)
        {
            base.OnTargetConnected(connectedTarget, xamlRoot);

            // connectedTarget.SystemBackdrop 的类型是 Windows.UI.Composition.CompositionBrush
            // （系统合成器，不是 XAML 的 Microsoft.UI.Composition）。画刷由一个系统 compositor
            // 创建——拿到 compositor 的标准路径是 ICompositionSupportsSystemBackdropInterop。
            var brush = TryCreateTransparentBrush(connectedTarget);
            if (brush is not null)
            {
                connectedTarget.SystemBackdrop = brush;
            }
        }

        protected override void OnTargetDisconnected(
            Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop disconnectedTarget)
        {
            base.OnTargetDisconnected(disconnectedTarget);
            disconnectedTarget.SystemBackdrop = null;
            _systemCompositor = null;
        }

        private Windows.UI.Composition.CompositionBrush? TryCreateTransparentBrush(
            Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop target)
        {
            try
            {
                // OnTargetConnected runs on the UI thread, which already owns a DispatcherQueue,
                // so a system Compositor can be constructed directly. (Creating a separate
                // DispatcherQueueController is only needed on a thread that lacks one; doing it
                // here returned null and silently skipped assigning the transparent brush.)
                _systemCompositor ??= new Windows.UI.Composition.Compositor();
                var brush = _systemCompositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
                Log($"Transparent brush created: {brush is not null}");
                return brush;
            }
            catch (Exception ex)
            {
                Log($"Transparent brush FAILED: {ex.GetType().Name} {ex.Message}");
                return null;
            }
        }

        private static void Log(string message)
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(Path.GetTempPath(), "winui3-overlay-debug.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch { }
        }

        private static Windows.System.DispatcherQueueController? CreateSystemDispatcherQueue()
        {
            // Not used now that the compositor is created on the UI thread, which already
            // has a DispatcherQueue. Kept for reference.
            return null;
        }

        private static class NativeMethods
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct DispatcherQueueOptions
            {
                public int dwSize;
                public int threadType;
                public int apartmentType;
            }
        }
    }

    private void ConfigureOverlayWindow()
    {
        // 让 DWM 直接透视窗口背景（看到桌面壁纸），而不是窗口默认的黑色底。
        SystemBackdrop = new FullyTransparentBackdrop();

        // Belt-and-suspenders: extend the DWM glass frame across the whole client area so the
        // window body composits the desktop even if the SystemBackdrop path failed to attach
        // its transparent brush. With a fully transparent XAML root this shows the wallpaper.
        var margins = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        var hr = DwmExtendFrameIntoClientArea(_hwnd, ref margins);
        File.AppendAllText(
            Path.Combine(Path.GetTempPath(), "winui3-overlay-debug.log"),
            $"{DateTime.Now:HH:mm:ss.fff} DwmExtendFrame hr=0x{hr:X8}{Environment.NewLine}");

        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));

        if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }

        // The presenter is only used for chrome. Topmost / position / size are applied with plain
        // Win32 below, because:
        //   * OverlappedPresenter.IsAlwaysOnTop does not reliably set WS_EX_TOPMOST, and WinUI can
        //     overwrite the extended style right after Activate(), which left the overlay hidden
        //     behind every other window;
        //   * a single un-activating SetWindowPos does not survive WinUI's own window updates, so
        //     the topmost flag has to be re-asserted (see PollDesktopState).
        var exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        exStyle |= WsExToolWindow | WsExNoActivate;
        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(exStyle));

        var style = GetWindowLongPtr(_hwnd, GwlStyle).ToInt64();
        style &= ~(WsCaption | WsThickFrame | WsSysmenu);
        SetWindowLongPtr(_hwnd, GwlStyle, new IntPtr(style));

        // WinUI 3 has no AllowsTransparency: per-pixel alpha comes from DWM compositing the
        // DirectComposition tree, so the XAML root must stay transparent and WS_EX_LAYERED
        // must NOT be set.
        var bounds = DesktopEnvironmentMonitor.Capture().MonitorBounds;
        SetWindowPos(_hwnd, HwndTopmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            SwpNoActivate | SwpShowWindow);

        SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0,
            SwpNoActivate | SwpNoMove | SwpNoSize | SwpShowWindow | SwpFrameChanged);

        // Show without taking focus so the overlay never steals the foreground from the
        // desktop shell or another app.
        ShowWindow(_hwnd, SwShowNoActivate);
        ApplyTopmost();
    }

    // Re-assert WS_EX_TOPMOST without activating. Windows silently drops the topmost flag when a
    // window is shown, so this runs from both the constructor and the poll loop.
    private void ApplyTopmost()
    {
        var exStyle = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        if ((exStyle & WsExTopmost) == 0)
        {
            SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(exStyle | WsExTopmost));
        }

        SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0,
            SwpNoActivate | SwpNoMove | SwpNoSize | SwpNoZOrder);
    }

    private void ReloadSections()
    {
        _sections = OverlayDataLoader.LoadSections().ToList();
        _imageCache.Clear();
        HideDock();
        BuildZones();
        RefreshWatchers();
    }

    private void RefreshWatchers()
    {
        DisposeWatchers();

        foreach (var directory in OverlayDataLoader.GetWatchDirectories().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var watcher = new FileSystemWatcher(directory)
            {
                NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = !directory.Equals(@"C:\快捷方式", StringComparison.OrdinalIgnoreCase),
                EnableRaisingEvents = true
            };

            watcher.Changed += OnWatchedFilesChanged;
            watcher.Created += OnWatchedFilesChanged;
            watcher.Deleted += OnWatchedFilesChanged;
            watcher.Renamed += OnWatchedFilesChanged;
            _watchers.Add(watcher);
        }
    }

    private void DisposeWatchers()
    {
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= OnWatchedFilesChanged;
            watcher.Created -= OnWatchedFilesChanged;
            watcher.Deleted -= OnWatchedFilesChanged;
            watcher.Renamed -= OnWatchedFilesChanged;
            watcher.Dispose();
        }

        _watchers.Clear();
    }

    private void OnWatchedFilesChanged(object sender, FileSystemEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _reloadTimer.Stop();
            _reloadTimer.Start();
        });
    }

    private void BuildZones()
    {
        ZoneGrid.Children.Clear();
        ZoneGrid.RowDefinitions.Clear();
        ZoneGrid.ColumnDefinitions.Clear();
        _zoneElements.Clear();

        for (var r = 0; r < ZoneRows; r++)
        {
            ZoneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }

        for (var c = 0; c < ZoneColumns; c++)
        {
            ZoneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (var i = 0; i < _sections.Count; i++)
        {
            var zone = CreateZone(_sections[i]);
            Grid.SetRow(zone, i / ZoneColumns);
            Grid.SetColumn(zone, i % ZoneColumns);
            ZoneGrid.Children.Add(zone);
            _zoneElements.Add(zone);
        }
    }

    private FrameworkElement CreateZone(OverlaySection section)
    {
        var reveal = new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(24),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(14, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(34, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Tag = section
        };

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 10
        };

        stack.Children.Add(new Image
        {
            Width = 92,
            Height = 92,
            Stretch = Stretch.Uniform,
            Source = LoadFileImage(section.CategoryIconPath, 92)
        });

        var label = new Border
        {
            CornerRadius = new CornerRadius(999),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(52, 5, 10, 14)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6, 12, 6)
        };
        label.Child = new TextBlock
        {
            Text = section.Name,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 242, 246, 250)),
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        stack.Children.Add(label);
        reveal.Child = stack;
        return reveal;
    }

    private void PollDesktopState()
    {
        var isLeftButtonDown = IsLeftButtonDown();

        if (RemoteSessionMonitor.IsRemoteSessionActive())
        {
            SuspendForRemoteSession();
            _wasLeftButtonDown = isLeftButtonDown;
            return;
        }

        _isRemoteSuspended = false;

        var state = DesktopEnvironmentMonitor.Capture();

        // Same gate as the WPF build: only the foreground decides whether the desktop is the
        // active surface. The cursor-hit test would stay true when the overlay itself is under
        // the pointer, and also returns true for other desktop-like windows that are not the
        // actual desktop (e.g. an explorer folder window), which made the overlay flicker and
        // steal clicks.
        var onDesktop = state.IsDesktopLikeForeground;

        if (!_visibilityInitialized)
        {
            // First poll is authoritative: the window may already be visible because the host
            // activated it, so sync it with the decision instead of waiting for a transition.
            _visibilityInitialized = true;
            _overlayShouldBeVisible = onDesktop;

            if (onDesktop)
            {
                EnsureBounds(state.MonitorBounds);
                ShowOverlay();
            }
            else
            {
                HideOverlay();
            }
        }
        // Debounce: shell windows flicker around the desktop, so only commit a change after it
        // stays stable for a few polls (~100 ms).
        else if (onDesktop == _overlayShouldBeVisible)
        {
            _visibilityPendingTicks = 0;
        }
        else if (++_visibilityPendingTicks >= 3)
        {
            _visibilityPendingTicks = 0;
            _overlayShouldBeVisible = onDesktop;

            if (onDesktop)
            {
                EnsureBounds(state.MonitorBounds);
                ShowOverlay();
            }
            else
            {
                HideOverlay();
            }
        }

        if (!_overlayShouldBeVisible)
        {
            _wasLeftButtonDown = isLeftButtonDown;
            return;
        }

        EnsureBounds(state.MonitorBounds);
        ShowOverlay();

        // Re-assert every poll: Windows/WinUI drop WS_EX_TOPMOST eagerly, and losing it means the
        // overlay silently ends up behind other windows (i.e. invisible to the user).
        if (!_topmostApplied || (DateTime.UtcNow - _lastTopmostCheck).TotalMilliseconds >= 500)
        {
            _lastTopmostCheck = DateTime.UtcNow;
            _topmostApplied = true;
            ApplyTopmost();
        }

        var relativePoint = PhysicalToLogical(state.Cursor.X, state.Cursor.Y);
        _hoveredSection = GetSectionAt(relativePoint);
        RefreshZoneRevealStates();

        if (_ignoreClicksUntilRelease)
        {
            if (!isLeftButtonDown)
            {
                _ignoreClicksUntilRelease = false;
            }

            _wasLeftButtonDown = isLeftButtonDown;
            return;
        }

        if (isLeftButtonDown && !_wasLeftButtonDown)
        {
            HandleClick(relativePoint);
        }

        _wasLeftButtonDown = isLeftButtonDown;
    }

    private void EnsureBounds(DesktopEnvironmentMonitor.DesktopRect bounds)
    {
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));
        var pos = appWindow.Position;
        var size = appWindow.Size;

        if (Math.Abs(pos.X - bounds.Left) < 2 &&
            Math.Abs(pos.Y - bounds.Top) < 2 &&
            Math.Abs(size.Width - bounds.Width) < 2 &&
            Math.Abs(size.Height - bounds.Height) < 2)
        {
            return;
        }

        appWindow.MoveAndResize(new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
    }

    private Point PhysicalToLogical(int x, int y)
    {
        var scale = GetDpiScale();
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd));
        return new Point(
            (x - appWindow.Position.X) / scale,
            (y - appWindow.Position.Y) / scale);
    }

    private double GetDpiScale() => Math.Max(1.0, GetDpiForWindow(_hwnd) / 96.0);

    private void ShowOverlay()
    {
        SetMousePassthrough(_activeSection is null);

        // Mirror the WPF build: actually show/hide the HWND instead of keeping a transparent
        // window on screen forever. An always-on-screen topmost window still receives frames and
        // can appear opaque black on some desktop states; a hidden HWND is guaranteed out of the
        // way of both eyes and clicks.
        if (!IsWindowVisible(_hwnd))
        {
            ShowWindow(_hwnd, SwShowNoActivate);
            ApplyTopmost();
            _topmostApplied = true;
            _ignoreClicksUntilRelease = true;
        }
    }

    private void HideOverlay()
    {
        if (IsWindowVisible(_hwnd))
        {
            ShowWindow(_hwnd, SwHide);
        }

        HideDock();
        _hoveredSection = null;
        RefreshZoneRevealStates();
    }

    private void SuspendForRemoteSession()
    {
        if (_isRemoteSuspended)
        {
            return;
        }

        _isRemoteSuspended = true;
        HideOverlay();
    }

    private OverlaySection? GetSectionAt(Point point)
    {
        if (ZoneGrid.ActualWidth <= 0 || ZoneGrid.ActualHeight <= 0)
        {
            return null;
        }

        if (point.X < 0 || point.Y < 0 || point.X > ZoneGrid.ActualWidth || point.Y > ZoneGrid.ActualHeight)
        {
            return null;
        }

        var cellWidth = ZoneGrid.ActualWidth / ZoneColumns;
        var cellHeight = ZoneGrid.ActualHeight / ZoneRows;
        if (cellWidth <= 0 || cellHeight <= 0)
        {
            return null;
        }

        var column = Math.Clamp((int)(point.X / cellWidth), 0, ZoneColumns - 1);
        var row = Math.Clamp((int)(point.Y / cellHeight), 0, ZoneRows - 1);
        var index = row * ZoneColumns + column;

        return index >= 0 && index < _sections.Count ? _sections[index] : null;
    }

    private void RefreshZoneRevealStates()
    {
        foreach (var element in _zoneElements)
        {
            if (element is not Border reveal || reveal.Tag is not OverlaySection section)
            {
                continue;
            }

            var shouldShow = false;
            if (section.Populated)
            {
                shouldShow = _activeSection?.Id == section.Id;
                if (!shouldShow && _activeSection is null)
                {
                    shouldShow = _hoveredSection?.Id == section.Id;
                }
            }

            reveal.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void HandleClick(Point point)
    {
        var state = DesktopEnvironmentMonitor.Capture();
        if (!state.IsDesktopLikeForeground)
        {
            HideDock();
            return;
        }

        if (_activeSection is not null)
        {
            var hit = TryGetShortcutAt(point);
            if (hit is not null)
            {
                LaunchShortcut(hit);
                return;
            }

            if (IsPointInsideDock(point))
            {
                return;
            }
        }

        if (_hoveredSection?.Populated == true)
        {
            ToggleDock(_hoveredSection, point);
            return;
        }

        HideDock();
    }

    private OverlayShortcut? TryGetShortcutAt(Point point)
    {
        var hits = VisualTreeHelper.FindElementsInHostCoordinates(point, RootGrid);
        foreach (var hit in hits)
        {
            if (hit is FrameworkElement { Tag: OverlayShortcut shortcut })
            {
                return shortcut;
            }
        }

        return null;
    }

    private void ToggleDock(OverlaySection section, Point clickPoint)
    {
        if (_activeSection?.Id == section.Id)
        {
            HideDock();
            return;
        }

        _activeSection = section;
        PopulateDock(section);
        DockPanel.Visibility = Visibility.Visible;
        SetMousePassthrough(false);
        DockLayer.UpdateLayout();
        PositionDock(clickPoint);
        RefreshZoneRevealStates();
    }

    private void PopulateDock(OverlaySection section)
    {
        DockTitle.Text = section.Name;
        DockSubtitle.Text = section.Items.Count > 0
            ? $"{section.Items.Count} 个快捷方式"
            : "当前区域还没有配置内容";
        DockIcon.Source = LoadFileImage(section.CategoryIconPath, 44);

        foreach (var item in section.Items)
        {
            item.IconImage = LoadShortcutImage(item, 36);
        }

        ShortcutRepeater.ItemsSource = section.Items;
    }

    private void PositionDock(Point anchorPoint)
    {
        DockPanel.Measure(new Size(
            Math.Min(520, Math.Max(280, RootGrid.ActualWidth - DockMargin * 2)),
            double.PositiveInfinity));
        var desired = DockPanel.DesiredSize;
        var maxWidth = Math.Min(520, Math.Max(280, RootGrid.ActualWidth - DockMargin * 2));
        DockPanel.Width = maxWidth;

        var spaceBelow = RootGrid.ActualHeight - anchorPoint.Y - DockMargin;
        var spaceAbove = anchorPoint.Y - DockMargin;
        var availableHeight = Math.Max(spaceBelow, spaceAbove);
        var dockHeight = Math.Min(520, Math.Max(180, availableHeight));
        DockPanel.MaxHeight = dockHeight;
        DockScrollViewer.MaxHeight = Math.Max(110, dockHeight - 94);
        DockLayer.UpdateLayout();

        desired = DockPanel.RenderSize;

        var left = Math.Clamp(
            anchorPoint.X - desired.Width / 2,
            DockMargin,
            Math.Max(DockMargin, RootGrid.ActualWidth - desired.Width - DockMargin));

        double top;
        if (spaceBelow >= Math.Min(desired.Height, dockHeight) || spaceBelow >= spaceAbove)
        {
            top = Math.Min(anchorPoint.Y + DockMargin, RootGrid.ActualHeight - desired.Height - DockMargin);
        }
        else
        {
            top = Math.Max(DockMargin, anchorPoint.Y - desired.Height - DockMargin);
        }

        Canvas.SetLeft(DockPanel, left);
        Canvas.SetTop(DockPanel, top);
    }

    private void HideDock()
    {
        _activeSection = null;
        DockPanel.Visibility = Visibility.Collapsed;
        SetMousePassthrough(true);
        RefreshZoneRevealStates();
    }

    private bool IsPointInsideDock(Point point)
    {
        var dockLeft = Canvas.GetLeft(DockPanel);
        var dockTop = Canvas.GetTop(DockPanel);
        if (double.IsNaN(dockLeft) || double.IsNaN(dockTop))
        {
            return false;
        }

        return point.X >= dockLeft &&
               point.X <= dockLeft + DockPanel.ActualWidth &&
               point.Y >= dockTop &&
               point.Y <= dockTop + DockPanel.ActualHeight;
    }

    private void LaunchShortcut(OverlayShortcut item) => LaunchShortcutByPath(item.Path);

    private void LaunchShortcutByPath(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        HideDock();
        Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_hwnd)).Hide();
        _ignoreClicksUntilRelease = true;

        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }

    private ImageSource? LoadShortcutImage(OverlayShortcut item, int decodePixel)
    {
        var iconPath = item.IconPath;
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            var image = LoadFileImage(iconPath, decodePixel);
            if (image != null)
            {
                return image;
            }
        }

        return LoadShellIcon(item.Path, decodePixel);
    }

    private ImageSource? LoadFileImage(string? path, int decodePixel)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var cacheKey = $"{path}|{decodePixel}";
        if (_imageCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        try
        {
            var image = new BitmapImage(new Uri(path));
            _imageCache[cacheKey] = image;
            return image;
        }
        catch
        {
            return null;
        }
    }

    private ImageSource? LoadShellIcon(string path, int size)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var cacheKey = $"shell:{path}|{size}";
        if (_imageCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var hIcon = ExtractAssociatedIcon(IntPtr.Zero, path, out _);
        if (hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var source = IconToImageSource(hIcon, size);
            _imageCache[cacheKey] = source;
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static ImageSource IconToImageSource(IntPtr hIcon, int size)
    {
        using var bitmap = System.Drawing.Bitmap.FromHicon(hIcon);
        using var resized = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(resized))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(bitmap, 0, 0, size, size);
        }

        using var stream = new MemoryStream();
        resized.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;

        var image = new BitmapImage();
        image.SetSource(stream.AsRandomAccessStream());
        return image;
    }

    private static bool IsLeftButtonDown()
    {
        return (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0;
    }

    // WinUI renders the XAML tree inside a child "island" window that does not carry
    // WS_EX_TRANSPARENT, so WindowFromPoint can return our own window while the overlay is shown.
    // Treating every window of this process as neutral keeps the decision stable instead of
    // oscillating between show and hide.
    private static bool IsOwnProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(hwnd, out var processId);
        return processId == (uint)Environment.ProcessId;
    }

    private void SetMousePassthrough(bool enabled)
    {
        if (_passthroughApplied == enabled)
        {
            return;
        }

        _passthroughApplied = enabled;

        var ex = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        if (enabled)
        {
            ex |= WsExTransparent;
        }
        else
        {
            ex &= ~WsExTransparent;
        }

        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(ex));

        // No SWP_FRAMECHANGED here: on a non-layered WinUI window it forces a frame
        // recalculation, and doing that on every poll made the desktop flicker. WS_EX_TRANSPARENT
        // takes effect on the next hit test without it. Only apply on an actual state change.
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoActivate | SwpNoMove | SwpNoSize | SwpNoZOrder);
    }

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsSysmenu = 0x00080000L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const long WsExTopmost = 0x00000008L;
    private const long WsExTransparent = 0x00000020L;
    private const uint SwpNoActivate = 0x0010, SwpNoMove = 0x0002, SwpNoSize = 0x0001,
        SwpNoZOrder = 0x0004, SwpFrameChanged = 0x0020, SwpShowWindow = 0x0040;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;
    private static readonly IntPtr HwndTopmost = new(-1);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr ExtractAssociatedIcon(IntPtr hInst, string pszIconPath, out ushort piIcon);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);
}


