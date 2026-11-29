namespace T3Quota.Core;

public sealed record CheckOptions(
    string? SettingsPath = null,
    string? T3HomeOverride = null,
    IReadOnlyList<Provider>? HiddenProvidersOverride = null,
    IReadOnlyDictionary<Provider, string?>? InstanceOverrides = null);

public static class QuotaDiagnostics
{
    public static CheckOptions ParseCheckOptions(string[] args)
    {
        string? settingsPath = null;
        string? t3Home = null;
        List<Provider>? hiddenProviders = null;
        Dictionary<Provider, string?>? instances = null;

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

        return new CheckOptions(settingsPath, t3Home, hiddenProviders, instances);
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

        var installation = new T3Installation(settings, envLookup);
        var client = geminiClient ?? new AntigravityQuotaClient();
        var unavailable = false;

        foreach (var provider in installation.Providers)
        {
            if (settings.HiddenProviders.Contains(provider))
            {
                output.WriteLine($"{provider.DisplayName()}: hidden");
                continue;
            }

            try
            {
                var snapshot = provider == Provider.Gemini
                    ? client.FetchQuota(installation)
                    : installation.CachedQuota(provider);
                var count = snapshot.Limits.Count;
                var unit = count == 1 ? "window" : "windows";
                output.WriteLine($"{provider.DisplayName()}: {count} quota {unit}");
            }
            catch (LimitsUnavailableException ex)
            {
                unavailable = true;
                output.WriteLine($"{provider.DisplayName()}: {ex.Message}");
            }
            catch
            {
                unavailable = true;
                output.WriteLine($"{provider.DisplayName()}: Quota data could not be read.");
            }
        }

        return unavailable ? 1 : 0;
    }
}
