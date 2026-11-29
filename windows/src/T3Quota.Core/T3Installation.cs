using System.Text.Json;

namespace T3Quota.Core;

public sealed class T3Installation
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public string Root { get; }
    public IReadOnlyList<T3Cache> Caches { get; }
    public WidgetSettings Settings { get; }

    public T3Installation(
        WidgetSettings? settings = null,
        Func<string, string?>? getEnvironmentVariable = null,
        string? userProfileDirectory = null)
    {
        Settings = settings ?? new SettingsStore().Load();
        var envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var home = TextHelpers.NonEmpty(userProfileDirectory)
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var overridePath = TextHelpers.NonEmpty(Settings.T3Home)
            ?? TextHelpers.NonEmpty(envLookup("T3CODE_HOME"));

        if (overridePath is not null)
        {
            Root = ExpandPath(overridePath, home);
        }
        else
        {
            Root = Path.Combine(home, ".t3");
        }

        Caches = LoadCaches(Path.Combine(Root, "caches"));
    }

    public bool HasCachesDirectory => Directory.Exists(Path.Combine(Root, "caches"));

    public IReadOnlyList<Provider> Providers
    {
        get
        {
            var enabledDrivers = Caches
                .Where(c => c.Enabled && !string.IsNullOrEmpty(c.Driver))
                .Select(c => c.Driver!)
                .ToHashSet(StringComparer.Ordinal);

            return ProviderExtensions.All
                .Where(p => p.ShowByDefault() || enabledDrivers.Contains(p.Driver()))
                .ToList();
        }
    }

    public IReadOnlyList<T3Cache> AvailableInstances(Provider provider)
    {
        var driver = provider.Driver();
        return Caches
            .Where(c =>
                c.Enabled
                && string.Equals(c.Driver, driver, StringComparison.Ordinal)
                && string.Equals(c.Auth?.Status, "authenticated", StringComparison.Ordinal)
                && (provider == Provider.Gemini
                    ? string.Equals(c.Auth?.Type, "oauth-personal", StringComparison.Ordinal)
                    : c.ToSnapshot() is not null))
            .ToList();
    }

    public Snapshot CachedQuota(Provider provider)
    {
        var candidates = SelectedInstances(provider);
        Snapshot? latest = null;
        foreach (var candidate in candidates)
        {
            var snapshot = candidate.ToSnapshot();
            if (snapshot is not null && (latest is null || snapshot.Checked > latest.Checked))
            {
                latest = snapshot;
            }
        }

        if (latest is not null)
            return latest;

        if (Settings.Instances.ContainsKey(provider))
            throw new LimitsUnavailableException($"Selected {provider.DisplayName()} instance has no quota data.");

        throw new LimitsUnavailableException("T3 has no recent quota data.");
    }

    public string GeminiInstance()
    {
        var accounts = AvailableInstances(Provider.Gemini);
        if (accounts.Count > 1)
            throw new LimitsUnavailableException("Gemini quota requires a single Google sign-in in T3.");

        if (accounts.Count == 0)
            throw new LimitsUnavailableException("Sign in to Antigravity with a Google account in T3.");

        return accounts[0].InstanceId!;
    }

    private IReadOnlyList<T3Cache> SelectedInstances(Provider provider)
    {
        var candidates = AvailableInstances(provider);
        if (!Settings.Instances.TryGetValue(provider, out var selected))
            return candidates;

        return candidates
            .Where(c => string.Equals(c.InstanceId, selected, StringComparison.Ordinal))
            .ToList();
    }

    private static string ExpandPath(string rawPath, string userProfile)
    {
        var expanded = rawPath;
        if (expanded == "~")
        {
            expanded = userProfile;
        }
        else if (expanded.StartsWith("~/", StringComparison.Ordinal)
            || expanded.StartsWith("~\\", StringComparison.Ordinal))
        {
            expanded = Path.Combine(userProfile, expanded[2..]);
        }

        expanded = Environment.ExpandEnvironmentVariables(expanded);
        try
        {
            return Path.GetFullPath(expanded);
        }
        catch
        {
            return expanded;
        }
    }

    private static IReadOnlyList<T3Cache> LoadCaches(string cacheDirectory)
    {
        if (!Directory.Exists(cacheDirectory))
            return [];

        var results = new List<T3Cache>();
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(cacheDirectory, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch
        {
            return [];
        }

        foreach (var file in files)
        {
            try
            {
                var fileName = Path.GetFileName(file);
                if (fileName.StartsWith('.'))
                    continue;

                var attributes = File.GetAttributes(file);
                if ((attributes & FileAttributes.Hidden) != 0)
                    continue;

                var json = File.ReadAllText(file);
                var cache = JsonSerializer.Deserialize<T3Cache>(json, JsonOptions);
                var expectedId = Path.GetFileNameWithoutExtension(file);
                if (cache is null
                    || string.IsNullOrEmpty(cache.InstanceId)
                    || string.IsNullOrEmpty(cache.Driver)
                    || !string.Equals(cache.InstanceId, expectedId, StringComparison.Ordinal))
                {
                    continue;
                }

                results.Add(cache);
            }
            catch
            {
                // Ignore unreadable or invalid cache files.
            }
        }

        results.Sort((a, b) => StringComparer.Ordinal.Compare(a.InstanceId, b.InstanceId));
        return results;
    }
}
