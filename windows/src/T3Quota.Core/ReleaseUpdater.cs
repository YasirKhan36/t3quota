using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace T3Quota.Core;

public enum WindowsInstallOrigin
{
    Standalone,
    Scoop,
    Winget
}

public sealed record ReleaseUpdateInfo(
    string Tag,
    Version Version,
    string AssetName,
    Uri ArchiveUrl,
    Uri ChecksumsUrl,
    Uri ReleasePageUrl,
    string? ReleaseNotes);

public sealed record StagedUpdate(string StageDirectory, string ExecutablePath);

/// <summary>Checks GitHub Releases for newer stable t3quota versions and verifies downloads against SHA256SUMS.txt.</summary>
public static partial class ReleaseUpdater
{
    public const string Repo = "YasirKhan36/t3quota";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{Repo}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{Repo}/releases/latest";
    public const string StageDirectoryPrefix = "t3quota-update-";
    public static readonly TimeSpan BackgroundCheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan DownloadReadTimeout = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan DownloadTotalTimeout = TimeSpan.FromMinutes(5);

    [GeneratedRegex(@"^v?([0-9]+)\.([0-9]+)\.([0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StableVersionPattern();

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumLinePattern();

    /// <summary>Parses a stable major.minor.patch version (with optional leading "v"); returns null for prereleases or invalid text.</summary>
    public static Version? ParseReleaseVersion(string? tagOrVersion)
    {
        var trimmed = TextHelpers.NonEmpty(tagOrVersion);
        if (trimmed is null) return null;
        var match = StableVersionPattern().Match(trimmed);
        if (!match.Success) return null;
        if (!int.TryParse(match.Groups[1].Value, out var major)
            || !int.TryParse(match.Groups[2].Value, out var minor)
            || !int.TryParse(match.Groups[3].Value, out var patch))
        {
            return null;
        }
        return new Version(major, minor, patch);
    }

    public static Version NormalizeVersion(Version? version) =>
        version is null
            ? new Version(0, 0, 0)
            : new Version(Math.Max(0, version.Major), Math.Max(0, version.Minor), Math.Max(0, version.Build));

    public static bool IsPrereleaseVersion(string? informationalVersion)
    {
        var trimmed = TextHelpers.NonEmpty(informationalVersion);
        if (trimmed is null) return false;
        var plusIndex = trimmed.IndexOf('+');
        var core = plusIndex >= 0 ? trimmed[..plusIndex] : trimmed;
        return core.Contains('-');
    }

    public static WindowsInstallOrigin DetectInstallOrigin(
        string? executablePath,
        IEnumerable<string>? wingetInstallLocations = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            return WindowsInstallOrigin.Standalone;

        var direct = MatchInstallPath(executablePath);
        if (direct != WindowsInstallOrigin.Standalone)
            return direct;

        var resolvedPath = executablePath;
        try
        {
            if (File.Exists(executablePath))
            {
                var target = File.ResolveLinkTarget(executablePath, returnFinalTarget: true);
                if (target is not null && !string.IsNullOrWhiteSpace(target.FullName))
                {
                    resolvedPath = target.FullName;
                    var resolvedOrigin = MatchInstallPath(resolvedPath);
                    if (resolvedOrigin != WindowsInstallOrigin.Standalone)
                        return resolvedOrigin;
                }
            }
        }
        catch
        {
            // Ignore unreadable link metadata and fall through to directory inspection.
        }

        if (wingetInstallLocations is not null && IsInsideRegisteredDirectory(resolvedPath, wingetInstallLocations))
            return WindowsInstallOrigin.Winget;

        try
        {
            var dir = Path.GetDirectoryName(resolvedPath);
            if (!string.IsNullOrEmpty(dir)
                && File.Exists(Path.Combine(dir, "manifest.json"))
                && File.Exists(Path.Combine(dir, "install.json")))
            {
                return WindowsInstallOrigin.Scoop;
            }
        }
        catch
        {
            // Ignore filesystem probe errors.
        }

        return WindowsInstallOrigin.Standalone;
    }

    private static bool IsInsideRegisteredDirectory(string executablePath, IEnumerable<string> registeredDirectories)
    {
        var exeDir = NormalizeDirectoryPath(Path.GetDirectoryName(executablePath));
        if (exeDir is null)
            return false;

        foreach (var candidate in registeredDirectories)
        {
            var normalizedDir = NormalizeDirectoryPath(candidate);
            if (normalizedDir is null)
                continue;
            if (string.Equals(exeDir, normalizedDir, StringComparison.OrdinalIgnoreCase)
                || exeDir.StartsWith(normalizedDir + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string? NormalizeDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var trimmed = path.Trim().Replace('/', '\\');
            if (!trimmed.Contains(":\\") && !trimmed.StartsWith("\\\\", StringComparison.Ordinal))
                trimmed = Path.GetFullPath(trimmed).Replace('/', '\\');
            return trimmed.TrimEnd('\\');
        }
        catch
        {
            return null;
        }
    }

    private static WindowsInstallOrigin MatchInstallPath(string path)
    {
        var normalized = path.Replace('/', '\\');
        if (normalized.Contains(@"\scoop\apps\t3quota\", StringComparison.OrdinalIgnoreCase))
            return WindowsInstallOrigin.Scoop;
        if (normalized.Contains(@"\WinGet\Packages\YasirKhan36.t3quota", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains(@"\WinGet\Links\", StringComparison.OrdinalIgnoreCase))
            return WindowsInstallOrigin.Winget;
        return WindowsInstallOrigin.Standalone;
    }

    public static string? PackageManagerCommand(WindowsInstallOrigin origin) => origin switch
    {
        WindowsInstallOrigin.Scoop => "scoop update t3quota",
        WindowsInstallOrigin.Winget => "winget upgrade YasirKhan36.t3quota",
        _ => null
    };

    public static string AssetNameFor(string tag, Architecture architecture)
    {
        var arch = architecture == Architecture.Arm64 ? "arm64" : "x64";
        return $"t3quota-{tag}-windows-{arch}.zip";
    }

    /// <summary>Parses GitHub's /releases/latest JSON and returns update metadata only when a newer stable release has both the ZIP and SHA256SUMS.txt.</summary>
    public static ReleaseUpdateInfo? ParseLatestRelease(
        string json,
        Version currentVersion,
        Architecture architecture,
        bool currentIsPrerelease = false)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            return null;
        if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
            return null;

        var tag = Json.String(root, "tag_name");
        if (tag is null || !tag.StartsWith('v'))
            return null;

        var latestVersion = ParseReleaseVersion(tag);
        if (latestVersion is null)
            return null;

        var normalizedCurrent = NormalizeVersion(currentVersion);
        var isNewer = latestVersion > normalizedCurrent
            || (currentIsPrerelease && latestVersion == normalizedCurrent);
        if (!isNewer)
            return null;

        var assetName = AssetNameFor(tag, architecture);
        var hasArchive = false;
        var hasChecksums = false;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = Json.String(asset, "name");
                if (string.Equals(name, assetName, StringComparison.Ordinal))
                    hasArchive = true;
                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.Ordinal))
                    hasChecksums = true;
            }
        }

        if (!hasArchive || !hasChecksums)
            return null;

        var baseDownload = $"https://github.com/{Repo}/releases/download/{tag}";
        var pageUrl = Uri.TryCreate(Json.String(root, "html_url"), UriKind.Absolute, out var parsedPage)
            && string.Equals(parsedPage.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && string.Equals(parsedPage.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            ? parsedPage
            : new Uri($"https://github.com/{Repo}/releases/tag/{tag}");

        return new ReleaseUpdateInfo(
            Tag: tag,
            Version: latestVersion,
            AssetName: assetName,
            ArchiveUrl: new Uri($"{baseDownload}/{assetName}"),
            ChecksumsUrl: new Uri($"{baseDownload}/SHA256SUMS.txt"),
            ReleasePageUrl: pageUrl,
            ReleaseNotes: TextHelpers.NonEmpty(Json.String(root, "body")));
    }

    /// <summary>Reads the lowercase 64-hex SHA-256 digest for <paramref name="assetName"/> from SHA256SUMS.txt.</summary>
    public static string? ParseExpectedSha256(string checksumsText, string assetName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(assetName))
            return null;

        using var reader = new StringReader(checksumsText);
        while (reader.ReadLine() is { } line)
        {
            var match = ChecksumLinePattern().Match(line);
            if (match.Success && string.Equals(match.Groups[2].Value, assetName, StringComparison.Ordinal))
                return match.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    public static bool VerifySha256(Stream data, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || expectedHex.Length != 64)
            return false;

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedHex);
        }
        catch (FormatException)
        {
            return false;
        }

        var actualBytes = SHA256.HashData(data);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    /// <summary>Extracts only the top-level t3quota.exe entry from a verified release ZIP.</summary>
    public static void ExtractExecutableFromZip(string zipPath, string destinationExePath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName, "t3quota.exe", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            throw new InvalidOperationException("Downloaded archive did not contain t3quota.exe.");

        var parent = Path.GetDirectoryName(destinationExePath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);
        entry.ExtractToFile(destinationExePath, overwrite: true);
    }

    /// <summary>Allows cleanup only for direct child directories under the system temp folder matching our prefix.</summary>
    public static bool IsSafeCleanupDirectory(string? candidatePath, string? tempRoot = null)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
            return false;

        try
        {
            var root = Path.GetFullPath(tempRoot ?? Path.GetTempPath())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(candidatePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(full);
            var name = Path.GetFileName(full);
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            return parent is not null
                && string.Equals(parent, root, comparison)
                && name.StartsWith(StageDirectoryPrefix, StringComparison.Ordinal)
                && name.Length > StageDirectoryPrefix.Length;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<ReleaseUpdateInfo?> CheckLatestAsync(
        Version currentVersion,
        Architecture architecture,
        bool currentIsPrerelease = false,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        using var owned = httpClient is null ? CreateHttpClient(currentVersion) : null;
        var client = httpClient ?? owned!;
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseLatestRelease(json, currentVersion, architecture, currentIsPrerelease);
    }

    public static async Task<StagedUpdate> DownloadAndStageAsync(
        ReleaseUpdateInfo update,
        Version currentVersion,
        IProgress<double>? progress = null,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        using var owned = httpClient is null ? CreateHttpClient(currentVersion) : null;
        var client = httpClient ?? owned!;
        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        overallCts.CancelAfter(DownloadTotalTimeout);

        var stageDir = Path.Combine(Path.GetTempPath(), $"{StageDirectoryPrefix}{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDir);

        try
        {
            string checksumsText;
            try
            {
                checksumsText = await client.GetStringAsync(update.ChecksumsUrl, overallCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Timed out while fetching release checksums.");
            }
            var expectedSha = ParseExpectedSha256(checksumsText, update.AssetName)
                ?? throw new InvalidOperationException($"Checksum for {update.AssetName} not found in SHA256SUMS.txt.");

            var zipPath = Path.Combine(stageDir, update.AssetName);
            using (var response = await client.GetAsync(update.ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, overallCts.Token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength;
                await using var source = await response.Content.ReadAsStreamAsync(overallCts.Token).ConfigureAwait(false);
                await using var destination = File.Create(zipPath);
                var buffer = new byte[64 * 1024];
                long downloaded = 0;
                while (true)
                {
                    int read;
                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(overallCts.Token))
                    {
                        readCts.CancelAfter(DownloadReadTimeout);
                        try
                        {
                            read = await source.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException("Timed out while downloading the update.");
                        }
                    }

                    if (read == 0)
                        break;

                    await destination.WriteAsync(buffer.AsMemory(0, read), overallCts.Token).ConfigureAwait(false);
                    downloaded += read;
                    if (totalBytes is > 0)
                        progress?.Report(Math.Clamp((double)downloaded / totalBytes.Value, 0.0, 1.0));
                }
            }

            await using (var verifyStream = File.OpenRead(zipPath))
            {
                if (!VerifySha256(verifyStream, expectedSha))
                    throw new InvalidOperationException($"SHA-256 verification failed for {update.AssetName}.");
            }

            var stagedExe = Path.Combine(stageDir, "t3quota.exe");
            ExtractExecutableFromZip(zipPath, stagedExe);
            File.Delete(zipPath);
            progress?.Report(1.0);
            return new StagedUpdate(stageDir, stagedExe);
        }
        catch
        {
            try
            {
                if (Directory.Exists(stageDir))
                    Directory.Delete(stageDir, recursive: true);
            }
            catch
            {
                // Ignore cleanup failure after download error.
            }
            throw;
        }
    }

    private static HttpClient CreateHttpClient(Version currentVersion)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"t3quota/{NormalizeVersion(currentVersion)}");
        return client;
    }
}
