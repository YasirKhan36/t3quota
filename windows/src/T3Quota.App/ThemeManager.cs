using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using T3Quota.Core;

namespace T3Quota.App;

internal sealed class ThemeManager : IDisposable
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private AppearancePreference _currentPreference = AppearancePreference.System;
    private bool _disposed;

    public event Action? ThemeChanged;

    public bool IsDark { get; private set; }
    public bool IsTaskbarDark { get; private set; }

    public ThemeManager()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        RefreshThemeState();
    }

    public void Apply(AppearancePreference preference, Application? app = null)
    {
        _currentPreference = preference;
        RefreshThemeState();

        var application = app ?? Application.Current;
        if (application is null)
            return;

        application.ThemeMode = preference switch
        {
            AppearancePreference.Light => ThemeMode.Light,
            AppearancePreference.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };

        UpdateSemanticBrushes(application.Resources, IsDark);

        foreach (Window window in application.Windows)
        {
            ApplyToWindow(window);
        }

        ThemeChanged?.Invoke();
    }

    public void ApplyToWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.ApplyWindowFrameChrome(hwnd, IsDark, roundCorners: true);
        }
    }

    public static Color GetProviderColor(Provider provider, bool monochrome, bool isDark)
    {
        if (monochrome)
        {
            return isDark
                ? Color.FromArgb(0x8A, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x70, 0x00, 0x00, 0x00);
        }

        return (provider, isDark) switch
        {
            (Provider.Codex, true) => Color.FromRgb(0x2D, 0xD4, 0xBF),
            (Provider.Codex, false) => Color.FromRgb(0x0D, 0x94, 0x88),
            (Provider.Claude, true) => Color.FromRgb(0xFB, 0x92, 0x3C),
            (Provider.Claude, false) => Color.FromRgb(0xEA, 0x58, 0x0C),
            (Provider.Gemini, true) => Color.FromRgb(0x60, 0xA5, 0xFA),
            (Provider.Gemini, false) => Color.FromRgb(0x25, 0x63, 0xEB),
            (Provider.Cursor, true) => Color.FromRgb(0xC0, 0x84, 0xFC),
            (Provider.Cursor, false) => Color.FromRgb(0x93, 0x33, 0xEA),
            (Provider.Grok, true) => Color.FromRgb(0x22, 0xD3, 0xEE),
            (Provider.Grok, false) => Color.FromRgb(0x08, 0x91, 0xB2),
            (Provider.OpenCode, true) => Color.FromRgb(0x81, 0x8C, 0xF8),
            (Provider.OpenCode, false) => Color.FromRgb(0x4F, 0x46, 0xE5),
            (Provider.Muse, true) => Color.FromRgb(0xF4, 0x72, 0xB6),
            (Provider.Muse, false) => Color.FromRgb(0xDB, 0x27, 0x77),
            _ => Color.FromRgb(0x88, 0x88, 0x88)
        };
    }

    public static bool ReadAppsUseLightTheme() => ReadPersonalizeBool("AppsUseLightTheme", defaultValue: true);

    public static bool ReadSystemUsesLightTheme() => ReadPersonalizeBool("SystemUsesLightTheme", defaultValue: false);

    private void RefreshThemeState()
    {
        IsTaskbarDark = !ReadSystemUsesLightTheme();
        IsDark = _currentPreference switch
        {
            AppearancePreference.Dark => true,
            AppearancePreference.Light => false,
            _ => !ReadAppsUseLightTheme()
        };
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
            return;

        var app = Application.Current;
        if (app is null) return;

        app.Dispatcher.BeginInvoke(() =>
        {
            var prevDark = IsDark;
            var prevTaskbarDark = IsTaskbarDark;
            RefreshThemeState();

            if (prevDark != IsDark)
            {
                Apply(_currentPreference, app);
            }
            else if (prevTaskbarDark != IsTaskbarDark)
            {
                ThemeChanged?.Invoke();
            }
        });
    }

    private static void UpdateSemanticBrushes(ResourceDictionary resources, bool isDark)
    {
        SetBrush(resources, "AppSurfaceBrush", isDark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF9, 0xF9, 0xF9));
        SetBrush(resources, "AppBorderBrush", isDark ? Color.FromRgb(0x36, 0x36, 0x36) : Color.FromRgb(0xDD, 0xDD, 0xDD));
        SetBrush(resources, "CardFillBrush", isDark ? Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x08, 0x00, 0x00, 0x00));
        SetBrush(resources, "CardHoverBrush", isDark ? Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
        SetBrush(resources, "CardStrokeBrush", isDark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00));
        SetBrush(resources, "DividerBrush", isDark ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00));
        SetBrush(resources, "PrimaryTextBrush", isDark ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x1A, 0x1A, 0x1A));
        SetBrush(resources, "SecondaryTextBrush", isDark ? Color.FromRgb(0xA6, 0xA6, 0xA6) : Color.FromRgb(0x61, 0x61, 0x61));
        SetBrush(resources, "TrackBrush", isDark ? Color.FromArgb(0x21, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
        SetBrush(resources, "ProgressFillBrush", isDark ? Color.FromArgb(0xA3, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x94, 0x00, 0x00, 0x00));
        // A ring is thinner and shorter than a bar, so it needs more contrast to read as progress.
        SetBrush(resources, "RingTrackBrush", isDark ? Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1F, 0x00, 0x00, 0x00));
        SetBrush(resources, "RingFillBrush", isDark ? Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xC7, 0x00, 0x00, 0x00));
        SetBrush(resources, "LowWarningBrush", isDark ? Color.FromRgb(0xFB, 0x92, 0x3C) : Color.FromRgb(0xEA, 0x58, 0x0C));
        SetBrush(resources, "IconHoverBrush", isDark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
        SetBrush(resources, "FooterBarBrush", isDark ? Color.FromRgb(0x27, 0x27, 0x27) : Color.FromRgb(0xF3, 0xF3, 0xF3));
        SetBrush(resources, "SegmentedBgBrush", isDark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00));
        SetBrush(resources, "SegmentedSelectedBrush", isDark ? Color.FromRgb(0x3B, 0x3B, 0x3B) : Color.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush(resources, "SegmentedSelectedBorderBrush", isDark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1E, 0x00, 0x00, 0x00));
        SetBrush(resources, "SwitchOffTrackBrush", isDark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x26, 0x00, 0x00, 0x00));
        SetBrush(resources, "SwitchOnTrackBrush", isDark ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromRgb(0x00, 0x67, 0xC0));
        SetBrush(resources, "SwitchThumbBrush", isDark ? Color.FromRgb(0x1B, 0x1B, 0x1B) : Color.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush(resources, "SwitchOffThumbBrush", isDark ? Color.FromRgb(0xD4, 0xD4, 0xD4) : Color.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush(resources, "SaveButtonBgBrush", isDark ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromRgb(0x00, 0x67, 0xC0));
        SetBrush(resources, "SaveButtonFgBrush", isDark ? Color.FromRgb(0x0D, 0x0D, 0x0D) : Color.FromRgb(0xFF, 0xFF, 0xFF));
    }

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private static bool ReadPersonalizeBool(string valueName, bool defaultValue)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var raw = key?.GetValue(valueName);
            if (raw is int intValue)
                return intValue != 0;
            return defaultValue;
        }
        catch
        {
            return defaultValue;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
