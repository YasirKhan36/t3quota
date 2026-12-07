namespace T3Quota.Core;

public sealed class T3Installation
{
    public string Root { get; }
    public IReadOnlyList<T3Cache> Caches { get; }
    /// <summary>Instance ids whose cache file exists but could not be read this time (for example mid-write).</summary>
    public IReadOnlySet<string> Unreadable { get; }
    public WidgetSettings Settings { get; }
    public string CacheDirectory => Path.Combine(Root, "caches");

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

        (Caches, Unreadable) = LoadCaches(Path.Combine(Root, "caches"));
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

    /// <summary>Signed-in instances that can report quota, used to populate the account picker.</summary>
    public IReadOnlyList<T3Cache> AvailableInstances(Provider provider)
    {
        var driver = provider.Driver();
        return Caches
            .Where(c =>
                c.IsSignedIn
                && string.Equals(c.Driver, driver, StringComparison.Ordinal)
                && (provider == Provider.Gemini
                    ? string.Equals(c.Auth?.Type, "oauth-personal", StringComparison.Ordinal)
                    : c.ToSnapshot() is not null))
            .ToList();
    }

    /// <summary>
    /// The numbers for the single instance the widget shows. A pinned instance is used as-is. Otherwise the
    /// choice is stable: T3's default instance (named after the driver) when it has data, then the first by
    /// name. It never hops between accounts depending on which one T3 checked most recently.
    /// </summary>
    public Snapshot CachedQuota(Provider provider)
    {
        var driver = provider.Driver();
        var signedIn = Caches
            .Where(c => c.IsSignedIn && string.Equals(c.Driver, driver, StringComparison.Ordinal))
            .ToList();

        if (Settings.Instances.TryGetValue(provider, out var selected))
        {
            var pinned = signedIn.FirstOrDefault(c => string.Equals(c.InstanceId, selected, StringComparison.Ordinal))?.ToSnapshot();
            return pinned ?? throw new LimitsUnavailableException($"Selected {provider.DisplayName()} instance has no quota data.");
        }

        var withData = signedIn.Where(c => c.ToSnapshot() is not null).ToList();
        var preferred = withData.FirstOrDefault(c => string.Equals(c.InstanceId, driver, StringComparison.Ordinal))
            ?? withData.FirstOrDefault();
        if (preferred?.ToSnapshot() is { } snapshot)
            return snapshot;

        if (signedIn.Select(c => c.UnavailableMessage).FirstOrDefault(m => m is not null) is { } reason)
            throw new LimitsUnavailableException(reason);
        if (signedIn.Count == 0)
            throw new LimitsUnavailableException($"Sign in to {provider.DisplayName()} in T3 to see quota.");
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

    private static (IReadOnlyList<T3Cache>, IReadOnlySet<string>) LoadCaches(string cacheDirectory)
    {
        var unreadable = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(cacheDirectory))
            return ([], unreadable);

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(cacheDirectory, "*.json", SearchOption.TopDirectoryOnly).ToList();
        }
        catch
        {
            return ([], unreadable);
        }

        var results = new List<T3Cache>();
        foreach (var file in files)
        {
            var expectedId = Path.GetFileNameWithoutExtension(file);
            try
            {
                if (Path.GetFileName(file).StartsWith('.'))
                    continue;
                if ((File.GetAttributes(file) & FileAttributes.Hidden) != 0)
                    continue;

                var cache = T3Cache.Parse(File.ReadAllText(file));
                if (cache is null || !string.Equals(cache.InstanceId, expectedId, StringComparison.Ordinal))
                    continue;
                results.Add(cache);
            }
            catch
            {
                // Caught mid-write, or not JSON. The store keeps the last good numbers for a moment.
                unreadable.Add(expectedId);
            }
        }

        results.Sort((a, b) => StringComparer.Ordinal.Compare(a.InstanceId, b.InstanceId));
        return (results, unreadable);
    }
}
