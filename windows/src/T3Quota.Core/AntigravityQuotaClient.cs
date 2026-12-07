using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace T3Quota.Core;

public sealed partial class AntigravityQuotaClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] StrippedEnvironmentKeys =
    [
        "GEMINI_API_KEY",
        "GOOGLE_API_KEY",
        "GOOGLE_APPLICATION_CREDENTIALS",
        "SSH_CONNECTION",
        "SSH_CLIENT",
        "SSH_TTY"
    ];

    private static readonly HashSet<string> AllowedExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "antigravity",
        "agy",
        "antigravity.exe",
        "agy.exe",
        "antigravity.cmd",
        "agy.cmd",
        "antigravity.bat",
        "agy.bat"
    };

    private static readonly IReadOnlyDictionary<string, string> SharedWindowIds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["5h"] = "gemini-5h",
            ["weekly"] = "gemini-weekly"
        };

    private sealed class RuntimeRelease
    {
        [JsonPropertyName("releaseId")]
        public string? ReleaseId { get; set; }
    }

    private sealed class RuntimeInstall
    {
        public sealed class ExecutableInfo
        {
            [JsonPropertyName("name")]
            public string? Name { get; set; }
        }

        [JsonPropertyName("executable")]
        public ExecutableInfo? Executable { get; set; }

        [JsonPropertyName("version")]
        public string? Version { get; set; }
    }

    private sealed class AntigravityOutput
    {
        public sealed class CommandInfo
        {
            public sealed class PayloadInfo
            {
                public sealed class GroupInfo
                {
                    public sealed class BucketInfo
                    {
                        [JsonPropertyName("id")]
                        public string? Id { get; set; }

                        [JsonPropertyName("disabled")]
                        public bool? Disabled { get; set; }

                        [JsonPropertyName("window")]
                        public string? Window { get; set; }

                        [JsonPropertyName("remaining_fraction")]
                        public double? RemainingFraction { get; set; }

                        [JsonPropertyName("reset_time")]
                        public string? ResetTime { get; set; }
                    }

                    [JsonPropertyName("name")]
                    public string? Name { get; set; }

                    [JsonPropertyName("buckets")]
                    public List<BucketInfo>? Buckets { get; set; }
                }

                [JsonPropertyName("groups")]
                public List<GroupInfo>? Groups { get; set; }
            }

            [JsonPropertyName("data")]
            public PayloadInfo? Data { get; set; }
        }

        [JsonPropertyName("num_turns")]
        public int? NumTurns { get; set; }

        [JsonPropertyName("command")]
        public CommandInfo? Command { get; set; }
    }

    [GeneratedRegex("^[a-f0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseIdRegex();

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    private const string FailedMessage = "Antigravity couldn’t report Gemini quota. Check that you’re signed in and retry.";

    /// <summary>Which <c>agy</c> to run, and with which home folder (null keeps Antigravity's default).</summary>
    public sealed record Launch(string Executable, string? Home);

    public Snapshot FetchQuota(T3Installation installation, CancellationToken cancellationToken = default) =>
        FetchQuota(new ReaderContext(installation), cancellationToken);

    /// <summary>
    /// Antigravity keeps its Google sign-in in the system credential store, not in its home folder, so any
    /// <c>agy</c> can report quota. With one Google account in T3, keep using T3's runtime and that account's
    /// profile. Otherwise use a standalone <c>agy</c> (or T3's binary) with Antigravity's own default home.
    /// </summary>
    public Snapshot FetchQuota(ReaderContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var launch = Plan(context);
        var stdout = RunAntigravityUsage(launch, cancellationToken);
        return ParseUsageOutput(stdout, DateTimeOffset.Now);
    }

    public static Launch Plan(ReaderContext context)
    {
        var installation = context.Installation;
        var accounts = installation.AvailableInstances(Provider.Gemini);
        if (accounts.Count > 1)
            throw new LimitsUnavailableException("Gemini quota requires a single Google sign-in in T3.");
        var standalone = context.FindExecutable("agy", "antigravity");

        if (accounts.Count == 1)
        {
            var profileDir = Path.Combine(installation.Root, "userdata", "providers", "antigravity",
                ComputeSha256Hex(accounts[0].InstanceId!));
            if (!Directory.Exists(profileDir))
                throw new LimitsUnavailableException("Sign in to Antigravity in T3 first.");
            try
            {
                return new Launch(ResolveT3Runtime(installation.Root), profileDir);
            }
            catch (LimitsUnavailableException) when (standalone is not null)
            {
                return new Launch(standalone, profileDir);
            }
        }

        string? t3Runtime = null;
        try { t3Runtime = ResolveT3Runtime(installation.Root); } catch (LimitsUnavailableException) { }
        var executable = standalone ?? t3Runtime
            ?? throw new LimitsUnavailableException("Install the Antigravity CLI (agy) or T3 Code to check Gemini quota.");
        return new Launch(executable, null);
    }

    /// <summary>T3's managed runtime, validated against the release T3 marked active.</summary>
    public static string ResolveT3Runtime(string t3Root)
    {
        var runtimeDir = ResolveRuntimeDirectory(t3Root);

        RuntimeRelease? active;
        try
        {
            var activeJson = File.ReadAllText(Path.Combine(runtimeDir, "active.json"));
            active = JsonSerializer.Deserialize<RuntimeRelease>(activeJson, JsonOptions);
        }
        catch
        {
            throw new LimitsUnavailableException("T3's Antigravity runtime could not be identified.");
        }

        if (active?.ReleaseId is null || !ReleaseIdRegex().IsMatch(active.ReleaseId))
            throw new LimitsUnavailableException("T3's Antigravity runtime could not be identified.");

        var releaseDir = Path.Combine(runtimeDir, "versions", active.ReleaseId);
        RuntimeInstall? install;
        try
        {
            var installJson = File.ReadAllText(Path.Combine(releaseDir, ".install-complete.json"));
            install = JsonSerializer.Deserialize<RuntimeInstall>(installJson, JsonOptions);
        }
        catch
        {
            throw new LimitsUnavailableException("Update Antigravity in T3 to check quota.");
        }

        var execName = install?.Executable?.Name;
        if (install?.Version is null
            || execName is null
            || CompareNumericVersions(install.Version, "1.1.11") < 0
            || !IsAllowedExecutableName(execName))
        {
            throw new LimitsUnavailableException("Update Antigravity in T3 to check quota.");
        }

        return ResolveExecutablePath(releaseDir, execName)
            ?? throw new LimitsUnavailableException("Update Antigravity in T3 to check quota.");
    }

    public static Snapshot ParseUsageOutput(string json, DateTimeOffset checkedAt)
    {
        AntigravityOutput? result;
        try
        {
            result = JsonSerializer.Deserialize<AntigravityOutput>(json, JsonOptions);
        }
        catch
        {
            throw new LimitsUnavailableException("Antigravity did not return Gemini quota.");
        }

        var groups = result?.Command?.Data?.Groups;
        if (result?.NumTurns != 0 || groups is null)
            throw new LimitsUnavailableException("Antigravity did not return Gemini quota.");

        var shared = groups.FirstOrDefault(group =>
                group.Buckets is not null
                && group.Buckets.Any(b => b.Id is not null && SharedWindowIds.Values.Contains(b.Id)))
            ?? groups.FirstOrDefault(group =>
                string.Equals(group.Name, "Gemini Models", StringComparison.OrdinalIgnoreCase));

        if (shared?.Buckets is null)
            throw new LimitsUnavailableException("Antigravity did not return Gemini quota.");

        var limits = new List<Limit>();
        foreach (var window in new[] { "5h", "weekly" })
        {
            var eligible = shared.Buckets
                .Where(b =>
                    string.Equals(b.Window, window, StringComparison.Ordinal)
                    && b.Disabled != true
                    && b.RemainingFraction is >= 0.0 and <= 1.0)
                .ToList();

            var bucket = eligible.FirstOrDefault(b =>
                    string.Equals(b.Id, SharedWindowIds[window], StringComparison.Ordinal))
                ?? eligible.FirstOrDefault();

            if (bucket?.RemainingFraction is null)
                continue;

            var parsedReset = TextHelpers.ParseIso8601(bucket.ResetTime);
            DateTimeOffset? resets = parsedReset.HasValue && parsedReset.Value.ToUnixTimeMilliseconds() > 0
                ? parsedReset
                : null;

            limits.Add(new Limit(
                window,
                window == "5h" ? "5-hour limit" : "Weekly",
                bucket.RemainingFraction.Value * 100.0,
                resets));
        }

        if (limits.Count == 0)
            throw new LimitsUnavailableException("Antigravity reported no quota windows.");

        return new Snapshot(checkedAt, limits);
    }

    public static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static int CompareNumericVersions(string left, string right)
    {
        var leftParts = ExtractNumericParts(left);
        var rightParts = ExtractNumericParts(right);
        var count = Math.Max(leftParts.Count, rightParts.Count);
        for (var i = 0; i < count; i++)
        {
            var a = i < leftParts.Count ? leftParts[i] : 0;
            var b = i < rightParts.Count ? rightParts[i] : 0;
            var cmp = a.CompareTo(b);
            if (cmp != 0)
                return cmp;
        }
        return 0;
    }

    private static List<int> ExtractNumericParts(string version)
    {
        var core = version.Split(['-', '+'], 2)[0];
        var parts = core.Split('.');
        var numbers = new List<int>(parts.Length);
        foreach (var part in parts)
        {
            if (int.TryParse(part, out var n))
                numbers.Add(n);
            else
                numbers.Add(0);
        }
        return numbers;
    }

    private static bool IsAllowedExecutableName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (!string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            return false;

        return AllowedExecutables.Contains(name);
    }

    private static string? ResolveExecutablePath(string releaseDir, string executableName)
    {
        var direct = Path.Combine(releaseDir, executableName);
        if (File.Exists(direct))
            return direct;

        if (OperatingSystem.IsWindows() && !Path.HasExtension(executableName))
        {
            foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
            {
                var candidate = direct + ext;
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static string ResolveRuntimeDirectory(string t3Root)
    {
        var baseDir = Path.Combine(t3Root, "tools", "antigravity-acp");
        var candidates = GetPlatformCandidates();

        foreach (var candidate in candidates)
        {
            var path = Path.Combine(baseDir, candidate);
            if (File.Exists(Path.Combine(path, "active.json")))
                return path;
        }

        return Path.Combine(baseDir, candidates[0]);
    }

    public static IReadOnlyList<string> GetPlatformCandidates()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
        {
            return arch == Architecture.Arm64
                ? new[] { "win32-arm64", "win32-x64" }
                : new[] { "win32-x64" };
        }

        if (OperatingSystem.IsMacOS())
        {
            return arch == Architecture.Arm64
                ? new[] { "darwin-arm64" }
                : new[] { "darwin-x64" };
        }

        return arch == Architecture.Arm64
            ? new[] { "linux-arm64" }
            : new[] { "linux-x64" };
    }

    private string RunAntigravityUsage(Launch launch, CancellationToken cancellationToken)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"t3quota-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var nullLogPath = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            System.Diagnostics.ProcessStartInfo startInfo;
            try
            {
                startInfo = ProcessLauncher.Create(launch.Executable,
                    ["--print", "/usage", "--output-format", "json", "--print-timeout", "15s", "--log-file", nullLogPath],
                    tempDir);
            }
            catch (LimitsUnavailableException)
            {
                throw new LimitsUnavailableException("Update Antigravity in T3 to check quota.");
            }

            RemoveEnvironmentKeysCaseInsensitive(startInfo.Environment, StrippedEnvironmentKeys);
            if (launch.Home is not null)
                startInfo.Environment["GEMINI_HOME"] = launch.Home;
            startInfo.Environment["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true";

            using var process = Process.Start(startInfo)
                ?? throw new LimitsUnavailableException(FailedMessage);

            try
            {
                process.StandardInput.Close();
            }
            catch
            {
                // Ignore if already closed.
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(Timeout);

            var stdoutTask = process.StandardOutput.ReadToEndAsync(linkedCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(linkedCts.Token);

            string stdout;
            try
            {
                Task.WhenAll(process.WaitForExitAsync(linkedCts.Token), stdoutTask, stderrTask)
                    .WaitAsync(linkedCts.Token)
                    .GetAwaiter()
                    .GetResult();
                stdout = stdoutTask.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                if (cancellationToken.IsCancellationRequested)
                    throw;
                throw new LimitsUnavailableException("Antigravity took too long to report Gemini quota.");
            }

            if (process.ExitCode != 0)
                throw new LimitsUnavailableException(FailedMessage);

            return stdout;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Best effort temp directory cleanup.
            }
        }
    }

    private static void RemoveEnvironmentKeysCaseInsensitive(
        IDictionary<string, string?> environment,
        IEnumerable<string> keysToRemove)
    {
        var removeSet = new HashSet<string>(keysToRemove, StringComparer.OrdinalIgnoreCase);
        var matchingKeys = environment.Keys
            .Where(k => removeSet.Contains(k))
            .ToList();

        foreach (var key in matchingKeys)
            environment.Remove(key);
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Process may have exited concurrently.
        }
    }
}
