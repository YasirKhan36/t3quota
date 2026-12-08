using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using T3Quota.Core;

namespace T3Quota.App;

internal partial class SettingsWindow : Window
{
    private sealed record AccountOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly WidgetSettings _draft;
    private readonly ThemeManager _themeManager;
    private readonly Action<AppearancePreference, bool> _onPreviewChange;
    private readonly Action<WidgetSettings> _onSave;
    private readonly Action _onCancel;
    private readonly UpdateController? _updates;

    private T3Installation _installation;
    private bool _initializing = true;
    private bool _saved;

    public SettingsWindow(
        WidgetSettings initialSettings,
        ThemeManager themeManager,
        Action<AppearancePreference, bool> onPreviewChange,
        Action<WidgetSettings> onSave,
        Action onCancel,
        UpdateController? updates = null)
    {
        InitializeComponent();
        _draft = initialSettings.Clone();
        _themeManager = themeManager;
        _onPreviewChange = onPreviewChange;
        _onSave = onSave;
        _onCancel = onCancel;
        _updates = updates;
        _installation = new T3Installation(_draft);

        TrySetWindowIcon();

        var initialHeight = Math.Min(800, 626 + _installation.Providers.Count * 46);
        Height = initialHeight;

        SourceInitialized += (_, _) => _themeManager.ApplyToWindow(this);
        Closed += OnSettingsClosed;
        _themeManager.ThemeChanged += OnThemeChanged;
        if (_updates is not null)
            _updates.StateChanged += OnUpdateStateChanged;

        PopulateInitialState();
        _initializing = false;
    }

    private void TrySetWindowIcon()
    {
        try
        {
            Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/t3quota.ico"));
        }
        catch
        {
            // Keep default window icon if asset fails to load.
        }
    }

    private void PopulateInitialState()
    {
        LaunchAtLoginCheckBox.IsEnabled = LaunchAtLogin.IsSupported;
        LaunchAtLoginCheckBox.IsChecked = LaunchAtLogin.IsEnabled;
        LaunchAtLoginSubtitle.Text = LaunchAtLogin.Subtitle;

        ThemeSystemRadio.IsChecked = _draft.Appearance == AppearancePreference.System;
        ThemeLightRadio.IsChecked = _draft.Appearance == AppearancePreference.Light;
        ThemeDarkRadio.IsChecked = _draft.Appearance == AppearancePreference.Dark;
        MonochromeCheckBox.IsChecked = _draft.MonochromeAccent;
        CheckProvidersDirectlyCheckBox.IsChecked = _draft.CheckProvidersDirectly;
        AutoUpdateCheckBox.IsChecked = _draft.CheckForUpdatesAutomatically;

        RebuildProviderRows();
        UpdateUpdatesSection();
        UpdateFolderSection();
        UpdateValidationState();
    }

    private void UpdateUpdatesSection()
    {
        var version = _updates?.VersionText
            ?? ReleaseUpdater.NormalizeVersion(System.Reflection.Assembly.GetExecutingAssembly().GetName().Version).ToString(3);
        VersionTextBlock.Text = $"t3quota {version}";
        UpdateStatusTextBlock.Text = _updates?.StatusText ?? "Verified updates from GitHub Releases";
        CheckForUpdatesButton.IsEnabled = _updates is not null && !_updates.IsBusy;
        CheckForUpdatesButton.Content = _updates?.AvailableUpdate is { } update
            ? $"Install Update ({update.Version.ToString(3)})..."
            : "Check for Updates...";
    }

    private void OnUpdateStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnUpdateStateChanged);
            return;
        }
        UpdateUpdatesSection();
    }

    private void RebuildProviderRows()
    {
        ProvidersPanel.Children.Clear();
        var providers = _installation.Providers;
        var isDark = _themeManager.IsDark;

        for (var index = 0; index < providers.Count; index++)
        {
            var provider = providers[index];
            var instances = _installation.AvailableInstances(provider)
                .Select(c => c.InstanceId!)
                .ToList();
            _draft.Instances.TryGetValue(provider, out var selected);
            var isVisible = !_draft.HiddenProviders.Contains(provider);

            var rowGrid = new Grid { Margin = new Thickness(14, 9, 14, 9) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Dot + Name
            var nameStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var dotColor = ThemeManager.GetProviderColor(provider, _draft.MonochromeAccent, isDark);
            var dotBrush = new SolidColorBrush(dotColor);
            dotBrush.Freeze();
            nameStack.Children.Add(new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = dotBrush,
                Opacity = isVisible ? 1.0 : 0.35,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            var nameBlock = new TextBlock
            {
                Text = provider.DisplayName(),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            nameBlock.SetResourceReference(
                TextBlock.ForegroundProperty,
                isVisible ? "PrimaryTextBrush" : "SecondaryTextBrush");
            nameStack.Children.Add(nameBlock);
            Grid.SetColumn(nameStack, 0);
            rowGrid.Children.Add(nameStack);

            // Account selector or Gemini note
            if (provider == Provider.Gemini)
            {
                var geminiLabel = new TextBlock
                {
                    Text = "Single Google account",
                    FontSize = 12,
                    Opacity = isVisible ? 1.0 : 0.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                geminiLabel.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
                Grid.SetColumn(geminiLabel, 1);
                rowGrid.Children.Add(geminiLabel);
            }
            else
            {
                var combo = new ComboBox
                {
                    Width = 186,
                    MinHeight = 30,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, 12, 0),
                    IsEnabled = isVisible && (instances.Count > 0 || selected is not null)
                };

                combo.Items.Add(new AccountOption(string.Empty, "Automatic"));
                foreach (var instanceId in instances)
                    combo.Items.Add(new AccountOption(instanceId, instanceId));

                if (selected is not null && !instances.Contains(selected, StringComparer.Ordinal))
                    combo.Items.Add(new AccountOption(selected, $"{selected} (unavailable)"));

                var activeValue = selected ?? string.Empty;
                combo.SelectedItem = combo.Items
                    .OfType<AccountOption>()
                    .FirstOrDefault(o => string.Equals(o.Value, activeValue, StringComparison.Ordinal))
                    ?? combo.Items[0];

                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is not AccountOption option) return;
                    if (string.IsNullOrEmpty(option.Value))
                        _draft.Instances.Remove(provider);
                    else
                        _draft.Instances[provider] = option.Value;
                };

                Grid.SetColumn(combo, 1);
                rowGrid.Children.Add(combo);
            }

            // Visibility toggle switch
            var toggle = new CheckBox
            {
                IsChecked = isVisible,
                Style = (Style)FindResource("ToggleSwitchStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(toggle, $"Show {provider.DisplayName()}");
            toggle.Checked += (_, _) =>
            {
                _draft.HiddenProviders.Remove(provider);
                RebuildProviderRows();
                UpdateValidationState();
            };
            toggle.Unchecked += (_, _) =>
            {
                _draft.HiddenProviders.Add(provider);
                RebuildProviderRows();
                UpdateValidationState();
            };
            Grid.SetColumn(toggle, 2);
            rowGrid.Children.Add(toggle);

            ProvidersPanel.Children.Add(rowGrid);

            if (index < providers.Count - 1)
            {
                var divider = new Border
                {
                    Height = 1,
                    Margin = new Thickness(14, 0, 0, 0)
                };
                divider.SetResourceReference(Border.BackgroundProperty, "DividerBrush");
                ProvidersPanel.Children.Add(divider);
            }
        }
    }

    private void UpdateFolderSection()
    {
        FolderPathText.Text = QuotaFormatting.AbbreviateHomePath(_installation.Root);
        FolderPathText.ToolTip = _installation.Root;
        UseDefaultFolderButton.IsEnabled = _draft.T3Home is not null;
        MissingCachesWarning.Visibility = _draft.T3Home is not null && !_installation.HasCachesDirectory
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateValidationState()
    {
        var hasVisible = _draft.VisibleProviders(_installation.Providers).Count > 0;
        ValidationBanner.Visibility = hasVisible ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = hasVisible;
    }

    private void OnThemeOptionChecked(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        if (ThemeLightRadio.IsChecked == true)
            _draft.Appearance = AppearancePreference.Light;
        else if (ThemeDarkRadio.IsChecked == true)
            _draft.Appearance = AppearancePreference.Dark;
        else
            _draft.Appearance = AppearancePreference.System;

        _onPreviewChange(_draft.Appearance, _draft.MonochromeAccent);
    }

    private void OnMonochromeChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        _draft.MonochromeAccent = MonochromeCheckBox.IsChecked == true;
        RebuildProviderRows();
        _onPreviewChange(_draft.Appearance, _draft.MonochromeAccent);
    }

    private void OnCheckProvidersDirectlyChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _draft.CheckProvidersDirectly = CheckProvidersDirectlyCheckBox.IsChecked == true;
    }

    private void OnAutoUpdateChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _draft.CheckForUpdatesAutomatically = AutoUpdateCheckBox.IsChecked == true;
    }

    private void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (_updates is null) return;
        _ = _updates.CheckInteractivelyAsync(this);
    }

    private void OnThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnThemeChanged);
            return;
        }

        RebuildProviderRows();
    }

    private void OnUseDefaultFolderClick(object sender, RoutedEventArgs e)
    {
        SetFolder(null);
    }

    private void OnChooseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose T3 Code Data Folder",
            Multiselect = false
        };

        if (System.IO.Directory.Exists(_installation.Root))
            dialog.InitialDirectory = _installation.Root;

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            SetFolder(dialog.FolderName);
        }
    }

    private void SetFolder(string? path)
    {
        var normalized = TextHelpers.NonEmpty(path);
        if (string.Equals(normalized, _draft.T3Home, StringComparison.Ordinal))
            return;

        _draft.T3Home = normalized;
        _draft.Instances.Clear();
        _installation = new T3Installation(_draft);
        RebuildProviderRows();
        UpdateFolderSection();
        UpdateValidationState();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var hasVisible = _draft.VisibleProviders(_installation.Providers).Count > 0;
        if (!hasVisible) return;

        LaunchAtLoginSubtitle.Text = LaunchAtLogin.Subtitle;
        var desiredLogin = LaunchAtLoginCheckBox.IsChecked == true;
        if (LaunchAtLogin.IsSupported && desiredLogin != LaunchAtLogin.IsEnabled)
        {
            try
            {
                LaunchAtLogin.SetEnabled(desiredLogin);
            }
            catch
            {
                LaunchAtLoginSubtitle.Text = "Could not update Windows startup setting.";
                LaunchAtLoginCheckBox.IsChecked = LaunchAtLogin.IsEnabled;
                return;
            }
        }

        _saved = true;
        _onSave(_draft);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnSettingsClosed(object? sender, EventArgs e)
    {
        _themeManager.ThemeChanged -= OnThemeChanged;
        if (_updates is not null)
            _updates.StateChanged -= OnUpdateStateChanged;
        if (!_saved)
        {
            _onCancel();
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
