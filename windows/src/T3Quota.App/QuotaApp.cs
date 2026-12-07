using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using T3Quota.Core;

namespace T3Quota.App;

internal sealed class QuotaApp : Application
{
    private readonly bool _openSettingsOnStartup;
    private readonly string? _screenshotOutputDir;
    private readonly SettingsStore _settingsStore;
    private readonly ThemeManager _themeManager;
    private readonly QuotaStore _store;
    private readonly QuotaViewModel _model;

    private Forms.NotifyIcon? _trayIcon;
    private Drawing.Icon? _currentTrayIcon;
    private FlyoutWindow? _flyout;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _tickTimer;
    private AppearancePreference? _previewAppearance;

    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _openSettingsEvent;
    private RegisteredWaitHandle? _activateRegistration;
    private RegisteredWaitHandle? _settingsRegistration;

    public QuotaApp(bool openSettingsOnStartup, string? screenshotOutputDir = null)
    {
        _openSettingsOnStartup = openSettingsOnStartup;
        _screenshotOutputDir = screenshotOutputDir;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _settingsStore = new SettingsStore();
        _themeManager = new ThemeManager();
        _store = new QuotaStore(_settingsStore);
        _model = new QuotaViewModel(_store, _themeManager);
    }

    private AppearancePreference ActiveAppearance =>
        _previewAppearance ?? _model.Settings.Appearance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Themes/AppResources.xaml", UriKind.Absolute)
        });

        if (_screenshotOutputDir is not null)
        {
            var exitCode = 1;
            try
            {
                exitCode = await ScreenshotCapture.CaptureAllAsync(this, _themeManager, _screenshotOutputDir);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                Console.Error.Flush();
            }
            finally
            {
                Shutdown(exitCode);
            }
            return;
        }

        _themeManager.Apply(ActiveAppearance, this);
        _themeManager.ThemeChanged += OnThemeChanged;
        _model.StatusUpdated += UpdateTrayIcon;

        _flyout = new FlyoutWindow(_model, _themeManager, OpenSettings, QuitApplication);

        InitializeTrayIcon();
        RegisterSingleInstanceHandlers();

        _store.Start();
        _tickTimer = new DispatcherTimer { Interval = QuotaStore.Timing.Tick };
        _tickTimer.Tick += (_, _) => _store.Tick();
        _tickTimer.Start();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        if (_openSettingsOnStartup)
        {
            Dispatcher.BeginInvoke(OpenSettings, DispatcherPriority.ApplicationIdle);
        }
        else if (!_settingsStore.HasShownFlyout())
        {
            Dispatcher.BeginInvoke(() =>
            {
                _flyout?.ShowAnchored(null);
                if (_flyout is { IsVisible: true })
                    _settingsStore.MarkFlyoutShown();
            }, DispatcherPriority.ApplicationIdle);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tickTimer?.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _activateRegistration?.Unregister(null);
        _settingsRegistration?.Unregister(null);
        _activateEvent?.Dispose();
        _openSettingsEvent?.Dispose();

        _themeManager.ThemeChanged -= OnThemeChanged;
        _model.StatusUpdated -= UpdateTrayIcon;

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _currentTrayIcon?.Dispose();
        _currentTrayIcon = null;

        _model.Dispose();
        _store.Dispose();
        _themeManager.Dispose();

        base.OnExit(e);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.BeginInvoke(_store.SystemDidResume);
    }

    private void InitializeTrayIcon()
    {
        var contextMenu = new Forms.ContextMenuStrip();
        var refreshItem = new Forms.ToolStripMenuItem("Refresh quota");
        refreshItem.Click += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (!_model.IsRefreshing)
                _model.Refresh();
        });
        var settingsItem = new Forms.ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => Dispatcher.BeginInvoke(OpenSettings);
        var quitItem = new Forms.ToolStripMenuItem("Quit t3quota");
        quitItem.Click += (_, _) => Dispatcher.BeginInvoke(QuitApplication);

        contextMenu.Items.Add(refreshItem);
        contextMenu.Items.Add(settingsItem);
        contextMenu.Items.Add(new Forms.ToolStripSeparator());
        contextMenu.Items.Add(quitItem);

        _trayIcon = new Forms.NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = contextMenu
        };
        _trayIcon.MouseUp += OnTrayIconMouseUp;
        UpdateTrayIcon();
    }

    private void OnTrayIconMouseUp(object? sender, Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left)
            return;

        var anchor = FlyoutPositioner.GetCursorAnchor();
        Dispatcher.BeginInvoke(() => ToggleFlyout(anchor));
    }

    private void ToggleFlyout(NativeMethods.POINT? anchor)
    {
        if (_flyout is null) return;

        if (_flyout.IsVisible)
        {
            _flyout.Dismiss();
            return;
        }

        if (_flyout.WasDismissedRecently)
            return;

        _themeManager.Apply(ActiveAppearance, this);
        _flyout.ShowAnchored(anchor);
    }

    private void UpdateTrayIcon()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateTrayIcon);
            return;
        }

        if (_trayIcon is null) return;

        var nextIcon = TrayIconRenderer.RenderGaugeIcon(
            _model.GaugeLevel,
            _themeManager.IsTaskbarDark,
            _model.IsLowestQuotaLow,
            _model.MonochromeAccent);

        var previousIcon = _currentTrayIcon;
        _currentTrayIcon = nextIcon;
        _trayIcon.Icon = nextIcon;
        previousIcon?.Dispose();

        var tooltip = _model.StatusTooltip;
        _trayIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnThemeChanged);
            return;
        }

        _model.OnThemeUpdated();
        UpdateTrayIcon();
    }

    private void OpenSettings()
    {
        _flyout?.Dismiss();

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Activate();
            return;
        }

        var window = new SettingsWindow(
            _model.Settings,
            _themeManager,
            onPreviewChange: (appearance, monochromeAccent) =>
            {
                _previewAppearance = appearance;
                _model.SetAppearancePreview(monochromeAccent);
                _themeManager.Apply(appearance, this);
                UpdateTrayIcon();
            },
            onSave: updatedSettings =>
            {
                _previewAppearance = null;
                _model.ClearAppearancePreview();
                _model.Apply(updatedSettings);
                _themeManager.Apply(_model.Settings.Appearance, this);
                UpdateTrayIcon();
            },
            onCancel: () =>
            {
                _previewAppearance = null;
                _model.ClearAppearancePreview();
                _themeManager.Apply(_model.Settings.Appearance, this);
                UpdateTrayIcon();
            });

        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }

    private void QuitApplication()
    {
        _settingsWindow?.Close();
        _flyout?.Close();
        Shutdown(0);
    }

    private void RegisterSingleInstanceHandlers()
    {
        try
        {
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ActivateFlyoutEventName);
            _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (_settingsWindow is not null)
                        OpenSettings();
                    else if (_flyout is not null && !_flyout.IsVisible)
                        _flyout.ShowAnchored(null);
                }),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);

            _openSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.OpenSettingsEventName);
            _settingsRegistration = ThreadPool.RegisterWaitForSingleObject(
                _openSettingsEvent,
                (_, _) => Dispatcher.BeginInvoke(OpenSettings),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch
        {
            // Non-fatal if named events cannot be created.
        }
    }
}
