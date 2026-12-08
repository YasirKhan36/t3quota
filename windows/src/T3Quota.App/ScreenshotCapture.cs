using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using T3Quota.Core;

namespace T3Quota.App;

internal static class ScreenshotCapture
{
    public static async Task<int> CaptureAllAsync(
        Application app,
        ThemeManager themeManager,
        string outputDir)
    {
        Directory.CreateDirectory(outputDir);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"t3quota-shot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempRoot, "caches"));
        var settingsPath = Path.Combine(tempRoot, "settings.json");

        try
        {
            var cachesDir = Path.Combine(tempRoot, "caches");
            File.WriteAllText(
                Path.Combine(cachesDir, "codex-personal.json"),
                """{"instanceId":"codex-personal","driver":"codex","enabled":true,"auth":{"status":"authenticated","type":"chatgpt"},"usageLimits":{"checkedAt":"2026-11-29T14:13:00Z","windows":[{"id":"s1","kind":"session","label":"Session","windowDurationMins":300,"usedPercent":36}]}}""");
            File.WriteAllText(
                Path.Combine(cachesDir, "claude-pro.json"),
                """{"instanceId":"claude-pro","driver":"claudeAgent","enabled":true,"auth":{"status":"authenticated","type":"Claude Pro"},"usageLimits":{"checkedAt":"2026-11-29T14:14:00Z","windows":[{"id":"s1","kind":"session","label":"Session","windowDurationMins":300,"usedPercent":88.5}]}}""");
            File.WriteAllText(
                Path.Combine(cachesDir, "google-personal.json"),
                """{"instanceId":"google-personal","driver":"antigravity","enabled":true,"auth":{"status":"authenticated","type":"oauth-personal"}}""");

            var store = new SettingsStore(settingsPath);
            var settings = new WidgetSettings
            {
                T3Home = tempRoot,
                Appearance = AppearancePreference.Dark,
                MonochromeAccent = false
            };
            store.Save(settings);

            var now = DateTimeOffset.Now;
            var sampleSnapshots = new Dictionary<Provider, Snapshot>
            {
                [Provider.Codex] = new Snapshot(
                    now.AddMinutes(-2),
                    new[]
                    {
                        new Limit("s1", "5-hour limit", 64.0, now.AddHours(3).AddMinutes(15)),
                        new Limit("w1", "Weekly", 82.0, now.AddDays(4))
                    }),
                [Provider.Claude] = new Snapshot(
                    now.AddMinutes(-1),
                    new[]
                    {
                        new Limit("s1", "5-hour limit", 11.5, now.AddHours(1).AddMinutes(40)),
                        new Limit("w1", "Weekly", 54.0, now.AddDays(3))
                    }),
                [Provider.Gemini] = new Snapshot(
                    now,
                    new[]
                    {
                        new Limit("5h", "5-hour limit", 78.0, now.AddHours(4).AddMinutes(5)),
                        new Limit("weekly", "Weekly", 91.0, now.AddDays(5))
                    })
            };

            // No live readers: screenshots never touch real accounts.
            using var quotaStore = new QuotaStore(
                store,
                readers: new Dictionary<Provider, ILiveReader>(),
                initialSettings: settings);
            using var model = new QuotaViewModel(quotaStore, themeManager);
            // Rebuild on theme switches like the running app does, so provider colors follow the theme.
            themeManager.ThemeChanged += model.OnThemeUpdated;
            var sampleStatuses = new Dictionary<Provider, ProviderStatus>();
            foreach (var (provider, snapshot) in sampleSnapshots)
                sampleStatuses[provider] = new ProviderStatus(snapshot, QuotaSource.Live, null, false);
            model.LoadSampleStatusesForPreview(
                new[] { Provider.Codex, Provider.Claude, Provider.Gemini },
                sampleStatuses);

            // Capture Flyout in Dark, Light, and Dark Monochrome
            var flyout = new FlyoutWindow(model, themeManager, () => { }, () => { }, dismissOnDeactivate: false);
            flyout.WindowStartupLocation = WindowStartupLocation.Manual;
            flyout.Left = 60;
            flyout.Top = 60;

            themeManager.Apply(AppearancePreference.Dark, app);
            model.SetAppearancePreview(monochromeAccent: false);
            flyout.Show();
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-dark.png"));

            model.SetAppearancePreview(monochromeAccent: true);
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-dark-monochrome.png"));

            model.SetAppearancePreview(monochromeAccent: false);
            themeManager.Apply(AppearancePreference.Light, app);
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-light.png"));

            quotaStore.SetViewMode(QuotaViewMode.Dashboard);
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-dashboard-light.png"));

            themeManager.Apply(AppearancePreference.Dark, app);
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-dashboard-dark.png"));

            quotaStore.SetViewMode(QuotaViewMode.Compact);
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-compact-dark.png"));

            var denseNow = DateTimeOffset.Now;
            var denseSnapshot = new Snapshot(
                denseNow.AddMinutes(-2),
                new[]
                {
                    new Limit("mo", "Monthly", 63, denseNow.AddDays(4).AddMinutes(-1)),
                    new Limit("5h", "5-hour limit", 22, denseNow.AddHours(12).AddMinutes(59).AddSeconds(30)),
                    new Limit("wk", "Weekly (Opus)", 76, denseNow.AddHours(23).AddMinutes(48).AddSeconds(30))
                });
            model.LoadSampleStatusesForPreview(
                new[] { Provider.Muse },
                new Dictionary<Provider, ProviderStatus>
                {
                    [Provider.Muse] = new ProviderStatus(denseSnapshot, QuotaSource.T3Cache, null, false)
                });
            quotaStore.SetViewMode(QuotaViewMode.Dashboard);
            await WaitForRenderAsync();
            SaveVisualPng(flyout, Path.Combine(outputDir, "flyout-dashboard-dense-dark.png"));

            quotaStore.SetViewMode(QuotaViewMode.Cards);
            flyout.Close();

            // Capture Settings in Dark
            var darkSettings = settings.Clone();
            darkSettings.Appearance = AppearancePreference.Dark;
            var settingsWindowDark = new SettingsWindow(
                darkSettings,
                themeManager,
                onPreviewChange: (appearance, mono) =>
                {
                    themeManager.Apply(appearance, app);
                    model.SetAppearancePreview(mono);
                },
                onSave: _ => { },
                onCancel: () => { });
            settingsWindowDark.WindowStartupLocation = WindowStartupLocation.Manual;
            settingsWindowDark.Left = 60;
            settingsWindowDark.Top = 60;
            themeManager.Apply(AppearancePreference.Dark, app);
            settingsWindowDark.Show();
            await WaitForRenderAsync();
            SaveVisualPng(settingsWindowDark, Path.Combine(outputDir, "settings-dark.png"));
            settingsWindowDark.Close();

            // Capture Settings in Light
            var lightSettings = settings.Clone();
            lightSettings.Appearance = AppearancePreference.Light;
            var settingsWindowLight = new SettingsWindow(
                lightSettings,
                themeManager,
                onPreviewChange: (appearance, mono) =>
                {
                    themeManager.Apply(appearance, app);
                    model.SetAppearancePreview(mono);
                },
                onSave: _ => { },
                onCancel: () => { });
            settingsWindowLight.WindowStartupLocation = WindowStartupLocation.Manual;
            settingsWindowLight.Left = 60;
            settingsWindowLight.Top = 60;
            themeManager.Apply(AppearancePreference.Light, app);
            settingsWindowLight.Show();
            await WaitForRenderAsync();
            SaveVisualPng(settingsWindowLight, Path.Combine(outputDir, "settings-light.png"));
            settingsWindowLight.Close();

            // Render tray gauge icon showcase strip (dark & light taskbar backgrounds)
            RenderTrayIconStrip(Path.Combine(outputDir, "tray-icons.png"));

            return 0;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup errors.
            }
        }
    }

    private static async Task WaitForRenderAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.Loaded);
        await Task.Delay(350);
        await Dispatcher.Yield(DispatcherPriority.Render);
        await Task.Delay(150);
    }

    private static void SaveVisualPng(Window window, string outputPath)
    {
        window.UpdateLayout();
        if (window.Content is not FrameworkElement content)
            throw new InvalidOperationException("Window has no content element to render.");

        content.UpdateLayout();
        var width = Math.Max(1.0, content.ActualWidth);
        var height = Math.Max(1.0, content.ActualHeight);

        const double dpi = 192.0;
        var scale = dpi / 96.0;
        var pixelWidth = (int)Math.Ceiling(width * scale);
        var pixelHeight = (int)Math.Ceiling(height * scale);

        var rtb = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = window.Background ?? Brushes.Transparent;
            dc.DrawRectangle(bg, null, new Rect(0, 0, width, height));
            // Draw the content 1:1 from its layout box. A default VisualBrush stretches the content's drawn
            // bounds to fill the rectangle, which blurs and misplaces a capture taken mid-relayout.
            var brush = new VisualBrush(content)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, width, height)
            };
            dc.DrawRectangle(brush, null, new Rect(0, 0, width, height));
        }

        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static void RenderTrayIconStrip(string outputPath)
    {
        var levels = new[]
        {
            (GaugeLevel.Level100, false, false),
            (GaugeLevel.Level67, false, false),
            (GaugeLevel.Level33, false, false),
            (GaugeLevel.Level0, true, false),
            (GaugeLevel.Level0, true, true)
        };

        const int cell = 48;
        const int pad = 12;
        var width = pad * 2 + levels.Length * cell;
        var height = pad * 2 + cell * 2 + 8;

        using var bmp = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Drawing.Graphics.FromImage(bmp);
        g.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Drawing.Color.FromArgb(24, 24, 24));

        // Top row: dark taskbar strip
        using (var darkBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(32, 32, 32)))
            g.FillRectangle(darkBrush, pad, pad, levels.Length * cell, cell);

        // Bottom row: light taskbar strip
        using (var lightBrush = new Drawing.SolidBrush(Drawing.Color.FromArgb(238, 242, 246)))
            g.FillRectangle(lightBrush, pad, pad + cell + 8, levels.Length * cell, cell);

        for (var i = 0; i < levels.Length; i++)
        {
            var (level, isLow, mono) = levels[i];
            var x = pad + i * cell + (cell - 32) / 2;

            using (var darkIcon = TrayIconRenderer.RenderGaugeIcon(level, taskbarDark: true, isLow: isLow, monochrome: mono))
                g.DrawIcon(darkIcon, new Drawing.Rectangle(x, pad + (cell - 32) / 2, 32, 32));

            using (var lightIcon = TrayIconRenderer.RenderGaugeIcon(level, taskbarDark: false, isLow: isLow, monochrome: mono))
                g.DrawIcon(lightIcon, new Drawing.Rectangle(x, pad + cell + 8 + (cell - 32) / 2, 32, 32));
        }

        bmp.Save(outputPath, Drawing.Imaging.ImageFormat.Png);
    }
}
