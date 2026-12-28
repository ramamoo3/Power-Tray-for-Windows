using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PowerTray.Core;

public enum UpdateCheckStatus
{
    NotChecked = 0,
    Checking = 1,
    UpToDate = 2,
    UpdateAvailable = 3,
    Error = 4,
}

public sealed record ReleaseAssetInfo(
    string FileName,
    string DownloadUrl,
    long SizeBytes);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseNotes,
    string? ReleasePageUrl,
    ReleaseAssetInfo? PortableZipAsset,
    ReleaseAssetInfo? ChecksumsAsset,
    string Message,
    DateTimeOffset CheckedAtUtc,
    ReleaseAssetInfo? SetupExeAsset = null,
    ReleaseAssetInfo? SignatureAsset = null,
    bool IsRateLimitedFallback = false);

/// <summary>
/// Zero-dependency, allowlisted, fail-closed GitHub Releases updater.
/// - Never contacts GitHub unless the user clicks "Check for updates" or opts in via Settings.
/// - Strictly allowlists https://api.github.com/repos/ramamoo3/Power-Tray-for-Windows/...,
///   https://github.com/ramamoo3/Power-Tray-for-Windows/releases/download/...,
///   and exact CDN redirect hosts objects.githubusercontent.com / release-assets.githubusercontent.com.
/// - Protects authenticity with detached ECDSA P-256 signature verification over SHA256SUMS.txt
///   (SHA256SUMS.txt.sig) against PinnedReleaseSigningPublicKeyPem. Until a signing key is pinned
///   and releases ship SHA256SUMS.txt.sig, automatic in-app install FAILS CLOSED and directs users
///   to GitHub Releases manually.
/// </summary>
public sealed class ReleaseUpdateService : IDisposable
{
    public const string RepoOwner = "ramamoo3";
    public const string RepoName = "Power-Tray-for-Windows";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string LatestReleaseHtmlUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    public const long MaxAssetBytes = 250L * 1024 * 1024;
    public const long MaxExtractedBytes = 500L * 1024 * 1024;
    public const long MaxMetadataBytes = 2L * 1024 * 1024;
    public const string ChecksumsFileName = "SHA256SUMS.txt";
    public const string SignatureFileName = "SHA256SUMS.txt.sig";
    public const string ManifestFileName = "powertray-install-manifest.json";

    /// <summary>
    /// Portable ZIP asset name (v1.6.7+). Intentionally renamed from the pre-v1.6.7
    /// PowerTray-Portable-{v}-win-x64.zip pattern so older v1.6.3-v1.6.6 portable installs
    /// stop safely instead of executing their pre-manifest directory-wide updater script.
    /// </summary>
    public static string GetPortableZipFileName(string version) => $"PowerTray-{version}-portable-win-x64.zip";

    public static string GetSetupExeFileName(string version) => $"PowerTray-Setup-{version}-x64.exe";

    /// <summary>
    /// Pinned ECDSA P-256 SPKI PEM public key used to verify SHA256SUMS.txt.sig on GitHub Releases.
    /// Releases without a valid detached signature fail closed (check-only + open GitHub Releases).
    /// </summary>
    public const string? PinnedReleaseSigningPublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEpp/yQyS6WBL3WwmHYnnVI/9qViqs
        7hiG8C0d+9LQvycdcaeRzMBxx8LaGPuQiAvWpZw49QSf96G/seCTHQBOAw==
        -----END PUBLIC KEY-----
        """;

    public static bool IsCryptographicAuthenticityConfigured => !string.IsNullOrWhiteSpace(PinnedReleaseSigningPublicKeyPem);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly object _etagLock = new();
    private string? _lastEtag;
    private UpdateCheckResult? _lastCachedCheck;

    public ReleaseUpdateService(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(45),
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd($"PowerTrayForWindows/{AppVersionInfo.Current}");
            _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            _ownsHttp = true;
        }
    }

    public static bool TryParseSemVer(string? input, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string trimmed = input.Trim();
        if (trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[1..];
        }

        // Reject prerelease/build suffixes (-rc1, -beta, etc.) and incomplete versions.
        if (trimmed.Contains('-', StringComparison.Ordinal) || trimmed.Contains('+', StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = trimmed.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        if (int.TryParse(parts[0], out int maj) && maj >= 0 &&
            int.TryParse(parts[1], out int min) && min >= 0 &&
            int.TryParse(parts[2], out int pat) && pat >= 0)
        {
            version = new Version(maj, min, pat);
            return true;
        }

        return false;
    }

    public static bool IsAllowedMetadataUri(Uri uri) =>
        uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
        uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith($"/repos/{RepoOwner}/{RepoName}/", StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedDownloadUri(Uri uri, bool isRedirect = false)
    {
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith($"/{RepoOwner}/{RepoName}/releases/download/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (isRedirect &&
            (uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
             uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    public static bool IsAllowedReleasesTagUri(Uri uri) =>
        uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith($"/{RepoOwner}/{RepoName}/releases/tag/", StringComparison.OrdinalIgnoreCase);

    public static bool IsInnoSetupInstall(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir))
        {
            return false;
        }

        string uninst = Path.Combine(installDir, "unins000.exe");
        string manifest = Path.Combine(installDir, ManifestFileName);
        // Require a real non-reparse unins000.exe and reject directories that also carry a portable/script manifest (F36).
        return File.Exists(uninst) &&
               !IsReparsePoint(uninst) &&
               !File.Exists(manifest);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static bool TryNormalizeRelativeOwnedPath(string rawPath, string rootFull, string rootPrefix, out string normalizedRel)
    {
        normalizedRel = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) ||
            rawPath.IndexOfAny(new[] { ':', '*', '?', '\0', '\r', '\n' }) >= 0 ||
            Path.IsPathRooted(rawPath) ||
            rawPath.EndsWith('/') || rawPath.EndsWith('\\'))
        {
            return false;
        }

        string candidate = rawPath.Replace('/', Path.DirectorySeparatorChar).TrimStart();
        string[] segments = candidate.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (string seg in segments)
        {
            if (seg == "." || seg == "..")
            {
                return false;
            }
        }

        string rel = string.Join(Path.DirectorySeparatorChar, segments);
        string full = Path.GetFullPath(Path.Combine(rootFull, rel));
        if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        normalizedRel = rel;
        return true;
    }

    /// <summary>
    /// Validates powertray-install-manifest.json in a portable / PowerShell-installed directory.
    /// In-app portable updates refuse to proceed unless ownership is established by a valid manifest
    /// so unrelated user files in the same folder can never be moved or deleted.
    /// </summary>
    public static bool TryReadOwnedPortableManifest(
        string installDir,
        out IReadOnlyList<string> ownedRelativePaths,
        out string error)
    {
        ownedRelativePaths = Array.Empty<string>();
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(installDir))
        {
            error = "Install directory is empty.";
            return false;
        }

        string rootFull = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!Directory.Exists(rootFull) || IsReparsePoint(rootFull))
        {
            error = "Install directory does not exist or is a reparse point.";
            return false;
        }

        string manifestPath = Path.Combine(rootFull, ManifestFileName);
        if (!File.Exists(manifestPath) || IsReparsePoint(manifestPath))
        {
            error = $"Missing {ManifestFileName}. In-app portable update is disabled unless Power Tray's install manifest is present so unrelated files in this folder can never be touched. Extract the new release into its own folder manually.";
            return false;
        }

        try
        {
            var info = new FileInfo(manifestPath);
            if (info.Length <= 0 || info.Length > MaxMetadataBytes)
            {
                error = $"{ManifestFileName} size is invalid.";
                return false;
            }

            string rawJson = File.ReadAllText(manifestPath, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(rawJson);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = $"{ManifestFileName} is malformed.";
                return false;
            }

            if (!root.TryGetProperty("schemaVersion", out JsonElement schemaEl) ||
                schemaEl.ValueKind != JsonValueKind.Number ||
                !schemaEl.TryGetInt32(out int schemaVer) ||
                schemaVer != 1)
            {
                error = $"{ManifestFileName} has an unsupported schemaVersion.";
                return false;
            }

            if (!root.TryGetProperty("appId", out JsonElement appEl) ||
                !string.Equals(appEl.GetString(), "PowerTray", StringComparison.Ordinal))
            {
                error = $"{ManifestFileName} appId does not match PowerTray.";
                return false;
            }

            if (root.TryGetProperty("installDir", out JsonElement dirEl) && dirEl.ValueKind == JsonValueKind.String)
            {
                string? recordedDir = dirEl.GetString();
                if (!string.IsNullOrWhiteSpace(recordedDir))
                {
                    string canonRecorded = Path.GetFullPath(recordedDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!canonRecorded.Equals(rootFull, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"{ManifestFileName} was recorded for a different directory. Reinstall or extract manually into a clean folder.";
                        return false;
                    }
                }
            }

            if (!root.TryGetProperty("files", out JsonElement filesEl) || filesEl.ValueKind != JsonValueKind.Array)
            {
                error = $"{ManifestFileName} is missing a valid files list.";
                return false;
            }

            string rootPrefix = rootFull + Path.DirectorySeparatorChar;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            bool hasExe = false;

            foreach (JsonElement item in filesEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    error = $"{ManifestFileName} contains a non-string file entry.";
                    return false;
                }

                string? raw = item.GetString();
                if (raw is null || !TryNormalizeRelativeOwnedPath(raw, rootFull, rootPrefix, out string rel))
                {
                    error = $"{ManifestFileName} contains an unsafe file path entry.";
                    return false;
                }

                if (seen.Add(rel))
                {
                    list.Add(rel);
                    if (rel.Equals("PowerTray.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        hasExe = true;
                    }
                }
            }

            if (list.Count == 0 || list.Count > 2000 || !hasExe)
            {
                error = $"{ManifestFileName} does not establish valid PowerTray.exe ownership.";
                return false;
            }

            ownedRelativePaths = list;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not read {ManifestFileName}: {ex.Message}";
            return false;
        }
    }

    public static bool VerifyDetachedSignature(byte[] payload, string base64Signature, string publicKeyPem)
    {
        if (payload is null || payload.Length == 0 ||
            string.IsNullOrWhiteSpace(base64Signature) ||
            string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return false;
        }

        try
        {
            byte[] sigBytes = Convert.FromBase64String(base64Signature.Trim());
            if (sigBytes.Length == 0)
            {
                return false;
            }

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem.AsSpan());
            return ecdsa.VerifyData(payload, sigBytes, HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    public static UpdateCheckResult ParseReleaseJson(string json, string currentVersion, DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset ts = nowUtc ?? DateTimeOffset.UtcNow;
        if (!TryParseSemVer(currentVersion, out Version currentVer))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                $"Current version '{currentVersion}' is not a valid SemVer tag.", ts);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                    "Unexpected release metadata format.", ts);
            }

            if (root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, currentVersion, null, null, ReleasesPageUrl, null, null,
                    "No published release newer than the installed version.", ts);
            }

            if (root.TryGetProperty("prerelease", out JsonElement preEl) && preEl.ValueKind == JsonValueKind.True)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, currentVersion, null, null, ReleasesPageUrl, null, null,
                    "Latest release is a prerelease; staying on current stable build.", ts);
            }

            string? tag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
            if (!TryParseSemVer(tag, out Version latestVer))
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, tag, null, ReleasesPageUrl, null, null,
                    "Latest GitHub release tag is not a valid stable SemVer version.", ts);
            }

            string? htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl) ? urlEl.GetString() : ReleasesPageUrl;
            string safePageUrl = htmlUrl is not null && htmlUrl.StartsWith($"https://github.com/{RepoOwner}/{RepoName}/", StringComparison.OrdinalIgnoreCase)
                ? htmlUrl
                : ReleasesPageUrl;
            string? body = root.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() : null;

            string latestStr = $"{latestVer.Major}.{latestVer.Minor}.{latestVer.Build}";
            if (latestVer <= currentVer)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, currentVersion, latestStr, body, safePageUrl, null, null,
                    $"You are up to date (v{currentVersion}).", ts);
            }

            string expectedZip = GetPortableZipFileName(latestStr);
            string expectedSetup = GetSetupExeFileName(latestStr);
            ReleaseAssetInfo? zipAsset = null;
            ReleaseAssetInfo? setupAsset = null;
            ReleaseAssetInfo? sumsAsset = null;
            ReleaseAssetInfo? sigAsset = null;

            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement a in assetsEl.EnumerateArray())
                {
                    string? name = a.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                    string? dl = a.TryGetProperty("browser_download_url", out JsonElement dlEl) ? dlEl.GetString() : null;
                    long size = a.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sv) ? sv : -1;

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl) ||
                        !Uri.TryCreate(dl, UriKind.Absolute, out Uri? dlUri) ||
                        !IsAllowedDownloadUri(dlUri, isRedirect: false))
                    {
                        continue;
                    }

                    if (name.Equals(expectedZip, StringComparison.OrdinalIgnoreCase))
                    {
                        if (size > 0 && size <= MaxAssetBytes)
                        {
                            zipAsset = new ReleaseAssetInfo(name, dl, size);
                        }
                    }
                    else if (name.Equals(expectedSetup, StringComparison.OrdinalIgnoreCase))
                    {
                        if (size > 0 && size <= MaxAssetBytes)
                        {
                            setupAsset = new ReleaseAssetInfo(name, dl, size);
                        }
                    }
                    else if (name.Equals(ChecksumsFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (size > 0 && size <= MaxMetadataBytes)
                        {
                            sumsAsset = new ReleaseAssetInfo(name, dl, size);
                        }
                    }
                    else if (name.Equals(SignatureFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (size > 0 && size <= MaxMetadataBytes)
                        {
                            sigAsset = new ReleaseAssetInfo(name, dl, size);
                        }
                    }
                }
            }

            if ((zipAsset is null && setupAsset is null) || sumsAsset is null)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, currentVersion, latestStr, body, safePageUrl, zipAsset, sumsAsset,
                    $"v{latestStr} is available on GitHub (download manually from Releases; missing expected package or {ChecksumsFileName}).", ts,
                    SetupExeAsset: setupAsset, SignatureAsset: sigAsset);
            }

            if (!IsCryptographicAuthenticityConfigured || sigAsset is null)
            {
                string reason = !IsCryptographicAuthenticityConfigured
                    ? "Automatic in-app install is disabled in this build (no pinned signing key)."
                    : $"This release does not include a detached signature ({SignatureFileName}).";
                return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, currentVersion, latestStr, body, safePageUrl, zipAsset, sumsAsset,
                    $"Update available: v{latestStr} (installed v{currentVersion}). {reason} Download manually from GitHub Releases.", ts,
                    SetupExeAsset: setupAsset, SignatureAsset: sigAsset);
            }

            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, currentVersion, latestStr, body, safePageUrl, zipAsset, sumsAsset,
                $"Update available: v{latestStr} (installed v{currentVersion}).", ts,
                SetupExeAsset: setupAsset, SignatureAsset: sigAsset);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                $"Could not parse release metadata: {ex.Message}", ts);
        }
    }

    public static bool ParseSha256Sums(string sumsText, string expectedFileName, out string hexHashLower)
    {
        hexHashLower = string.Empty;
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(expectedFileName))
        {
            return false;
        }

        string[] lines = sumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length < 66) continue;
            // Format: "<64-hex>  <filename>" or "<64-hex> *<filename>"
            int spaceIdx = line.IndexOfAny(new[] { ' ', '\t' });
            if (spaceIdx != 64) continue;

            string hash = line[..64].ToLowerInvariant();
            if (!IsHex64(hash)) continue;

            string filePart = line[(spaceIdx + 1)..].Trim().TrimStart('*');
            if (filePart.Equals(expectedFileName, StringComparison.OrdinalIgnoreCase))
            {
                hexHashLower = hash;
                return true;
            }
        }

        return false;
    }

    private static bool IsHex64(string value)
    {
        if (value.Length != 64) return false;
        foreach (char c in value)
        {
            bool ok = (c is >= '0' and <= '9') || (c is >= 'a' and <= 'f');
            if (!ok) return false;
        }
        return true;
    }

    public static bool VerifyFileSha256(string filePath, string expectedHexLower)
    {
        if (!File.Exists(filePath) || !IsHex64(expectedHexLower))
        {
            return false;
        }

        byte[] expectedBytes = Convert.FromHexString(expectedHexLower);
        using FileStream fs = File.OpenRead(filePath);
        using var sha = SHA256.Create();
        byte[] actualBytes = sha.ComputeHash(fs);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    public static bool ValidateZipEntriesNoSlip(ZipArchive archive, string destinationRoot, out string error)
    {
        error = string.Empty;
        string rootFull = Path.GetFullPath(destinationRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string rootPrefix = rootFull + Path.DirectorySeparatorChar;

        if (archive.Entries.Count == 0 || archive.Entries.Count > 2000)
        {
            error = "Update archive entry count is invalid.";
            return false;
        }

        bool foundExe = false;
        long totalExpandedBytes = 0;
        var seenDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string rawName = entry.FullName;
            if (string.IsNullOrWhiteSpace(rawName) || rawName.IndexOfAny(new[] { ':', '*', '?', '\0', '\r', '\n' }) >= 0)
            {
                error = $"Rejected invalid archive entry name: '{rawName}'.";
                return false;
            }

            if (Path.IsPathRooted(rawName))
            {
                error = $"Rejected rooted archive entry: '{rawName}'.";
                return false;
            }

            string normalized = rawName.Replace('/', Path.DirectorySeparatorChar);
            string[] segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            foreach (string seg in segments)
            {
                if (seg == ".." || seg == ".")
                {
                    error = $"Rejected traversal archive entry: '{rawName}'.";
                    return false;
                }
            }

            if (rawName.EndsWith('/') || rawName.EndsWith('\\'))
            {
                continue;
            }

            if (entry.Length < 0 || entry.Length > MaxAssetBytes)
            {
                error = $"Rejected oversized archive entry '{rawName}' ({entry.Length} bytes).";
                return false;
            }
            totalExpandedBytes += entry.Length;
            if (totalExpandedBytes > MaxExtractedBytes)
            {
                error = $"Rejected archive whose expanded size ({totalExpandedBytes} bytes) exceeds limit ({MaxExtractedBytes} bytes).";
                return false;
            }

            string fullTarget = Path.GetFullPath(Path.Combine(rootFull, normalized));
            if (!fullTarget.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Archive entry escapes destination directory: '{rawName}'.";
                return false;
            }

            if (!seenDestinations.Add(fullTarget))
            {
                error = $"Rejected duplicate normalized archive destination: '{rawName}'.";
                return false;
            }

            if (string.Equals(normalized, "PowerTray.exe", StringComparison.OrdinalIgnoreCase))
            {
                foundExe = true;
            }
        }

        if (!foundExe)
        {
            error = "Update archive does not contain PowerTray.exe at archive root.";
            return false;
        }

        return true;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct = default)
    {
        var apiUri = new Uri(LatestReleaseApiUrl);
        if (!IsAllowedMetadataUri(apiUri))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                "Blocked non-allowlisted update metadata URL.", DateTimeOffset.UtcNow);
        }

        try
        {
            string? etag;
            UpdateCheckResult? cached;
            lock (_etagLock)
            {
                etag = _lastEtag;
                cached = _lastCachedCheck;
            }

            // Enforce whole-operation timeout across BOTH response headers AND body streaming (F40 / Probe 22).
            using var opTimeoutCts = CreateOperationTimeoutCts(ct);
            CancellationToken opCt = opTimeoutCts.Token;

            using var req = new HttpRequestMessage(HttpMethod.Get, apiUri);
            if (!string.IsNullOrWhiteSpace(etag) && cached is not null)
            {
                req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, opCt).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                return cached with { CheckedAtUtc = DateTimeOffset.UtcNow };
            }

            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return await CheckViaLatestReleaseRedirectAsync(currentVersion, opCt).ConfigureAwait(false);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                    $"GitHub update check returned HTTP {(int)resp.StatusCode}.", DateTimeOffset.UtcNow);
            }

            byte[] bytes = await ReadBoundedBytesAsync(resp.Content, MaxMetadataBytes, opCt).ConfigureAwait(false);
            string json = Encoding.UTF8.GetString(bytes);
            UpdateCheckResult parsed = ParseReleaseJson(json, currentVersion, DateTimeOffset.UtcNow);

            if (parsed.Status is UpdateCheckStatus.UpToDate or UpdateCheckStatus.UpdateAvailable)
            {
                string? newEtag = resp.Headers.ETag?.ToString();
                if (!string.IsNullOrWhiteSpace(newEtag))
                {
                    lock (_etagLock)
                    {
                        _lastEtag = newEtag;
                        _lastCachedCheck = parsed;
                    }
                }
            }

            return parsed;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                $"Could not check GitHub for updates: {ex.Message}", DateTimeOffset.UtcNow);
        }
    }

    private async Task<UpdateCheckResult> CheckViaLatestReleaseRedirectAsync(string currentVersion, CancellationToken ct)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!TryParseSemVer(currentVersion, out Version currentVer))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                "GitHub API rate limit reached and current version is invalid.", now, IsRateLimitedFallback: true);
        }

        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, new Uri(LatestReleaseHtmlUrl));
            headReq.Headers.Accept.Clear();
            headReq.Headers.Accept.ParseAdd("text/html");
            using HttpResponseMessage headResp = await _http.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)headResp.StatusCode is not (301 or 302 or 303 or 307 or 308) || headResp.Headers.Location is null)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                    $"GitHub API rate limit reached and redirect fallback returned HTTP {(int)headResp.StatusCode}.", now, IsRateLimitedFallback: true);
            }

            Uri location = headResp.Headers.Location.IsAbsoluteUri
                ? headResp.Headers.Location
                : new Uri(new Uri(LatestReleaseHtmlUrl), headResp.Headers.Location);
            if (!IsAllowedReleasesTagUri(location))
            {
                return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                    "GitHub API rate limit fallback blocked an untrusted redirect URL.", now, IsRateLimitedFallback: true);
            }

            string tagPrefix = $"/{RepoOwner}/{RepoName}/releases/tag/";
            string tag = location.AbsolutePath[tagPrefix.Length..].Trim('/');
            if (!TryParseSemVer(tag, out Version latestVer))
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, currentVersion, null, null, location.ToString(), null, null,
                    $"Checked via GitHub redirect (API rate-limited); latest tag '{tag}' is not a stable SemVer release.", now, IsRateLimitedFallback: true);
            }

            string latestStr = $"{latestVer.Major}.{latestVer.Minor}.{latestVer.Build}";
            if (latestVer <= currentVer)
            {
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate, currentVersion, latestStr, null, location.ToString(), null, null,
                    $"You are up to date (v{currentVersion}, checked via redirect while API rate-limited).", now, IsRateLimitedFallback: true);
            }

            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, currentVersion, latestStr, null, location.ToString(), null, null,
                $"Update available: v{latestStr} (checked via redirect while GitHub API is rate-limited). Open GitHub Releases to download.", now,
                IsRateLimitedFallback: true);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, currentVersion, null, null, ReleasesPageUrl, null, null,
                $"GitHub API rate limit reached and redirect fallback failed: {ex.Message}", now, IsRateLimitedFallback: true);
        }
    }

    /// <summary>
    /// Downloads SHA256SUMS.txt + detached signature SHA256SUMS.txt.sig into an isolated temp folder,
    /// verifies the ECDSA P-256 signature against the pinned public key BEFORE downloading any executable,
    /// verifies SHA-256, chooses Setup EXE for Inno installs or zip-slip-checked portable ZIP otherwise,
    /// and returns the path to the detached PowerShell apply script.
    /// Fails closed whenever no signing public key is pinned or the release lacks SHA256SUMS.txt.sig.
    /// </summary>
    public async Task<(bool Succeeded, string? ScriptPath, string? StagingDir, string Message)> DownloadAndStageUpdateAsync(
        UpdateCheckResult check,
        string installDir,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        string? pinnedPublicKeyPemOverride = null)
    {
        string? effectivePem = string.IsNullOrWhiteSpace(pinnedPublicKeyPemOverride)
            ? PinnedReleaseSigningPublicKeyPem
            : pinnedPublicKeyPemOverride;

        if (string.IsNullOrWhiteSpace(effectivePem) || check.SignatureAsset is null)
        {
            return (false, null, null,
                "Automatic in-app install is disabled because releases are not yet cryptographically signed (missing pinned public key or SHA256SUMS.txt.sig). Download manually from GitHub Releases and verify SHA256SUMS.txt.");
        }

        if (check.Status != UpdateCheckStatus.UpdateAvailable ||
            check.LatestVersion is null ||
            check.ChecksumsAsset is null)
        {
            return (false, null, null, "No verified update package is available for in-app installation.");
        }

        string canonInstall = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!File.Exists(Path.Combine(canonInstall, "PowerTray.exe")))
        {
            return (false, null, null, "Cannot determine current PowerTray.exe install folder.");
        }

        bool useInnoSetup = IsInnoSetupInstall(canonInstall) && check.SetupExeAsset is not null;
        ReleaseAssetInfo? targetAsset = useInnoSetup ? check.SetupExeAsset : check.PortableZipAsset;
        if (targetAsset is null)
        {
            return (false, null, null, "No matching update package asset is available for this installation type. Download the latest release manually from GitHub Releases.");
        }

        if (!useInnoSetup && !TryReadOwnedPortableManifest(canonInstall, out _, out string manifestErr))
        {
            return (false, null, null, manifestErr);
        }

        string assetFileName = Path.GetFileName(targetAsset.FileName);
        if (string.IsNullOrWhiteSpace(assetFileName) ||
            !string.Equals(assetFileName, targetAsset.FileName, StringComparison.Ordinal))
        {
            return (false, null, null, "Update asset filename is invalid.");
        }

        string workRoot = Path.Combine(Path.GetTempPath(), $"PowerTray-Update-{check.LatestVersion}-{Guid.NewGuid():N}");
        string stagingDir = Path.Combine(workRoot, "staged");
        string assetPath = Path.Combine(workRoot, assetFileName);
        string sumsPath = Path.Combine(workRoot, ChecksumsFileName);
        string sigPath = Path.Combine(workRoot, SignatureFileName);

        try
        {
            Directory.CreateDirectory(stagingDir);

            progress?.Report($"Downloading {ChecksumsFileName} & signature…");
            await DownloadAllowlistedFileAsync(new Uri(check.ChecksumsAsset.DownloadUrl), sumsPath, MaxMetadataBytes, ct).ConfigureAwait(false);
            await DownloadAllowlistedFileAsync(new Uri(check.SignatureAsset.DownloadUrl), sigPath, MaxMetadataBytes, ct).ConfigureAwait(false);

            progress?.Report("Verifying detached release signature…");
            byte[] sumsRawBytes = await File.ReadAllBytesAsync(sumsPath, ct).ConfigureAwait(false);
            string sigText = await File.ReadAllTextAsync(sigPath, Encoding.UTF8, ct).ConfigureAwait(false);
            if (!VerifyDetachedSignature(sumsRawBytes, sigText, effectivePem))
            {
                CleanupQuietly(workRoot);
                return (false, null, null, "Release signature verification FAILED — update aborted and temporary files deleted.");
            }

            string sumsText = Encoding.UTF8.GetString(sumsRawBytes);
            if (!ParseSha256Sums(sumsText, targetAsset.FileName, out string expectedSha))
            {
                CleanupQuietly(workRoot);
                return (false, null, null, $"Could not find a valid SHA-256 entry for {targetAsset.FileName} in {ChecksumsFileName}.");
            }

            progress?.Report($"Downloading v{check.LatestVersion}…");
            await DownloadAllowlistedFileAsync(new Uri(targetAsset.DownloadUrl), assetPath, MaxAssetBytes, ct).ConfigureAwait(false);

            progress?.Report("Verifying SHA-256 checksum…");
            if (!VerifyFileSha256(assetPath, expectedSha))
            {
                CleanupQuietly(workRoot);
                return (false, null, null, "SHA-256 verification FAILED — update aborted and temporary files deleted.");
            }

            if (useInnoSetup)
            {
                string innoScriptPath = Path.Combine(workRoot, "Apply-InnoUpdate.ps1");
                string innoScript = BuildInnoUpdaterScript(canonInstall, assetPath, workRoot, check.LatestVersion, Environment.UserName);
                // Emit UTF-8 with BOM so Windows PowerShell 5.1 parses non-ASCII paths accurately (F38).
                await File.WriteAllTextAsync(innoScriptPath, innoScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct).ConfigureAwait(false);
                return (true, innoScriptPath, workRoot, $"Verified signed v{check.LatestVersion} installer. Ready to restart and apply.");
            }

            progress?.Report("Extracting & validating archive…");
            using (ZipArchive archive = ZipFile.OpenRead(assetPath))
            {
                if (!ValidateZipEntriesNoSlip(archive, stagingDir, out string zipErr))
                {
                    CleanupQuietly(workRoot);
                    return (false, null, null, zipErr);
                }

                string rootPrefix = Path.GetFullPath(stagingDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                long extractedTotal = 0;
                byte[] copyBuf = new byte[64 * 1024];
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    {
                        continue;
                    }
                    string normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                    string target = Path.GetFullPath(Path.Combine(stagingDir, normalized));
                    if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        CleanupQuietly(workRoot);
                        return (false, null, null, "Archive extraction safety check failed.");
                    }
                    string? parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    // Enforce actual decompressed byte budget during streaming extraction (F40).
                    using Stream entryStream = entry.Open();
                    using var dstStream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    long entryWritten = 0;
                    int r;
                    while ((r = entryStream.Read(copyBuf, 0, copyBuf.Length)) > 0)
                    {
                        entryWritten += r;
                        extractedTotal += r;
                        if (entryWritten > MaxAssetBytes || extractedTotal > MaxExtractedBytes)
                        {
                            CleanupQuietly(workRoot);
                            return (false, null, null, "Archive extraction exceeded expanded-size budget.");
                        }
                        dstStream.Write(copyBuf, 0, r);
                    }
                }
            }

            string scriptPath = Path.Combine(workRoot, "Apply-Update.ps1");
            string script = BuildUpdaterScript(canonInstall, stagingDir, workRoot, check.LatestVersion, Environment.UserName);
            // Emit UTF-8 with BOM so Windows PowerShell 5.1 parses non-ASCII paths accurately (F38).
            await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct).ConfigureAwait(false);

            return (true, scriptPath, stagingDir, $"Verified signed v{check.LatestVersion} (ECDSA + SHA-256 matched). Ready to restart and apply.");
        }
        catch (Exception ex)
        {
            CleanupQuietly(workRoot);
            return (false, null, null, $"Update download failed: {ex.Message}");
        }
    }

    public static string BuildInnoUpdaterScript(
        string installDir,
        string setupExePath,
        string workRoot,
        string targetVersion,
        string userName)
    {
        static string EscPs(string s) => s.Replace("'", "''", StringComparison.Ordinal);

        return $@"$ErrorActionPreference = 'Stop'
$installDir = '{EscPs(installDir)}'
$setupExe = '{EscPs(setupExePath)}'
$workRoot = '{EscPs(workRoot)}'
$targetVersion = '{EscPs(targetVersion)}'
$exitEventName = 'Local\PowerTray.RequestExit.{EscPs(userName)}'
$exePath = Join-Path $installDir 'PowerTray.exe'

function Get-MatchingProcs {{
    @(Get-Process -Name 'PowerTray' -ErrorAction SilentlyContinue | Where-Object {{
        try {{ $_.MainModule.FileName.Equals($exePath, [StringComparison]::OrdinalIgnoreCase) }} catch {{ $false }}
    }})
}}

try {{
    $ev = [System.Threading.EventWaitHandle]::OpenExisting($exitEventName)
    try {{ $null = $ev.Set() }} finally {{ $ev.Dispose() }}
}} catch {{ }}

$deadline = [DateTime]::UtcNow.AddSeconds(12)
while ([DateTime]::UtcNow -lt $deadline) {{
    if ((Get-MatchingProcs).Count -eq 0) {{ break }}
    Start-Sleep -Milliseconds 250
}}
if ((Get-MatchingProcs).Count -gt 0) {{
    exit 2
}}

try {{
    $proc = Start-Process -FilePath $setupExe -ArgumentList '/SILENT','/CLOSEAPPLICATIONS',""/DIR=`""$installDir`"""" -Wait -PassThru
    if ($proc.ExitCode -ne 0) {{
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath $exePath -PathType Leaf) {{
            Start-Process -FilePath $exePath -WorkingDirectory $installDir -ErrorAction SilentlyContinue | Out-Null
        }}
        exit $proc.ExitCode
    }}
    if (Test-Path -LiteralPath $exePath -PathType Leaf) {{
        Start-Process -FilePath $exePath -WorkingDirectory $installDir -ErrorAction SilentlyContinue | Out-Null
    }}
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    exit 0
}} catch {{
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $exePath -PathType Leaf) {{
        Start-Process -FilePath $exePath -WorkingDirectory $installDir -ErrorAction SilentlyContinue | Out-Null
    }}
    exit 1
}}
";
    }

    public static string BuildUpdaterScript(
        string installDir,
        string stagingDir,
        string workRoot,
        string targetVersion,
        string userName)
    {
        static string EscPs(string s) => s.Replace("'", "''", StringComparison.Ordinal);

        return $@"$ErrorActionPreference = 'Stop'
$installDir = '{EscPs(installDir)}'
$stagingDir = '{EscPs(stagingDir)}'
$workRoot = '{EscPs(workRoot)}'
$targetVersion = '{EscPs(targetVersion)}'
$exitEventName = 'Local\PowerTray.RequestExit.{EscPs(userName)}'
$exePath = Join-Path $installDir 'PowerTray.exe'
$manifestPath = Join-Path $installDir '{ManifestFileName}'
$opId = [Guid]::NewGuid().ToString('N')
$installParent = Split-Path -Parent $installDir
$backupDir = Join-Path $installParent ('PowerTray-backup-' + $opId)
$backupMarker = Join-Path $backupDir ('.powertray-backup-' + $opId + '.marker')
$manifestBackup = Join-Path $backupDir '{ManifestFileName}'
$txnPath = Join-Path $backupDir 'update-txn.json'
$recoverScriptPath = Join-Path $backupDir 'Recover-PowerTrayUpdate.ps1'
$readyEventName = 'Local\PowerTray.UpdateReady.' + $opId
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray'
$prevDisplayVersion = $null
$displayVersionUpdated = $false

function Save-UpdateTxn([string]$phase, [string[]]$plannedBackup, [string[]]$plannedNew, [string[]]$movedRels, [string[]]$copiedRels) {{
    $txn = [ordered]@{{
        schemaVersion          = 1
        opId                   = $opId
        phase                  = $phase
        installDir             = $rootFull
        backupDir              = $backupDir
        previousVersion        = [string]$origManifest.version
        targetVersion          = $targetVersion
        previousDisplayVersion = $prevDisplayVersion
        plannedBackupFiles     = @($plannedBackup)
        plannedNewFiles        = @($plannedNew)
        movedFiles             = @($movedRels)
        copiedFiles            = @($copiedRels)
        updatedAtUtc           = (Get-Date).ToUniversalTime().ToString('o')
    }}
    $tmpTxn = ""$txnPath.$PID.tmp""
    [System.IO.File]::WriteAllText($tmpTxn, ($txn | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmpTxn -Destination $txnPath -Force
}}

function Write-RecoveryHelperScript {{
    $rec = @'
$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$txnFile = Join-Path $scriptDir 'update-txn.json'
if (-not (Test-Path -LiteralPath $txnFile -PathType Leaf)) {{ exit 0 }}
$txn = Get-Content -LiteralPath $txnFile -Raw -Encoding UTF8 | ConvertFrom-Json
if ($null -eq $txn -or $txn.schemaVersion -ne 1 -or [string]::IsNullOrWhiteSpace([string]$txn.installDir)) {{ exit 3 }}
$rootFull = [System.IO.Path]::GetFullPath([string]$txn.installDir).TrimEnd('\', '/')
$backupRoot = [System.IO.Path]::GetFullPath([string]$txn.backupDir).TrimEnd('\', '/')
$manifestDest = Join-Path $rootFull '{ManifestFileName}'
$manifestBak = Join-Path $backupRoot '{ManifestFileName}'
$hadErr = $false
foreach ($rel in @($txn.plannedNewFiles)) {{
    if ([string]::IsNullOrWhiteSpace([string]$rel)) {{ continue }}
    $dest = Join-Path $rootFull ([string]$rel)
    if (Test-Path -LiteralPath $dest -PathType Leaf) {{
        try {{ Remove-Item -LiteralPath $dest -Force }} catch {{ $hadErr = $true }}
    }}
}}
foreach ($rel in @($txn.plannedBackupFiles)) {{
    if ([string]::IsNullOrWhiteSpace([string]$rel)) {{ continue }}
    $bak = Join-Path $backupRoot ([string]$rel)
    $dst = Join-Path $rootFull ([string]$rel)
    if (Test-Path -LiteralPath $bak -PathType Leaf) {{
        try {{
            $p = [System.IO.Path]::GetDirectoryName($dst)
            if (-not (Test-Path -LiteralPath $p)) {{ $null = [System.IO.Directory]::CreateDirectory($p) }}
            Move-Item -LiteralPath $bak -Destination $dst -Force
            if (-not (Test-Path -LiteralPath $dst -PathType Leaf)) {{ $hadErr = $true }}
        }} catch {{ $hadErr = $true }}
    }}
}}
if (Test-Path -LiteralPath $manifestBak -PathType Leaf) {{
    try {{ Copy-Item -LiteralPath $manifestBak -Destination $manifestDest -Force }} catch {{ $hadErr = $true }}
}}
if (-not [string]::IsNullOrWhiteSpace([string]$txn.previousDisplayVersion)) {{
    try {{
        $uk = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PowerTray'
        if (Test-Path -LiteralPath $uk) {{
            $loc = (Get-ItemProperty -LiteralPath $uk -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation
            if ($loc -and $loc.TrimEnd('\').Equals($rootFull, [StringComparison]::OrdinalIgnoreCase)) {{
                Set-ItemProperty -LiteralPath $uk -Name 'DisplayVersion' -Value ([string]$txn.previousDisplayVersion) -ErrorAction SilentlyContinue
            }}
        }}
    }} catch {{ }}
}}
if (-not $hadErr) {{
    try {{ Remove-Item -LiteralPath $txnFile -Force -ErrorAction SilentlyContinue }} catch {{ }}
    exit 0
}}
exit 1
'@
    [System.IO.File]::WriteAllText($recoverScriptPath, $rec, (New-Object System.Text.UTF8Encoding($true)))
}}

function Test-IsReparse([string]$path) {{
    if (-not (Test-Path -LiteralPath $path)) {{ return $false }}
    $item = Get-Item -LiteralPath $path -Force -ErrorAction Stop
    return (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
}}

function Resolve-OwnedRelativePath([string]$raw, [string]$rootFull, [string]$rootPrefix) {{
    if ([string]::IsNullOrWhiteSpace($raw)) {{ throw 'Manifest contains empty path.' }}
    if ($raw.IndexOfAny([char[]]@(':', '*', '?', [char]0, [char]10, [char]13)) -ge 0) {{ throw ""Unsafe manifest path: $raw"" }}
    if ([System.IO.Path]::IsPathRooted($raw) -or $raw.EndsWith('/') -or $raw.EndsWith('\')) {{ throw ""Unsafe manifest path: $raw"" }}
    $segs = @($raw.Replace('/', '\').Split('\', [System.StringSplitOptions]::RemoveEmptyEntries))
    if ($segs.Count -eq 0) {{ throw ""Unsafe manifest path: $raw"" }}
    foreach ($seg in $segs) {{
        if ($seg -eq '.' -or $seg -eq '..') {{ throw ""Traversal manifest path: $raw"" }}
    }}
    $rel = [string]::Join('\', $segs)
    $full = [System.IO.Path]::GetFullPath((Join-Path $rootFull $rel))
    if (-not $full.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {{
        throw ""Escaping manifest path: $raw""
    }}
    return $rel
}}

function Test-NoReparseInsideRoot([string]$rootFull, [string]$rel) {{
    $cur = $rootFull
    foreach ($seg in $rel.Split('\', [System.StringSplitOptions]::RemoveEmptyEntries)) {{
        $cur = Join-Path $cur $seg
        if ((Test-Path -LiteralPath $cur) -and (Test-IsReparse $cur)) {{
            return $false
        }}
    }}
    return $true
}}

function Get-MatchingProcs {{
    @(Get-Process -Name 'PowerTray' -ErrorAction SilentlyContinue | Where-Object {{
        try {{ $_.MainModule.FileName.Equals($exePath, [StringComparison]::OrdinalIgnoreCase) }} catch {{ $false }}
    }})
}}

$rootFull = [System.IO.Path]::GetFullPath($installDir).TrimEnd('\', '/')
$rootPrefix = $rootFull + '\'
if (-not (Test-Path -LiteralPath $rootFull -PathType Container) -or (Test-IsReparse $rootFull)) {{
    exit 3
}}
if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or (Test-IsReparse $manifestPath)) {{
    exit 3
}}

$origManifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($null -eq $origManifest -or $origManifest.schemaVersion -ne 1 -or $origManifest.appId -cne 'PowerTray' -or $null -eq $origManifest.files) {{
    exit 3
}}
$recordedInstallDir = ''
if ($origManifest.PSObject.Properties.Name -contains 'installDir' -and -not [string]::IsNullOrWhiteSpace([string]$origManifest.installDir)) {{
    $recordedInstallDir = [System.IO.Path]::GetFullPath([string]$origManifest.installDir).TrimEnd('\', '/')
    if (-not $recordedInstallDir.Equals($rootFull, [StringComparison]::OrdinalIgnoreCase)) {{
        exit 3
    }}
}}
$manifestOwnedRel = New-Object System.Collections.Generic.List[string]
$seenManifest = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
$manifestHasExe = $false
foreach ($entry in @($origManifest.files)) {{
    $rel = Resolve-OwnedRelativePath ([string]$entry) $rootFull $rootPrefix
    if ($seenManifest.Add($rel)) {{
        $manifestOwnedRel.Add($rel)
        if ($rel.Equals('PowerTray.exe', [StringComparison]::OrdinalIgnoreCase)) {{ $manifestHasExe = $true }}
    }}
}}
if (-not $manifestHasExe -or $manifestOwnedRel.Count -eq 0 -or $manifestOwnedRel.Count -gt 2000) {{
    exit 3
}}

try {{
    $ev = [System.Threading.EventWaitHandle]::OpenExisting($exitEventName)
    try {{ $null = $ev.Set() }} finally {{ $ev.Dispose() }}
}} catch {{ }}

$deadline = [DateTime]::UtcNow.AddSeconds(12)
while ([DateTime]::UtcNow -lt $deadline) {{
    if ((Get-MatchingProcs).Count -eq 0) {{ break }}
    Start-Sleep -Milliseconds 250
}}
if ((Get-MatchingProcs).Count -gt 0) {{
    exit 2
}}

$movedToBackup = @()
$copiedNew = @()
$movedParentDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
try {{
    if ([string]::IsNullOrWhiteSpace($installParent) -or (Test-IsReparse $installParent)) {{
        throw 'Install parent directory is missing or is a reparse point.'
    }}
    if (Test-Path -LiteralPath $backupDir) {{
        throw ""Backup directory already exists: $backupDir""
    }}
    $null = [System.IO.Directory]::CreateDirectory($backupDir)
    [System.IO.File]::WriteAllText($backupMarker, $opId, (New-Object System.Text.UTF8Encoding($false)))
    Copy-Item -LiteralPath $manifestPath -Destination $manifestBackup -Force

    # Preserve helper/uninstaller scripts and metadata files; NEVER touch unrelated user files.
    $keepNames = @('Uninstall-PowerTray.ps1', 'PowerTray.InstallHelpers.ps1', 'unins000.exe', 'unins000.dat', '{ManifestFileName}')
    $stagedItems = @(Get-ChildItem -LiteralPath $stagingDir -Recurse -File -Force)
    $stagedRelMap = New-Object 'System.Collections.Generic.Dictionary[string,string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($sf in $stagedItems) {{
        $rel = Resolve-OwnedRelativePath ($sf.FullName.Substring($stagingDir.Length).TrimStart('\', '/')) $rootFull $rootPrefix
        if ($rel.Equals('{ManifestFileName}', [StringComparison]::OrdinalIgnoreCase)) {{ continue }}
        $stagedRelMap[$rel] = $sf.FullName
    }}

    # Move strictly manifest-owned existing files FILE-BY-FILE; refuse to overwrite any unowned existing file.
    $filesToBackup = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($rel in $manifestOwnedRel) {{
        if (($keepNames -contains $rel) -and (-not $stagedRelMap.ContainsKey($rel))) {{ continue }}
        $null = $filesToBackup.Add($rel)
    }}
    foreach ($rel in $stagedRelMap.Keys) {{
        $existingAtStage = Join-Path $rootFull $rel
        if ((Test-Path -LiteralPath $existingAtStage) -and (-not $seenManifest.Contains($rel))) {{
            throw ""Refusing to overwrite unowned existing path: $rel""
        }}
    }}

    try {{
        if (Test-Path -LiteralPath $uninstallKey) {{
            $regProps = Get-ItemProperty -LiteralPath $uninstallKey -ErrorAction SilentlyContinue
            if ($regProps -and $regProps.InstallLocation -and $regProps.InstallLocation.TrimEnd('\').Equals($rootFull, [StringComparison]::OrdinalIgnoreCase)) {{
                $prevDisplayVersion = [string]$regProps.DisplayVersion
            }}
        }}
    }} catch {{ }}

    # Persist durable transaction ledger + standalone recovery script BEFORE the first destructive file move (F37).
    $plannedBackupArr = @($filesToBackup)
    $plannedNewArr = @($stagedRelMap.Keys)
    Write-RecoveryHelperScript
    Save-UpdateTxn 'moving_backup' $plannedBackupArr $plannedNewArr @() @()

    $movedRelList = New-Object System.Collections.Generic.List[string]
    foreach ($rel in $filesToBackup) {{
        if (-not (Test-NoReparseInsideRoot $rootFull $rel)) {{
            throw ""Refused reparse point in owned path: $rel""
        }}
        $src = Join-Path $rootFull $rel
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) {{ continue }}
        $bak = Join-Path $backupDir $rel
        $bakParent = [System.IO.Path]::GetDirectoryName($bak)
        if (-not (Test-Path -LiteralPath $bakParent)) {{
            $null = [System.IO.Directory]::CreateDirectory($bakParent)
        }}
        Move-Item -LiteralPath $src -Destination $bak -Force
        $movedToBackup += @{{ Rel = $rel; From = $src; Backup = $bak }}
        $movedRelList.Add($rel)
        $pDir = [System.IO.Path]::GetDirectoryName($src)
        while (-not [string]::IsNullOrEmpty($pDir) -and $pDir.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)) {{
            $null = $movedParentDirs.Add($pDir)
            $pDir = [System.IO.Path]::GetDirectoryName($pDir)
        }}
    }}

    Save-UpdateTxn 'copying_new' $plannedBackupArr $plannedNewArr @($movedRelList) @()

    $ownedRel = New-Object System.Collections.Generic.List[string]
    $copiedRelList = New-Object System.Collections.Generic.List[string]
    foreach ($kv in $stagedRelMap.GetEnumerator()) {{
        $rel = $kv.Key
        if (-not (Test-NoReparseInsideRoot $rootFull $rel)) {{
            throw ""Refused reparse point in staged destination: $rel""
        }}
        $dest = Join-Path $rootFull $rel
        $parent = [System.IO.Path]::GetDirectoryName($dest)
        if (-not (Test-Path -LiteralPath $parent)) {{
            $null = [System.IO.Directory]::CreateDirectory($parent)
        }}
        Copy-Item -LiteralPath $kv.Value -Destination $dest -Force
        $copiedNew += $dest
        $copiedRelList.Add($rel)
        $ownedRel.Add($rel)
    }}

    foreach ($k in $keepNames) {{
        if ($k.Equals('{ManifestFileName}', [StringComparison]::OrdinalIgnoreCase)) {{ continue }}
        if ($seenManifest.Contains($k) -and (Test-Path -LiteralPath (Join-Path $rootFull $k) -PathType Leaf) -and (-not $stagedRelMap.ContainsKey($k))) {{
            $ownedRel.Add($k)
        }}
    }}

    # Remove ONLY subdirectories that became completely empty after moving owned files.
    foreach ($dir in ($movedParentDirs | Sort-Object Length -Descending)) {{
        if ((Test-Path -LiteralPath $dir -PathType Container) -and (-not (Test-IsReparse $dir))) {{
            if (@(Get-ChildItem -LiteralPath $dir -Force).Count -eq 0) {{
                Remove-Item -LiteralPath $dir -Force -ErrorAction SilentlyContinue
            }}
        }}
    }}

    $manifest = [ordered]@{{
        schemaVersion  = 1
        appId          = 'PowerTray'
        version        = $targetVersion
        installedAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        installDir     = $recordedInstallDir
        files          = @($ownedRel | Sort-Object -Unique)
    }}
    $tmpManifest = ""$manifestPath.$PID.tmp""
    [System.IO.File]::WriteAllText($tmpManifest, ($manifest | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $tmpManifest -Destination $manifestPath -Force
    Save-UpdateTxn 'awaiting_ready' $plannedBackupArr $plannedNewArr @($movedRelList) @($copiedRelList)

    # Require explicit startup readiness confirmation from the new binary BEFORE committing DisplayVersion
    # or deleting the backup (F37).
    $readyEvent = New-Object System.Threading.EventWaitHandle($false, [System.Threading.EventResetMode]::ManualReset, $readyEventName)
    $readySignaled = $false
    try {{
        $proc = Start-Process -FilePath $exePath -ArgumentList (""--update-ready-event=$readyEventName"") -WorkingDirectory $rootFull -PassThru
        $readyDeadline = [DateTime]::UtcNow.AddSeconds(12)
        while ([DateTime]::UtcNow -lt $readyDeadline) {{
            if ($readyEvent.WaitOne(250)) {{
                $readySignaled = $true
                break
            }}
            if ($proc.HasExited) {{ break }}
        }}
    }} finally {{
        $readyEvent.Dispose()
    }}
    if (-not $readySignaled) {{
        try {{
            if ($proc -and -not $proc.HasExited) {{ $proc.Kill() }}
        }} catch {{ }}
        throw 'Updated PowerTray.exe failed to signal startup readiness within 12 seconds.'
    }}

    # Commit Windows Settings -> Installed Apps DisplayVersion ONLY AFTER verified startup readiness (F37).
    try {{
        if (Test-Path -LiteralPath $uninstallKey) {{
            $regLoc = (Get-ItemProperty -LiteralPath $uninstallKey -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation
            if ($regLoc -and $regLoc.TrimEnd('\').Equals($rootFull, [StringComparison]::OrdinalIgnoreCase)) {{
                Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayVersion' -Value $targetVersion -ErrorAction SilentlyContinue
                $displayVersionUpdated = $true
            }}
        }}
    }} catch {{ }}

    if ((Test-Path -LiteralPath $backupMarker -PathType Leaf) -and (-not (Test-IsReparse $backupDir))) {{
        Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    }}
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    exit 0
}} catch {{
    # File-level rollback: never nests subfolders, preserves $backupDir + Recover-PowerTrayUpdate.ps1 on failure,
    # and NEVER relaunches a mixed partially-rolled-back installation (F37).
    $rollbackFailed = $false
    foreach ($f in $copiedNew) {{
        if (Test-Path -LiteralPath $f -PathType Leaf) {{
            try {{ Remove-Item -LiteralPath $f -Force }} catch {{ $rollbackFailed = $true }}
        }}
    }}
    foreach ($m in $movedToBackup) {{
        if (Test-Path -LiteralPath $m.Backup -PathType Leaf) {{
            try {{
                $parent = [System.IO.Path]::GetDirectoryName($m.From)
                if (-not (Test-Path -LiteralPath $parent)) {{
                    $null = [System.IO.Directory]::CreateDirectory($parent)
                }}
                Move-Item -LiteralPath $m.Backup -Destination $m.From -Force
                if (-not (Test-Path -LiteralPath $m.From -PathType Leaf)) {{
                    $rollbackFailed = $true
                }}
            }} catch {{
                $rollbackFailed = $true
            }}
        }}
    }}
    if (Test-Path -LiteralPath $manifestBackup -PathType Leaf) {{
        try {{
            Copy-Item -LiteralPath $manifestBackup -Destination $manifestPath -Force
        }} catch {{
            $rollbackFailed = $true
        }}
    }}
    if ($displayVersionUpdated -and -not [string]::IsNullOrWhiteSpace($prevDisplayVersion)) {{
        try {{
            if (Test-Path -LiteralPath $uninstallKey) {{
                Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayVersion' -Value $prevDisplayVersion -ErrorAction SilentlyContinue
            }}
        }} catch {{ }}
    }}
    if (-not $rollbackFailed -and (Test-Path -LiteralPath $backupMarker -PathType Leaf) -and (-not (Test-IsReparse $backupDir))) {{
        Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    }}
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $rollbackFailed -and (Test-Path -LiteralPath $exePath -PathType Leaf)) {{
        try {{ Start-Process -FilePath $exePath -WorkingDirectory $rootFull -ErrorAction SilentlyContinue | Out-Null }} catch {{ }}
    }}
    exit 1
}}
";
    }

    private CancellationTokenSource CreateOperationTimeoutCts(CancellationToken callerCt)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(callerCt);
        TimeSpan timeout = _http.Timeout;
        if (timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            linked.CancelAfter(timeout);
        }
        return linked;
    }

    private async Task DownloadAllowlistedFileAsync(Uri initialUri, string destPath, long maxBytes, CancellationToken ct)
    {
        if (!IsAllowedDownloadUri(initialUri, isRedirect: false))
        {
            throw new InvalidOperationException($"Blocked non-allowlisted download URL: {initialUri}");
        }

        using var opTimeoutCts = CreateOperationTimeoutCts(ct);
        CancellationToken opCt = opTimeoutCts.Token;

        Uri current = initialUri;
        for (int hops = 0; hops < 5; hops++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, current);
            using HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, opCt).ConfigureAwait(false);
            if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                Uri? location = resp.Headers.Location;
                if (location is null)
                {
                    throw new InvalidOperationException("Redirect response missing Location header.");
                }
                Uri next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!IsAllowedDownloadUri(next, isRedirect: true))
                {
                    throw new InvalidOperationException($"Blocked redirect to untrusted host/scheme: {next}");
                }
                current = next;
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Download returned HTTP {(int)resp.StatusCode}.");
            }

            if (resp.Content.Headers.ContentLength is long cl && cl > maxBytes)
            {
                throw new InvalidOperationException($"Download size ({cl} bytes) exceeds limit ({maxBytes} bytes).");
            }

            await using Stream src = await resp.Content.ReadAsStreamAsync(opCt).ConfigureAwait(false);
            await using var dst = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            byte[] buf = new byte[64 * 1024];
            long total = 0;
            while (true)
            {
                int read = await src.ReadAsync(buf, opCt).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidOperationException($"Download exceeded maximum allowed size ({maxBytes} bytes).");
                }
                await dst.WriteAsync(buf.AsMemory(0, read), opCt).ConfigureAwait(false);
            }
            return;
        }

        throw new InvalidOperationException("Too many redirects while downloading update.");
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long cl && cl > maxBytes)
        {
            throw new InvalidOperationException($"Response size ({cl} bytes) exceeds limit ({maxBytes} bytes).");
        }

        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buf = new byte[16 * 1024];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException($"Response exceeded limit ({maxBytes} bytes).");
            }
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static void CleanupQuietly(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
