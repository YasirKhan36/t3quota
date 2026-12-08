using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using T3Quota.Core;

namespace T3Quota.App;

/// <summary>Coordinates GitHub Releases update checks, verified staging, and atomic self-replacement on Windows.</summary>
internal sealed class UpdateController
{
    private const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string WinGetPackagePrefix = "YasirKhan36.t3quota";

    private readonly SettingsStore _settingsStore;
    private readonly Dispatcher _dispatcher;
    private readonly Action _quitForUpdate;
    private readonly Action<ReleaseUpdateInfo> _onBackgroundUpdateFound;
    private readonly CancellationTokenSource _lifetime = new();

    private bool _isBusy;
    private bool _backgroundCheckInFlight;
    private DateTimeOffset? _lastKnownCheckUtc;
    private string _statusText;
    private ReleaseUpdateInfo? _availableUpdate;

    public event Action? StateChanged;

    public UpdateController(
        SettingsStore settingsStore,
        Dispatcher dispatcher,
        Action quitForUpdate,
        Action<ReleaseUpdateInfo> onBackgroundUpdateFound)
    {
        _settingsStore = settingsStore;
        _dispatcher = dispatcher;
        _quitForUpdate = quitForUpdate;
        _onBackgroundUpdateFound = onBackgroundUpdateFound;
        var assembly = Assembly.GetExecutingAssembly();
        CurrentVersion = ReleaseUpdater.NormalizeVersion(assembly.GetName().Version);
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        CurrentIsPrerelease = ReleaseUpdater.IsPrereleaseVersion(infoVersion);
        VersionText = FormatDisplayVersion(CurrentVersion, infoVersion);
        InstallOrigin = ReleaseUpdater.DetectInstallOrigin(Environment.ProcessPath, ReadWinGetInstallLocations());
        _lastKnownCheckUtc = _settingsStore.GetLastUpdateCheckUtc();
        _statusText = DefaultSubtitle;
    }

    public Version CurrentVersion { get; }
    public bool CurrentIsPrerelease { get; }
    public string VersionText { get; }
    public WindowsInstallOrigin InstallOrigin { get; }
    public bool IsBusy => _isBusy;
    public string StatusText => _statusText;
    public ReleaseUpdateInfo? AvailableUpdate => _availableUpdate;

    private string DefaultSubtitle => InstallOrigin switch
    {
        WindowsInstallOrigin.Scoop => "Installed with Scoop · update with scoop update t3quota",
        WindowsInstallOrigin.Winget => "Installed with Winget · update with winget upgrade YasirKhan36.t3quota",
        _ => "Updates from GitHub Releases (SHA-256 checked)"
    };

    private static string FormatDisplayVersion(Version numericVersion, string? informationalVersion)
    {
        var trimmed = TextHelpers.NonEmpty(informationalVersion);
        if (trimmed is not null)
        {
            var plusIndex = trimmed.IndexOf('+');
            var core = plusIndex >= 0 ? trimmed[..plusIndex] : trimmed;
            if (!string.IsNullOrWhiteSpace(core))
                return core;
        }
        return $"{numericVersion.Major}.{numericVersion.Minor}.{numericVersion.Build}";
    }

    private static IReadOnlyList<string> ReadWinGetInstallLocations()
    {
        var locations = new List<string>();
        var hives = new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine };
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var hive in hives)
        {
            foreach (var view in views)
            {
                try
                {
                    using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                    using var uninstall = baseKey.OpenSubKey(UninstallRegistryPath);
                    if (uninstall is null) continue;

                    foreach (var subKeyName in uninstall.GetSubKeyNames())
                    {
                        if (!subKeyName.StartsWith(WinGetPackagePrefix, StringComparison.OrdinalIgnoreCase))
                            continue;
                        using var pkgKey = uninstall.OpenSubKey(subKeyName);
                        var location = TextHelpers.NonEmpty(pkgKey?.GetValue("InstallLocation") as string);
                        if (location is not null)
                            locations.Add(location);
                    }
                }
                catch
                {
                    // Ignore unreadable registry views.
                }
            }
        }
        return locations;
    }

    public void StartBackgroundCheckIfDue(bool autoCheckEnabled, TimeSpan? initialDelay = null)
    {
        if (!autoCheckEnabled || _backgroundCheckInFlight || _isBusy)
            return;
        if (_lastKnownCheckUtc.HasValue && DateTimeOffset.UtcNow - _lastKnownCheckUtc.Value < ReleaseUpdater.BackgroundCheckInterval)
            return;
        _backgroundCheckInFlight = true;
        _ = RunBackgroundCheckAsync(initialDelay ?? TimeSpan.FromSeconds(15), _lifetime.Token);
    }

    /// <summary>Cancels in-flight work. The token source stays undisposed because a modal update dialog can
    /// still be open during shutdown and read the token after it closes.</summary>
    public void Stop() => _lifetime.Cancel();

    public async Task CheckInteractivelyAsync(Window? owner = null)
    {
        if (_isBusy) return;

        var quittingForUpdate = false;
        SetState(busy: true, status: "Checking for updates...");
        try
        {
            ReleaseUpdateInfo? update;
            try
            {
                update = await ReleaseUpdater.CheckLatestAsync(
                    CurrentVersion,
                    RuntimeInformation.OSArchitecture,
                    CurrentIsPrerelease,
                    cancellationToken: _lifetime.Token);
                var checkedAt = DateTimeOffset.UtcNow;
                _lastKnownCheckUtc = checkedAt;
                _settingsStore.RecordUpdateCheckUtc(checkedAt);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                SetStatus(DefaultSubtitle);
                return;
            }
            catch (Exception ex)
            {
                SetStatus("Could not check for updates.");
                var openPage = ShowMessage(
                    owner,
                    $"Could not check GitHub Releases for updates.\n\n{ex.Message}\n\nOpen the Releases page in your browser?",
                    "t3quota Updates",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (openPage == MessageBoxResult.Yes)
                    OpenUrl(new Uri(ReleaseUpdater.ReleasesPageUrl));
                return;
            }

            _availableUpdate = update;
            if (update is null)
            {
                SetStatus($"Up to date (v{VersionText}).");
                ShowMessage(
                    owner,
                    $"t3quota {VersionText} is the latest version.",
                    "t3quota Updates",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            SetStatus($"Update available: {update.Tag}");

            var managerCommand = ReleaseUpdater.PackageManagerCommand(InstallOrigin);
            if (managerCommand is not null)
            {
                var result = ShowMessage(
                    owner,
                    $"t3quota {update.Tag} is available (you have v{VersionText}).\n\n" +
                    $"Because t3quota was installed via {InstallOrigin}, update it with:\n{managerCommand}\n\n" +
                    "Click Yes to copy the command to your clipboard, or No to open the Releases page.",
                    "Update Available",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Information);
                if (result == MessageBoxResult.Yes)
                {
                    try { Clipboard.SetText(managerCommand); } catch { /* Clipboard may be locked. */ }
                }
                else if (result == MessageBoxResult.No)
                {
                    OpenUrl(update.ReleasePageUrl);
                }
                return;
            }

            var prompt = $"t3quota {update.Tag} is available (you have v{VersionText}).\n\n" +
                         "Download, check its SHA-256 checksum, install, and relaunch now?";
            var choice = ShowMessage(
                owner,
                prompt,
                "Update Available",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (choice != MessageBoxResult.Yes || _lifetime.IsCancellationRequested)
                return;

            quittingForUpdate = await DownloadAndInstallAsync(update, owner);
        }
        finally
        {
            if (!quittingForUpdate)
                SetState(busy: false, status: _statusText);
        }
    }

    private async Task<bool> DownloadAndInstallAsync(ReleaseUpdateInfo update, Window? owner)
    {
        var currentExe = Environment.ProcessPath;
        var installDir = string.IsNullOrWhiteSpace(currentExe) ? null : Path.GetDirectoryName(currentExe);
        if (string.IsNullOrWhiteSpace(currentExe)
            || !File.Exists(currentExe)
            || !string.Equals(Path.GetFileName(currentExe), "t3quota.exe", StringComparison.OrdinalIgnoreCase)
            || !CanWriteDirectory(installDir))
        {
            var open = ShowMessage(
                owner,
                "This copy of t3quota is in a folder that cannot be updated in place. Open the Releases page to download the update?",
                "t3quota Updates",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (open == MessageBoxResult.Yes)
                OpenUrl(update.ReleasePageUrl);
            return false;
        }

        SetStatus($"Downloading {update.Tag}...");
        var progress = new Progress<double>(fraction =>
        {
            var pct = (int)Math.Round(Math.Clamp(fraction, 0.0, 1.0) * 100.0);
            SetStatus($"Downloading {update.Tag}... {pct}%");
        });

        StagedUpdate staged;
        try
        {
            staged = await ReleaseUpdater.DownloadAndStageAsync(
                update,
                CurrentVersion,
                progress,
                cancellationToken: _lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            SetStatus($"Update available: {update.Tag}");
            return false;
        }
        catch (Exception ex)
        {
            SetStatus("Update download failed.");
            var open = ShowMessage(
                owner,
                $"Could not download or verify {update.Tag}.\n\n{ex.Message}\n\nOpen the Releases page instead?",
                "t3quota Updates",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (open == MessageBoxResult.Yes)
                OpenUrl(update.ReleasePageUrl);
            return false;
        }

        if (_lifetime.IsCancellationRequested)
        {
            TryDeleteStageDir(staged.StageDirectory);
            return false;
        }

        SetStatus($"Installing {update.Tag}...");
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = staged.ExecutablePath,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("--apply-update");
            startInfo.ArgumentList.Add("--pid");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(currentExe);
            startInfo.ArgumentList.Add("--stage");
            startInfo.ArgumentList.Add(staged.StageDirectory);
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            TryDeleteStageDir(staged.StageDirectory);
            SetStatus("Could not launch updater.");
            ShowMessage(
                owner,
                $"Could not start the verified update installer.\n\n{ex.Message}",
                "t3quota Updates",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        _quitForUpdate();
        return true;
    }

    private async Task RunBackgroundCheckAsync(TimeSpan initialDelay, CancellationToken cancellationToken)
    {
        try
        {
            if (!_settingsStore.Load().CheckForUpdatesAutomatically)
                return;

            var lastCheck = _settingsStore.GetLastUpdateCheckUtc();
            _lastKnownCheckUtc = lastCheck;
            if (lastCheck.HasValue && DateTimeOffset.UtcNow - lastCheck.Value < ReleaseUpdater.BackgroundCheckInterval)
                return;

            if (initialDelay > TimeSpan.Zero)
                await Task.Delay(initialDelay, cancellationToken);
            if (!_settingsStore.Load().CheckForUpdatesAutomatically || _isBusy)
                return;

            var update = await ReleaseUpdater.CheckLatestAsync(
                CurrentVersion,
                RuntimeInformation.OSArchitecture,
                CurrentIsPrerelease,
                cancellationToken: cancellationToken);
            var checkedAt = DateTimeOffset.UtcNow;
            _lastKnownCheckUtc = checkedAt;
            _settingsStore.RecordUpdateCheckUtc(checkedAt);
            if (update is null || _isBusy)
                return;

            // Resumed on the UI thread: the check starts from the dispatcher and awaits without ConfigureAwait(false).
            _availableUpdate = update;
            SetStatus($"Update available: {update.Tag}");
            _onBackgroundUpdateFound(update);
        }
        catch
        {
            // Back off for an hour before retrying a failed background check so ticks don't hammer GitHub while offline.
            _lastKnownCheckUtc = DateTimeOffset.UtcNow - ReleaseUpdater.BackgroundCheckInterval + TimeSpan.FromHours(1);
        }
        finally
        {
            _backgroundCheckInFlight = false;
        }
    }

    private void SetState(bool busy, string status)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => SetState(busy, status));
            return;
        }
        _isBusy = busy;
        _statusText = status;
        StateChanged?.Invoke();
    }

    private void SetStatus(string status)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => SetStatus(status));
            return;
        }
        _statusText = status;
        StateChanged?.Invoke();
    }

    private static bool CanWriteDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return false;

        var probe = Path.Combine(directory, $".t3quota-write-test-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            return false;
        }
    }

    private static MessageBoxResult ShowMessage(
        Window? owner,
        string text,
        string caption,
        MessageBoxButton buttons,
        MessageBoxImage icon)
    {
        return owner is { IsVisible: true }
            ? MessageBox.Show(owner, text, caption, buttons, icon)
            : MessageBox.Show(text, caption, buttons, icon);
    }

    public static void OpenUrl(Uri url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Best effort browser open.
        }
    }

    /// <summary>Runs inside the staged new executable to wait for the old instance, atomically replace the binary, and relaunch.</summary>
    public static int ApplyStagedUpdate(string[] args)
    {
        var pidText = GetFlagValue(args, "--pid");
        var targetPath = GetFlagValue(args, "--target");
        var stageDir = GetFlagValue(args, "--stage");
        var currentExe = Environment.ProcessPath;

        if (!int.TryParse(pidText, out var pid) || pid <= 0
            || string.IsNullOrWhiteSpace(targetPath)
            || !File.Exists(targetPath)
            || !string.Equals(Path.GetFileName(targetPath), "t3quota.exe", StringComparison.OrdinalIgnoreCase)
            || !ReleaseUpdater.IsSafeCleanupDirectory(stageDir)
            || string.IsNullOrWhiteSpace(currentExe)
            || !File.Exists(currentExe))
        {
            return 1;
        }

        var fullStage = Path.GetFullPath(stageDir!)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullCurrent = Path.GetFullPath(currentExe);
        if (!string.Equals(Path.GetDirectoryName(fullCurrent), fullStage, StringComparison.OrdinalIgnoreCase))
            return 1;

        try
        {
            using var previous = Process.GetProcessById(pid);
            if (!previous.WaitForExit(15_000))
            {
                ShowUpdateFailure("Timed out waiting for the previous t3quota process to exit.");
                return 1;
            }
        }
        catch (ArgumentException)
        {
            // Process already exited.
        }
        catch (InvalidOperationException)
        {
            // Process already exited.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The PID was reused by a process this user can't wait on, so the old t3quota is gone.
        }

        var fullTarget = Path.GetFullPath(targetPath);
        var backupPath = fullTarget + ".old";
        var candidatePath = fullTarget + ".new";

        // Stage and flush the replacement beside the live binary so File.Replace is an atomic same-volume swap.
        try
        {
            using var source = File.OpenRead(fullCurrent);
            using var destination = new FileStream(candidatePath, FileMode.Create, FileAccess.Write, FileShare.None);
            source.CopyTo(destination);
            destination.Flush(flushToDisk: true);
        }
        catch (Exception ex)
        {
            TryDeleteFile(candidatePath);
            TryRelaunch(fullTarget);
            ShowUpdateFailure($"Could not stage the new t3quota binary.\n\n{ex.Message}");
            return 1;
        }

        var replaced = false;
        var anotherInstanceStarted = false;
        Exception? lastError = null;
        using (var handoffMutex = new Mutex(initiallyOwned: false, Program.SingleInstanceMutexName))
        {
            var ownsMutex = false;
            try
            {
                try
                {
                    ownsMutex = handoffMutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }

                // Another t3quota started during the handoff. Leave it running rather than swapping its binary.
                if (!ownsMutex)
                {
                    anotherInstanceStarted = true;
                    lastError = new IOException("Another copy of t3quota started while the update was being installed.");
                }

                // Wait briefly for Windows to release the exiting image handle before atomically swapping.
                for (var attempt = 0; ownsMutex && attempt < 20; attempt++)
                {
                    try
                    {
                        File.Replace(candidatePath, fullTarget, backupPath, ignoreMetadataErrors: true);
                        replaced = true;
                        break;
                    }
                    catch (IOException ex)
                    {
                        lastError = ex;
                        Thread.Sleep(200);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        lastError = ex;
                        Thread.Sleep(200);
                    }
                }
            }
            finally
            {
                if (ownsMutex)
                    handoffMutex.ReleaseMutex();
            }
        }

        if (!replaced)
        {
            TryDeleteFile(candidatePath);
            if (!anotherInstanceStarted)
                TryRelaunch(fullTarget);
            ShowUpdateFailure($"Could not replace {fullTarget}.\n\n{lastError?.Message ?? "The file remained locked or read-only."}");
            return 1;
        }

        if (!TryRelaunch(fullTarget, fullStage))
        {
            RestoreBackup(backupPath, fullTarget);
            TryRelaunch(fullTarget);
            ShowUpdateFailure("The new version of t3quota could not be started, so the previous version was restored.");
            return 1;
        }

        return 0;
    }

    public static void ScheduleStageCleanup(string? stageDir)
    {
        if (!ReleaseUpdater.IsSafeCleanupDirectory(stageDir))
            return;

        var currentExe = Environment.ProcessPath;
        var backupPath = !string.IsNullOrWhiteSpace(currentExe)
            && string.Equals(Path.GetFileName(currentExe), "t3quota.exe", StringComparison.OrdinalIgnoreCase)
                ? currentExe + ".old"
                : null;

        _ = Task.Run(() =>
        {
            var stageDone = false;
            var backupDone = backupPath is null;
            for (var attempt = 0; attempt < 15 && (!stageDone || !backupDone); attempt++)
            {
                if (!stageDone)
                    stageDone = TryDeleteStageDir(stageDir!);
                if (!backupDone)
                    backupDone = TryDeleteFile(backupPath!);
                if (!stageDone || !backupDone)
                    Thread.Sleep(250);
            }
        });
    }

    private static void RestoreBackup(string backupPath, string fullTarget)
    {
        try
        {
            if (!File.Exists(backupPath))
                return;
            if (File.Exists(fullTarget))
                File.Replace(backupPath, fullTarget, null, ignoreMetadataErrors: true);
            else
                File.Move(backupPath, fullTarget, overwrite: true);
        }
        catch
        {
            // Preserve backup on disk if restore fails.
        }
    }

    private static bool TryRelaunch(string executablePath, string? cleanupStageDir = null)
    {
        try
        {
            var relaunch = new ProcessStartInfo
            {
                FileName = executablePath,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
                UseShellExecute = false
            };
            if (!string.IsNullOrEmpty(cleanupStageDir))
            {
                relaunch.ArgumentList.Add("--cleanup-update");
                relaunch.ArgumentList.Add(cleanupStageDir);
            }
            return Process.Start(relaunch) is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void ShowUpdateFailure(string detail)
    {
        try
        {
            MessageBox.Show(detail, "t3quota Update Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            // Best effort error notice.
        }
    }

    private static bool TryDeleteStageDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? GetFlagValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.Ordinal))
                return args[i + 1];
        }
        return null;
    }
}
