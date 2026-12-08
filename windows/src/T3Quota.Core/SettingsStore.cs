using System.Text.Json;
using System.Text.Json.Serialization;

namespace T3Quota.Core;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class PersistedDocument
    {
        [JsonPropertyName("t3Home")]
        public string? T3Home { get; set; }

        [JsonPropertyName("instances")]
        public Dictionary<string, string?>? Instances { get; set; }

        [JsonPropertyName("hiddenProviders")]
        public List<string>? HiddenProviders { get; set; }

        [JsonPropertyName("appearance")]
        public string? Appearance { get; set; }

        [JsonPropertyName("monochromeAccent")]
        public bool MonochromeAccent { get; set; }

        [JsonPropertyName("checkProvidersDirectly")]
        public bool? CheckProvidersDirectly { get; set; }

        [JsonPropertyName("checkForUpdatesAutomatically")]
        public bool? CheckForUpdatesAutomatically { get; set; }

        [JsonPropertyName("lastUpdateCheckUtc")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastUpdateCheckUtc { get; set; }

        [JsonPropertyName("viewMode")]
        public string? ViewMode { get; set; }

        /// <summary>How 1.1.0 stored the compact view. Read once to migrate, never written.</summary>
        [JsonPropertyName("compactLayout")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? CompactLayout { get; set; }

        [JsonPropertyName("hasShownFlyout")]
        public bool HasShownFlyout { get; set; }
    }

    public string FilePath { get; }

    public SettingsStore(string? filePath = null)
    {
        FilePath = TextHelpers.NonEmpty(filePath)
            ?? TextHelpers.NonEmpty(Environment.GetEnvironmentVariable("T3QUOTA_SETTINGS_PATH"))
            ?? GetDefaultPath();
    }

    public static string GetDefaultPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(appData, "t3quota", "settings.json");
    }

    public WidgetSettings Load()
    {
        var doc = ReadDocument();
        var settings = new WidgetSettings
        {
            T3Home = TextHelpers.NonEmpty(doc?.T3Home),
            MonochromeAccent = doc?.MonochromeAccent ?? false,
            CheckProvidersDirectly = doc?.CheckProvidersDirectly ?? true,
            CheckForUpdatesAutomatically = doc?.CheckForUpdatesAutomatically ?? true
        };

        if (QuotaViewModeExtensions.TryParse(doc?.ViewMode, out var viewMode))
            settings.ViewMode = viewMode;
        else if (doc?.CompactLayout == true)
            settings.ViewMode = QuotaViewMode.Compact;

        if (doc?.Instances is not null)
        {
            foreach (var (key, value) in doc.Instances)
            {
                if (ProviderExtensions.TryParse(key, out var provider))
                {
                    var trimmed = TextHelpers.NonEmpty(value);
                    if (trimmed is not null)
                        settings.Instances[provider] = trimmed;
                }
            }
        }

        if (doc?.HiddenProviders is not null)
        {
            foreach (var name in doc.HiddenProviders)
            {
                if (ProviderExtensions.TryParse(name, out var provider))
                    settings.HiddenProviders.Add(provider);
            }
        }

        if (settings.HiddenProviders.Count == ProviderExtensions.All.Count)
            settings.HiddenProviders.Clear();

        if (AppearancePreferenceExtensions.TryParse(doc?.Appearance, out var appearance))
            settings.Appearance = appearance;

        return settings;
    }

    public void Save(WidgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var existing = ReadDocument();
        var doc = new PersistedDocument
        {
            T3Home = TextHelpers.NonEmpty(settings.T3Home),
            Instances = settings.Instances
                .Where(kv => TextHelpers.NonEmpty(kv.Value) is not null)
                .OrderBy(kv => kv.Key)
                .ToDictionary(kv => kv.Key.DisplayName(), kv => (string?)kv.Value.Trim()),
            HiddenProviders = settings.HiddenProviders
                .Select(p => p.DisplayName())
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList(),
            Appearance = settings.Appearance.ToStorageValue(),
            MonochromeAccent = settings.MonochromeAccent,
            CheckProvidersDirectly = settings.CheckProvidersDirectly,
            CheckForUpdatesAutomatically = settings.CheckForUpdatesAutomatically,
            LastUpdateCheckUtc = existing?.LastUpdateCheckUtc,
            ViewMode = settings.ViewMode.ToStorageValue(),
            HasShownFlyout = existing?.HasShownFlyout ?? false
        };

        WriteDocument(doc);
    }

    public bool HasShownFlyout() => ReadDocument()?.HasShownFlyout ?? false;

    public void MarkFlyoutShown()
    {
        var doc = ReadDocument() ?? new PersistedDocument();
        if (doc.HasShownFlyout) return;
        doc.HasShownFlyout = true;
        WriteDocument(doc);
    }

    public DateTimeOffset? GetLastUpdateCheckUtc() =>
        TextHelpers.ParseIso8601(ReadDocument()?.LastUpdateCheckUtc);

    public void RecordUpdateCheckUtc(DateTimeOffset checkedAtUtc)
    {
        var doc = ReadDocument() ?? new PersistedDocument();
        doc.LastUpdateCheckUtc = checkedAtUtc.ToUniversalTime().ToString("O");
        WriteDocument(doc);
    }

    private PersistedDocument? ReadDocument()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;
            var json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<PersistedDocument>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void WriteDocument(PersistedDocument doc)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(doc, JsonOptions);
        var tempPath = Path.Combine(
            directory ?? ".",
            $".settings.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best effort temp cleanup.
            }
        }
    }
}
