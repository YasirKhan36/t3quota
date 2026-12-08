using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using T3Quota.Core;

namespace T3Quota.App;

internal static class Program
{
    internal const string SingleInstanceMutexName = @"Local\t3quota.SingleInstance";
    internal const string ActivateFlyoutEventName = @"Local\t3quota.ActivateFlyout";
    internal const string OpenSettingsEventName = @"Local\t3quota.OpenSettings";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--check", StringComparer.Ordinal))
        {
            return RunCheckCli(args);
        }

        if (args.Contains("--apply-update", StringComparer.Ordinal))
        {
            return UpdateController.ApplyStagedUpdate(args);
        }

        var screenshotDir = GetArgumentValue(args, "--capture-screenshots");
        if (screenshotDir is not null)
        {
            var captureApp = new QuotaApp(openSettingsOnStartup: false, screenshotOutputDir: screenshotDir);
            return captureApp.Run();
        }

        var openSettings = args.Contains("--settings", StringComparer.Ordinal);
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            SignalExistingInstance(openSettings ? OpenSettingsEventName : ActivateFlyoutEventName);
            return 0;
        }

        var cleanupDir = GetArgumentValue(args, "--cleanup-update");
        var app = new QuotaApp(openSettings, cleanupStageDir: cleanupDir);
        return app.Run();
    }

    private static string? GetArgumentValue(string[] args, string flag)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.Ordinal))
                return args[i + 1];
        }
        return null;
    }

    private static int RunCheckCli(string[] args)
    {
        EnsureConsoleAttachedForInteractiveRun();
        var options = QuotaDiagnostics.ParseCheckOptions(args);
        var exitCode = QuotaDiagnostics.RunCheck(Console.Out, options);
        Console.Out.Flush();
        return exitCode;
    }

    private static void EnsureConsoleAttachedForInteractiveRun()
    {
        var invalidHandle = new IntPtr(-1);
        var stdout = NativeMethods.GetStdHandle(NativeMethods.STD_OUTPUT_HANDLE);
        var fileType = stdout != IntPtr.Zero && stdout != invalidHandle
            ? NativeMethods.GetFileType(stdout)
            : NativeMethods.FILE_TYPE_UNKNOWN;

        // Only attach to parent console when stdout is not already redirected (e.g. pipe or file).
        if (fileType == NativeMethods.FILE_TYPE_UNKNOWN
            && NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS))
        {
            var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
            {
                AutoFlush = true
            };
            Console.SetOut(writer);
        }
    }

    private static void SignalExistingInstance(string eventName)
    {
        try
        {
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            using var handle = EventWaitHandle.OpenExisting(eventName);
            handle.Set();
        }
        catch
        {
            // Existing instance may still be starting or exiting.
        }
    }
}
