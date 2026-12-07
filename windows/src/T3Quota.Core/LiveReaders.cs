using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace T3Quota.Core;

/// <summary>
/// What a live reader gets to work with. <see cref="Installation"/> describes T3 when it is installed;
/// readers use it only to find binaries and profiles, never as a requirement unless they say so.
/// </summary>
public sealed class ReaderContext
{
    public ReaderContext(
        T3Installation installation,
        Func<string, string?>? getEnvironmentVariable = null,
        string? home = null)
    {
        Installation = installation;
        GetEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        Home = TextHelpers.NonEmpty(home) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public T3Installation Installation { get; }
    public Func<string, string?> GetEnvironmentVariable { get; }
    public string Home { get; }

    private static readonly string[] WindowsExtensions = [".exe", ".cmd", ".bat"];

    /// <summary>
    /// The first executable with one of these names on PATH or in the usual install folders.
    /// Apps started from the Start Menu can have a stale PATH, so the common folders are searched explicitly.
    /// </summary>
    public string? FindExecutable(params string[] names)
    {
        var folders = (GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (OperatingSystem.IsWindows())
        {
            var appData = GetEnvironmentVariable("APPDATA");
            var localAppData = GetEnvironmentVariable("LOCALAPPDATA");
            if (appData is not null) folders.Add(Path.Combine(appData, "npm"));
            if (localAppData is not null) folders.Add(Path.Combine(localAppData, "Microsoft", "WinGet", "Links"));
            folders.Add(Path.Combine(Home, "scoop", "shims"));
        }
        else
        {
            folders.AddRange(["/opt/homebrew/bin", "/usr/local/bin"]);
        }
        folders.Add(Path.Combine(Home, ".local", "bin"));
        folders.Add(Path.Combine(Home, ".bun", "bin"));

        foreach (var folder in folders)
        {
            foreach (var name in names)
            {
                IEnumerable<string> candidates = OperatingSystem.IsWindows()
                    ? WindowsExtensions.Select(ext => Path.Combine(folder, name + ext))
                    : new[] { Path.Combine(folder, name) };
                foreach (var candidate in candidates)
                {
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        return null;
    }
}

/// <summary>Asks one provider for its current quota.</summary>
public interface ILiveReader
{
    /// <summary>How often to check in the background.</summary>
    TimeSpan BackgroundInterval { get; }

    Task<Snapshot> FetchAsync(ReaderContext context, CancellationToken cancellationToken);
}

public static class LiveReaders
{
    public static IReadOnlyDictionary<Provider, ILiveReader> Standard { get; } = new Dictionary<Provider, ILiveReader>
    {
        [Provider.Claude] = new ClaudeReader(),
        [Provider.Codex] = new CodexReader(),
        [Provider.Gemini] = new GeminiReader()
    };

    /// <summary>
    /// Whether a provider is checked live. Gemini has no other source, so it always is. The rest follow
    /// the setting, and a pinned account uses T3 because live readers only see the default sign-in.
    /// </summary>
    public static bool IsLive(Provider provider, WidgetSettings settings, IReadOnlyDictionary<Provider, ILiveReader> readers) =>
        readers.ContainsKey(provider)
        && (!provider.ReadsT3Cache()
            || (settings.CheckProvidersDirectly && !settings.Instances.ContainsKey(provider)));

    /// <summary>Labels windows the same way whichever source they came from.</summary>
    public static string WindowLabel(int? durationMins, string fallback) => durationMins switch
    {
        300 => "5-hour limit",
        10080 => "Weekly",
        int minutes when minutes > 0 && minutes % 1440 == 0 => $"{minutes / 1440}-day limit",
        int minutes when minutes > 0 && minutes % 60 == 0 => $"{minutes / 60}-hour limit",
        _ => fallback
    };
}

/// <summary>
/// Reads Claude Code's own sign-in and asks Anthropic for usage, as Claude Code's <c>/usage</c> does.
/// The token is only read, never refreshed: refreshing rotates the refresh token and would sign Claude
/// Code out. When the token has expired, the store falls back to T3's numbers until Claude Code renews it.
/// </summary>
public sealed class ClaudeReader : ILiveReader
{
    public const string Expired = "Claude Code’s sign-in has expired. Open Claude Code to renew it.";
    private static readonly Uri Endpoint = new("https://api.anthropic.com/api/oauth/usage");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public TimeSpan BackgroundInterval => TimeSpan.FromMinutes(5);

    public async Task<Snapshot> FetchAsync(ReaderContext context, CancellationToken cancellationToken)
    {
        var (token, expiresAt) = ReadCredentials(context);
        if (expiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow)
            throw new LimitsUnavailableException(Expired);

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("anthropic-beta", "oauth-2025-04-20");
        request.Headers.UserAgent.ParseAdd("t3quota");

        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            throw new LimitsUnavailableException("Couldn’t reach Anthropic to check Claude quota.");
        }

        using (response)
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    break;
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new LimitsUnavailableException(Expired);
                case HttpStatusCode.TooManyRequests:
                    throw new LimitsUnavailableException("Anthropic asked t3quota to check less often. It will retry shortly.");
                default:
                    throw new LimitsUnavailableException($"Anthropic returned an error ({(int)response.StatusCode}) for Claude quota.");
            }
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return Parse(body, DateTimeOffset.Now);
        }
    }

    /// <summary>Claude Code keeps its sign-in in <c>.credentials.json</c> in its config folder on Windows and Linux.</summary>
    public static (string Token, DateTimeOffset? ExpiresAt) ReadCredentials(ReaderContext context)
    {
        var configDir = TextHelpers.NonEmpty(context.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"))
            ?? Path.Combine(context.Home, ".claude");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(configDir, ".credentials.json")));
            if (document.RootElement.TryGetProperty("claudeAiOauth", out var oauth)
                && Json.String(oauth, "accessToken") is { Length: > 0 } token)
            {
                var expiresAt = Json.Number(oauth, "expiresAt") is { } ms
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms)
                    : (DateTimeOffset?)null;
                return (token, expiresAt);
            }
        }
        catch
        {
            // Fall through to the sign-in message.
        }
        throw new LimitsUnavailableException("Sign in to Claude Code to see Claude quota.");
    }

    public static Snapshot Parse(string json, DateTimeOffset checkedAt)
    {
        var limits = new List<Limit>();
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            foreach (var (id, label) in new[]
            {
                ("five_hour", "5-hour limit"),
                ("seven_day", "Weekly"),
                ("seven_day_opus", "Weekly (Opus)"),
                ("seven_day_sonnet", "Weekly (Sonnet)")
            })
            {
                if (!root.TryGetProperty(id, out var window) || window.ValueKind != JsonValueKind.Object) continue;
                var used = Json.Number(window, "utilization_precise") ?? Json.Number(window, "utilization");
                if (used is null || !double.IsFinite(used.Value)) continue;
                limits.Add(new Limit(id, label, Math.Clamp(100.0 - used.Value, 0.0, 100.0),
                    TextHelpers.ParseIso8601(Json.String(window, "resets_at"))));
            }
        }
        catch (JsonException)
        {
            throw new LimitsUnavailableException("Anthropic’s response didn’t include Claude quota.");
        }
        if (limits.Count == 0)
            throw new LimitsUnavailableException("Anthropic reported no Claude quota windows.");
        return new Snapshot(checkedAt, limits);
    }
}

/// <summary>
/// Asks the Codex CLI (<c>codex app-server</c>, <c>account/rateLimits/read</c>). Codex manages its own sign-in
/// and token refresh, so t3quota never handles a ChatGPT token.
/// </summary>
public sealed class CodexReader : ILiveReader
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public TimeSpan BackgroundInterval => TimeSpan.FromMinutes(5);

    /// <summary>The first <c>codex</c> found: on PATH and the usual install folders, then T3's managed copy.</summary>
    public static string? FindExecutable(ReaderContext context)
    {
        if (context.FindExecutable("codex") is { } found) return found;
        var tools = Path.Combine(context.Installation.Root, "tools", "codex");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(tools, "active.json")));
            var version = Json.String(document.RootElement, "version");
            if (version is null || !System.Text.RegularExpressions.Regex.IsMatch(version, @"^[0-9]+(\.[0-9A-Za-z+-]+)*$"))
                return null;
            foreach (var name in OperatingSystem.IsWindows() ? new[] { "codex.exe", "codex.cmd" } : new[] { "codex" })
            {
                var candidate = Path.Combine(tools, version, "bin", name);
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch
        {
            // No T3 copy.
        }
        return null;
    }

    public async Task<Snapshot> FetchAsync(ReaderContext context, CancellationToken cancellationToken)
    {
        var executable = FindExecutable(context)
            ?? throw new LimitsUnavailableException("Install the Codex CLI or T3 Code to check Codex quota.");
        var codexHome = TextHelpers.NonEmpty(context.GetEnvironmentVariable("CODEX_HOME"))
            ?? Path.Combine(context.Home, ".codex");
        if (!File.Exists(Path.Combine(codexHome, "auth.json")))
            throw new LimitsUnavailableException("Sign in to Codex to see Codex quota.");

        var workingDirectory = Path.Combine(Path.GetTempPath(), $"t3quota-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            var startInfo = ProcessLauncher.Create(executable, ["app-server"], workingDirectory);
            startInfo.Environment["CODEX_HOME"] = codexHome;

            using var process = Process.Start(startInfo)
                ?? throw new LimitsUnavailableException("Codex stopped before reporting quota.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                foreach (var message in new JsonObject[]
                {
                    new() { ["id"] = 1, ["method"] = "initialize", ["params"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "t3quota", ["version"] = "1" } } },
                    new() { ["method"] = "initialized" },
                    new() { ["id"] = 2, ["method"] = "account/rateLimits/read" }
                })
                {
                    await process.StandardInput.WriteLineAsync(message.ToJsonString().AsMemory(), timeout.Token).ConfigureAwait(false);
                }
                await process.StandardInput.FlushAsync(timeout.Token).ConfigureAwait(false);

                while (await process.StandardOutput.ReadLineAsync(timeout.Token).ConfigureAwait(false) is { } line)
                {
                    JsonNode? node;
                    try { node = JsonNode.Parse(line); } catch (JsonException) { continue; }
                    if (node is not JsonObject obj || obj["id"]?.GetValueKind() != JsonValueKind.Number || obj["id"]!.GetValue<int>() != 2)
                        continue;
                    if (obj["error"] is not null)
                        throw new LimitsUnavailableException("Codex couldn’t read your rate limits. Check that Codex is signed in.");
                    return Parse(obj["result"], DateTimeOffset.Now);
                }
                throw new LimitsUnavailableException("Codex stopped before reporting quota.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new LimitsUnavailableException("Codex took too long to report quota.");
            }
            finally
            {
                ProcessLauncher.KillTree(process);
            }
        }
        finally
        {
            ProcessLauncher.TryDeleteDirectory(workingDirectory);
        }
    }

    public static Snapshot Parse(JsonNode? result, DateTimeOffset checkedAt)
    {
        if (result?["rateLimits"] is not JsonObject rateLimits)
            throw new LimitsUnavailableException("Codex didn’t report rate limits for this account.");

        var limits = new List<Limit>();
        foreach (var (key, fallback) in new[] { ("primary", "Session"), ("secondary", "Weekly") })
        {
            if (rateLimits[key] is not JsonObject window) continue;
            if (!TryNumber(window["usedPercent"], out var used) || !double.IsFinite(used)) continue;
            int? minutes = TryNumber(window["windowDurationMins"], out var mins) ? (int)mins : null;
            DateTimeOffset? resets = TryNumber(window["resetsAt"], out var epoch)
                ? DateTimeOffset.FromUnixTimeSeconds((long)epoch)
                : null;
            limits.Add(new Limit(key, LiveReaders.WindowLabel(minutes, fallback), Math.Clamp(100.0 - used, 0.0, 100.0), resets));
        }
        if (limits.Count == 0)
            throw new LimitsUnavailableException("Codex didn’t report rate limits for this account.");
        return new Snapshot(checkedAt, limits);
    }

    private static bool TryNumber(JsonNode? node, out double value)
    {
        value = 0;
        return node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out value);
    }
}

/// <summary>Gemini through the Antigravity CLI: standalone <c>agy</c> or T3's runtime. See <see cref="AntigravityQuotaClient"/>.</summary>
public sealed class GeminiReader(AntigravityQuotaClient? client = null) : ILiveReader
{
    private readonly AntigravityQuotaClient _client = client ?? new AntigravityQuotaClient();

    public TimeSpan BackgroundInterval => TimeSpan.FromMinutes(10);

    public Task<Snapshot> FetchAsync(ReaderContext context, CancellationToken cancellationToken) =>
        Task.Run(() => _client.FetchQuota(context, cancellationToken), cancellationToken);
}

/// <summary>Starts CLIs the same way on every platform, including npm's <c>.cmd</c> shims on Windows.</summary>
public static class ProcessLauncher
{
    public static ProcessStartInfo Create(string executable, IReadOnlyList<string> arguments, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        var isBatch = OperatingSystem.IsWindows()
            && (executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        if (isBatch)
        {
            if (executable.Contains('"') || arguments.Any(a => a.Contains('"') || a.Contains(' ')))
                throw new LimitsUnavailableException("This command-line tool can’t be started safely.");
            startInfo.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /c \"\"{executable}\" {string.Join(' ', arguments)}\"";
        }
        else
        {
            startInfo.FileName = executable;
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        }
        return startInfo;
    }

    public static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Exited concurrently.
        }
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best effort.
        }
    }
}
