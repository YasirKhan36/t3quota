namespace T3Quota.Core;

public sealed record CheckOptions(
    string? SettingsPath = null,
    string? T3HomeOverride = null,
    IReadOnlyList<Provider>? HiddenProvidersOverride = null,
    IReadOnlyDictionary<Provider, string?>? InstanceOverrides = null,
    bool? CheckProvidersDirectly = null);

public static class QuotaDiagnostics
{
    public static CheckOptions ParseCheckOptions(string[] args)
    {
        string? settingsPath = null;
        string? t3Home = null;
        List<Provider>? hiddenProviders = null;
        Dictionary<Provider, string?>? instances = null;
        bool? direct = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--settings-path" && i + 1 < args.Length)
            {
                settingsPath = args[++i];
            }
            else if (arg == "--t3-home" && i + 1 < args.Length)
            {
                t3Home = args[++i];
            }
            else if (arg == "--hidden-providers" && i + 1 < args.Length)
            {
                hiddenProviders = [];
                var raw = args[++i];
                foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (ProviderExtensions.TryParse(token, out var provider))
                        hiddenProviders.Add(provider);
                }
            }
            else if (arg == "--no-direct")
            {
                direct = false;
            }
            else if (arg == "--instance" && i + 1 < args.Length)
            {
                var spec = args[++i];
                var sep = spec.IndexOf('=');
                if (sep > 0)
                {
                    var providerName = spec[..sep];
                    var instanceId = TextHelpers.NonEmpty(spec[(sep + 1)..]);
                    if (ProviderExtensions.TryParse(providerName, out var provider))
                    {
                        instances ??= [];
                        instances[provider] = instanceId;
                    }
                }
            }
        }

        return new CheckOptions(settingsPath, t3Home, hiddenProviders, instances, direct);
    }

    public static int RunCheck(
        TextWriter output,
        CheckOptions? options = null,
        AntigravityQuotaClient? geminiClient = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        var envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var store = new SettingsStore(options?.SettingsPath);
        var settings = store.Load();

        var envHome = TextHelpers.NonEmpty(envLookup("T3CODE_HOME"));
        if (envHome is not null)
            settings.T3Home = envHome;

        if (options?.T3HomeOverride is not null)
            settings.T3Home = TextHelpers.NonEmpty(options.T3HomeOverride);

        if (options?.HiddenProvidersOverride is not null)
            settings.HiddenProviders = [.. options.HiddenProvidersOverride];

        if (options?.InstanceOverrides is not null)
        {
            foreach (var (provider, instanceId) in options.InstanceOverrides)
            {
                if (instanceId is null)
                    settings.Instances.Remove(provider);
                else
                    settings.Instances[provider] = instanceId;
            }
        }

        if (options?.CheckProvidersDirectly is { } directOverride)
            settings.CheckProvidersDirectly = directOverride;

        var installation = new T3Installation(settings, envLookup);
        var context = new ReaderContext(installation, envLookup);
        var readers = new Dictionary<Provider, ILiveReader>(LiveReaders.Standard)
        {
            [Provider.Gemini] = new GeminiReader(geminiClient)
        };
        var unavailable = false;

        foreach (var provider in installation.Providers)
        {
            if (settings.HiddenProviders.Contains(provider))
            {
                output.WriteLine($"{provider.DisplayName()}: hidden");
                continue;
            }

            // Same rule as the app: Gemini is always checked live; others follow the setting and pinned accounts.
            string? liveProblem = null;
            if (LiveReaders.IsLive(provider, settings, readers))
            {
                try
                {
                    var snapshot = readers[provider].FetchAsync(context, CancellationToken.None).GetAwaiter().GetResult();
                    output.WriteLine($"{provider.DisplayName()}: {Describe(snapshot)}{(provider.ReadsT3Cache() ? " (direct)" : "")}");
                    continue;
                }
                catch (LimitsUnavailableException ex)
                {
                    liveProblem = ex.Message;
                }
                catch
                {
                    liveProblem = "Direct check failed.";
                }
            }

            if (!provider.ReadsT3Cache())
            {
                unavailable = true;
                output.WriteLine($"{provider.DisplayName()}: {liveProblem ?? "Quota data could not be read."}");
                continue;
            }

            try
            {
                var snapshot = installation.CachedQuota(provider);
                var note = liveProblem is null ? "" : $" (T3 Code; direct check failed: {liveProblem})";
                output.WriteLine($"{provider.DisplayName()}: {Describe(snapshot)}{note}");
            }
            catch (LimitsUnavailableException ex)
            {
                unavailable = true;
                output.WriteLine($"{provider.DisplayName()}: {liveProblem ?? ex.Message}");
            }
            catch
            {
                unavailable = true;
                output.WriteLine($"{provider.DisplayName()}: {liveProblem ?? "Quota data could not be read."}");
            }
        }

        return unavailable ? 1 : 0;
    }

    private static string Describe(Snapshot snapshot)
    {
        var count = snapshot.Limits.Count;
        return $"{count} quota {(count == 1 ? "window" : "windows")}";
    }
}
