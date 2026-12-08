using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using T3Quota.Core;

namespace T3Quota.App;

internal partial class FlyoutWindow : Window
{
    private readonly QuotaViewModel _model;
    private readonly ThemeManager _themeManager;
    private readonly Action _openSettings;
    private readonly Action _quit;
    private readonly Action? _checkForUpdates;
    private readonly bool _dismissOnDeactivate;

    private NativeMethods.POINT? _lastAnchor;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _isOptionsMenuOpen;
    private readonly DispatcherTimer _foregroundWatch;

    public FlyoutWindow(
        QuotaViewModel model,
        ThemeManager themeManager,
        Action openSettings,
        Action quit,
        bool dismissOnDeactivate = true,
        Action? checkForUpdates = null)
    {
        InitializeComponent();
        _model = model;
        _themeManager = themeManager;
        _openSettings = openSettings;
        _quit = quit;
        _checkForUpdates = checkForUpdates;
        _dismissOnDeactivate = dismissOnDeactivate;
        DataContext = _model;

        SourceInitialized += (_, _) => _themeManager.ApplyToWindow(this);
        SizeChanged += OnFlyoutSizeChanged;
        Deactivated += OnFlyoutDeactivated;
        Closed += (_, _) =>
        {
            _foregroundWatch.Stop();
            _model.StatusUpdated -= RedrawHeaderGauge;
            _model.StatusUpdated -= SyncViewModeButtons;
            _themeManager.ThemeChanged -= RedrawHeaderGauge;
        };
        // Deactivated doesn't always fire (e.g. when another app takes focus while the
        // tray owns it), so also watch which window is in front while the flyout is up.
        _foregroundWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _foregroundWatch.Tick += (_, _) => DismissIfAnotherAppIsInFront();
        IsVisibleChanged += OnFlyoutVisibleChanged;
        OptionsMenu.Opened += (_, _) => _isOptionsMenuOpen = true;
        OptionsMenu.Closed += (_, _) => _isOptionsMenuOpen = false;
        _model.StatusUpdated += RedrawHeaderGauge;
        _model.StatusUpdated += SyncViewModeButtons;
        _themeManager.ThemeChanged += RedrawHeaderGauge;

        RedrawHeaderGauge();
        SyncViewModeButtons();
    }

    /// <summary>Checks the segment for the current view. Set from code because a click toggles a ToggleButton
    /// itself, and pressing the selected segment must leave it selected.</summary>
    private void SyncViewModeButtons()
    {
        CardsViewButton.IsChecked = _model.IsCards;
        DashboardViewButton.IsChecked = _model.IsDashboard;
        CompactViewButton.IsChecked = _model.IsCompact;
    }

    public bool WasDismissedRecently =>
        (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 400;

    public void ShowAnchored(NativeMethods.POINT? anchor)
    {
        _lastAnchor = anchor;
        _model.Store.FlyoutWillOpen();
        RedrawHeaderGauge();

        if (!IsVisible)
        {
            Show();
        }

        UpdateLayout();
        _themeManager.ApplyToWindow(this);
        FlyoutPositioner.PositionNearAnchor(this, _lastAnchor);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            NativeMethods.SetForegroundWindow(hwnd);
        Activate();
    }

    public void Dismiss()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void OnFlyoutVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            if (_dismissOnDeactivate) _foregroundWatch.Start();
        }
        else
        {
            _foregroundWatch.Stop();
            _model.Store.FlyoutDidClose();
        }
    }

    private void DismissIfAnotherAppIsInFront()
    {
        if (!IsVisible || _isOptionsMenuOpen) return;
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return;
        NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
        if (processId == (uint)Environment.ProcessId) return;
        _lastDeactivatedUtc = DateTime.UtcNow;
        Hide();
    }

    private void OnFlyoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible)
        {
            FlyoutPositioner.PositionNearAnchor(this, _lastAnchor);
        }
    }

    private void OnFlyoutDeactivated(object? sender, EventArgs e)
    {
        if (!_dismissOnDeactivate || _isOptionsMenuOpen)
            return;

        _lastDeactivatedUtc = DateTime.UtcNow;
        if (IsVisible)
        {
            Hide();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_model.IsRefreshing) return;
        _model.Refresh();
    }

    private void OnCardsClick(object sender, RoutedEventArgs e)
    {
        _model.SetViewMode(QuotaViewMode.Cards);
        SyncViewModeButtons();
    }

    private void OnDashboardClick(object sender, RoutedEventArgs e)
    {
        _model.SetViewMode(QuotaViewMode.Dashboard);
        SyncViewModeButtons();
    }

    private void OnCompactClick(object sender, RoutedEventArgs e)
    {
        _model.SetViewMode(QuotaViewMode.Compact);
        SyncViewModeButtons();
    }

    private void OnOptionsClick(object sender, RoutedEventArgs e)
    {
        OptionsMenu.DataContext = _model;
        OptionsMenu.PlacementTarget = OptionsButton;
        OptionsMenu.Placement = PlacementMode.Bottom;
        OptionsMenu.IsOpen = true;
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _openSettings();
    }

    private void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _checkForUpdates?.Invoke();
    }

    private void OnQuitClick(object sender, RoutedEventArgs e)
    {
        _quit();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Dismiss();
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Dismiss();
            _openSettings();
            e.Handled = true;
        }
        else if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _quit();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 || (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control))
        {
            if (!_model.IsRefreshing)
                _model.Refresh();
            e.Handled = true;
        }
    }

    private void RedrawHeaderGauge()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RedrawHeaderGauge);
            return;
        }

        HeaderGaugeCanvas.Children.Clear();
        var strokeBrush = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;

        const double cx = 8.0;
        const double cy = 8.8;
        const double radius = 6.0;
        const double startDeg = 140.0;
        const double sweepDeg = 260.0;

        var fraction = _model.GaugeLevel switch
        {
            GaugeLevel.Level100 => 1.0,
            GaugeLevel.Level67 => 0.67,
            GaugeLevel.Level33 => 0.33,
            _ => 0.0
        };

        var arcGeometry = CreateArcGeometry(cx, cy, radius, startDeg, sweepDeg);
        HeaderGaugeCanvas.Children.Add(new Path
        {
            Data = arcGeometry,
            Stroke = strokeBrush,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        var needleDeg = startDeg + sweepDeg * fraction;
        var rad = needleDeg * Math.PI / 180.0;
        HeaderGaugeCanvas.Children.Add(new Line
        {
            X1 = cx,
            Y1 = cy,
            X2 = cx + Math.Cos(rad) * 4.5,
            Y2 = cy + Math.Sin(rad) * 4.5,
            Stroke = strokeBrush,
            StrokeThickness = 1.4,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        var hub = new Ellipse { Width = 2.4, Height = 2.4, Fill = strokeBrush };
        Canvas.SetLeft(hub, cx - 1.2);
        Canvas.SetTop(hub, cy - 1.2);
        HeaderGaugeCanvas.Children.Add(hub);
    }

    private static PathGeometry CreateArcGeometry(
        double cx,
        double cy,
        double radius,
        double startDeg,
        double sweepDeg)
    {
        var startRad = startDeg * Math.PI / 180.0;
        var endRad = (startDeg + sweepDeg) * Math.PI / 180.0;
        var startPoint = new Point(cx + Math.Cos(startRad) * radius, cy + Math.Sin(startRad) * radius);
        var endPoint = new Point(cx + Math.Cos(endRad) * radius, cy + Math.Sin(endRad) * radius);

        var figure = new PathFigure
        {
            StartPoint = startPoint,
            IsClosed = false
        };
        figure.Segments.Add(new ArcSegment
        {
            Point = endPoint,
            Size = new Size(radius, radius),
            IsLargeArc = sweepDeg > 180.0,
            SweepDirection = SweepDirection.Clockwise
        });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }
}
