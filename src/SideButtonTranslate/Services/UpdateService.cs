using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SideButtonTranslate.Services;

internal sealed record GitHubReleaseAsset(
    string Name,
    string DownloadUrl,
    long Size,
    string? Digest);

internal sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseName,
    string ReleaseNotes,
    string ReleaseHtmlUrl,
    GitHubReleaseAsset? Asset,
    string? Sha256SumsUrl,
    DateTimeOffset? PublishedAt,
    bool NoPublishedRelease = false);

internal readonly record struct UpdateDownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double Percentage =>
        TotalBytes is > 0
            ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
            : 0.0;
}

internal sealed record PreparedUpdate(
    string TargetVersion,
    string SourceDirectory,
    string StagingRoot,
    bool IsSingleExeFile,
    string? SingleExePath);

internal readonly record struct SemanticVersion(
    int Major,
    int Minor,
    int Patch,
    string? PreRelease) : IComparable<SemanticVersion>
{
    public int CompareTo(SemanticVersion other)
    {
        int cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        bool thisHasPre = !string.IsNullOrEmpty(PreRelease);
        bool otherHasPre = !string.IsNullOrEmpty(other.PreRelease);
        if (!thisHasPre && !otherHasPre) return 0;
        if (!thisHasPre) return 1;
        if (!otherHasPre) return -1;

        string[] aParts = PreRelease!.Split('.');
        string[] bParts = other.PreRelease!.Split('.');
        int maxLen = Math.Max(aParts.Length, bParts.Length);
        for (int i = 0; i < maxLen; i++)
        {
            if (i >= aParts.Length) return -1;
            if (i >= bParts.Length) return 1;

            bool aNum = int.TryParse(aParts[i], out int aInt);
            bool bNum = int.TryParse(bParts[i], out int bInt);
            if (aNum && bNum)
            {
                int nCmp = aInt.CompareTo(bInt);
                if (nCmp != 0) return nCmp;
            }
            else if (aNum != bNum)
            {
                // Numeric identifiers always have lower precedence than non-numeric identifiers per SemVer 2.0.0.
                return aNum ? -1 : 1;
            }
            else
            {
                int sCmp = StringComparer.OrdinalIgnoreCase.Compare(aParts[i], bParts[i]);
                if (sCmp != 0) return sCmp;
            }
        }

        return 0;
    }
}

internal sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "duguiyu07";
    public const string RepoName = "side-button-translate";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    private readonly string _dataDirectory;
    private readonly HttpClient _http;
    private bool _disposed;

    public UpdateService(string dataDirectory, HttpClient? httpClient = null)
    {
        _dataDirectory = dataDirectory;
        _http = httpClient ?? CreateDefaultHttpClient();
    }

    public static string CurrentVersionString
    {
        get
        {
            var asm = typeof(UpdateService).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plusIdx = info.IndexOf('+');
                string clean = plusIdx >= 0 ? info[..plusIdx] : info;
                clean = NormalizeVersionTag(clean);
                if (!string.IsNullOrWhiteSpace(clean))
                    return clean;
            }

            Version? v = asm.GetName().Version;
            if (v is not null)
            {
                int patch = v.Build >= 0 ? v.Build : 0;
                return $"{v.Major}.{v.Minor}.{patch}";
            }

            return "0.1.1";
        }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("SideButtonTranslate", CurrentVersionString));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        checkCts.CancelAfter(TimeSpan.FromSeconds(20));

        using var response = await _http.GetAsync(LatestReleaseApiUrl, checkCts.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new UpdateCheckResult(
                IsUpdateAvailable: false,
                CurrentVersion: CurrentVersionString,
                LatestVersion: CurrentVersionString,
                ReleaseName: string.Empty,
                ReleaseNotes: string.Empty,
                ReleaseHtmlUrl: ReleasesPageUrl,
                Asset: null,
                Sha256SumsUrl: null,
                PublishedAt: null,
                NoPublishedRelease: true);
        }

        if (response.StatusCode is HttpStatusCode.Forbidden or (HttpStatusCode)429)
        {
            throw new InvalidOperationException(LocalizationService.Get("Str_UpdateRateLimited"));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"GitHub API HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
        }

        string json = await response.Content.ReadAsStringAsync(checkCts.Token);
        return ParseReleaseJson(
            json,
            CurrentVersionString,
            RuntimeInformation.ProcessArchitecture,
            IsRunningSelfContained());
    }

    public async Task<PreparedUpdate> DownloadAndPrepareUpdateAsync(
        UpdateCheckResult update,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (update.Asset is null)
            throw new InvalidOperationException(LocalizationService.Get("Str_UpdateNoAsset"));

        GitHubReleaseAsset asset = update.Asset;
        string stagingRoot = Path.Combine(
            _dataDirectory,
            "updates",
            SanitizePathSegment(update.LatestVersion));

        if (Directory.Exists(stagingRoot))
            Directory.Delete(stagingRoot, recursive: true);
        Directory.CreateDirectory(stagingRoot);

        string safeAssetName = Path.GetFileName(asset.Name);
        if (string.IsNullOrWhiteSpace(safeAssetName))
            safeAssetName = "update.zip";
        string downloadPath = Path.Combine(stagingRoot, safeAssetName);

        using (var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl))
        {
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength ?? (asset.Size > 0 ? asset.Size : null);
            await using Stream remoteStream = await response.Content.ReadAsStreamAsync(ct);
            await using FileStream localStream = new(
                downloadPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            while (true)
            {
                int bytesRead = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (bytesRead == 0)
                    break;

                await localStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                totalRead += bytesRead;
                progress?.Report(new UpdateDownloadProgress(totalRead, totalBytes));
            }
        }

        var fileInfo = new FileInfo(downloadPath);
        if (!fileInfo.Exists || fileInfo.Length == 0 || (asset.Size > 0 && fileInfo.Length != asset.Size))
        {
            throw new InvalidDataException("Downloaded update file size mismatch.");
        }

        string? expectedSha256 = ExtractSha256FromDigest(asset.Digest);
        if (expectedSha256 is null && !string.IsNullOrWhiteSpace(update.Sha256SumsUrl))
        {
            try
            {
                using var sumCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                sumCts.CancelAfter(TimeSpan.FromSeconds(15));
                string sumsText = await _http.GetStringAsync(update.Sha256SumsUrl, sumCts.Token);
                expectedSha256 = ParseSha256Sums(sumsText, asset.Name);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Proceed if SHA256SUMS.txt cannot be fetched separately.
            }
        }

        if (!string.IsNullOrWhiteSpace(expectedSha256) && !VerifyFileSha256(downloadPath, expectedSha256))
        {
            throw new InvalidDataException(LocalizationService.Get("Str_UpdateChecksumFailed"));
        }

        if (downloadPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            string extractDir = Path.Combine(stagingRoot, "extracted");
            ExtractZipSafely(downloadPath, extractDir);
            string payloadDir = FindPayloadDirectory(extractDir, "SideButtonTranslate.exe");
            return new PreparedUpdate(
                update.LatestVersion,
                payloadDir,
                stagingRoot,
                IsSingleExeFile: false,
                SingleExePath: null);
        }

        if (downloadPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new PreparedUpdate(
                update.LatestVersion,
                stagingRoot,
                stagingRoot,
                IsSingleExeFile: true,
                SingleExePath: downloadPath);
        }

        throw new InvalidOperationException(LocalizationService.Get("Str_UpdateNoAsset"));
    }

    public void LaunchUpdaterAndExit(PreparedUpdate prepared, Action shutdownApp)
    {
        string? currentExePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
            throw new InvalidOperationException("Cannot locate current executable path.");

        string? targetDir = Path.GetDirectoryName(currentExePath);
        if (string.IsNullOrWhiteSpace(targetDir))
            throw new InvalidOperationException("Cannot determine installation directory.");

        string exeName = Path.GetFileName(currentExePath);
        bool needsElevation = !HasWritePermission(targetDir);

        string scriptPath = Path.Combine(prepared.StagingRoot, "apply_update.ps1");
        string scriptContent = BuildUpdateScript(
            Environment.ProcessId,
            prepared,
            targetDir,
            exeName,
            CurrentVersionString);

        // UTF-8 with BOM ensures Windows PowerShell 5.1 parses non-ASCII paths reliably.
        File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        string psArgs = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = psArgs,
            WorkingDirectory = prepared.StagingRoot
        };

        if (needsElevation)
        {
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            psi.WindowStyle = ProcessWindowStyle.Hidden;
        }
        else
        {
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
        }

        try
        {
            Process? started = Process.Start(psi);
            if (started is null)
                throw new InvalidOperationException("Failed to launch updater process.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }

        shutdownApp();
    }

    public static void CleanupOldUpdates(string dataDirectory)
    {
        try
        {
            string updatesDir = Path.Combine(dataDirectory, "updates");
            if (Directory.Exists(updatesDir))
                Directory.Delete(updatesDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    internal static UpdateCheckResult ParseReleaseJson(
        string json,
        string currentVersion,
        Architecture processArch,
        bool isSelfContained = false)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        string latestVersion = NormalizeVersionTag(tagName);
        if (string.IsNullOrWhiteSpace(latestVersion))
            latestVersion = NormalizeVersionTag(currentVersion);

        string releaseName = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tagName : tagName;
        string releaseNotes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;
        string releaseHtmlUrl = root.TryGetProperty("html_url", out var htmlEl)
            ? htmlEl.GetString() ?? ReleasesPageUrl
            : ReleasesPageUrl;

        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubEl) &&
            pubEl.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset parsedDate))
        {
            publishedAt = parsedDate;
        }

        var assets = new List<GitHubReleaseAsset>();
        string? sha256SumsUrl = null;

        if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement a in assetsEl.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var aName) ? aName.GetString() ?? string.Empty : string.Empty;
                string url = a.TryGetProperty("browser_download_url", out var aUrl) ? aUrl.GetString() ?? string.Empty : string.Empty;
                long size = a.TryGetProperty("size", out var aSize) && aSize.TryGetInt64(out long s) ? s : 0;
                string? digest = a.TryGetProperty("digest", out var aDigest) && aDigest.ValueKind == JsonValueKind.String
                    ? aDigest.GetString()
                    : null;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                    continue;

                if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    sha256SumsUrl = url;
                    continue;
                }

                assets.Add(new GitHubReleaseAsset(name, url, size, digest));
            }
        }

        GitHubReleaseAsset? bestAsset = SelectBestAsset(assets, processArch, isSelfContained);
        bool isUpdateAvailable = CompareVersions(currentVersion, tagName) < 0;

        return new UpdateCheckResult(
            IsUpdateAvailable: isUpdateAvailable,
            CurrentVersion: NormalizeVersionTag(currentVersion),
            LatestVersion: latestVersion,
            ReleaseName: releaseName,
            ReleaseNotes: releaseNotes.Trim(),
            ReleaseHtmlUrl: releaseHtmlUrl,
            Asset: bestAsset,
            Sha256SumsUrl: sha256SumsUrl,
            PublishedAt: publishedAt);
    }

    internal static GitHubReleaseAsset? SelectBestAsset(
        IReadOnlyList<GitHubReleaseAsset> assets,
        Architecture processArch,
        bool isSelfContained = false)
    {
        string targetRid = processArch switch
        {
            Architecture.Arm64 => "win-arm64",
            Architecture.X86 => "win-x86",
            _ => "win-x64"
        };

        GitHubReleaseAsset? best = null;
        int bestScore = int.MinValue;

        foreach (GitHubReleaseAsset asset in assets)
        {
            string lower = asset.Name.ToLowerInvariant();
            bool isZip = lower.EndsWith(".zip", StringComparison.Ordinal);
            bool isExe = lower.EndsWith(".exe", StringComparison.Ordinal);
            if (!isZip && !isExe)
                continue;

            int score = 0;
            if (isZip) score += 40;
            else if (isExe) score += 20;

            if (lower.Contains("sidebuttontranslate", StringComparison.Ordinal))
                score += 10;

            if (lower.Contains(targetRid, StringComparison.Ordinal))
            {
                score += 100;
            }
            else if (processArch == Architecture.Arm64 && lower.Contains("win-x64", StringComparison.Ordinal))
            {
                score += 50;
            }
            else if (lower.Contains("win-x64", StringComparison.Ordinal) ||
                     lower.Contains("win-arm64", StringComparison.Ordinal) ||
                     lower.Contains("win-x86", StringComparison.Ordinal))
            {
                score -= 50;
            }

            bool looksSelfContained = lower.Contains("self-contained", StringComparison.Ordinal) ||
                                      lower.Contains("standalone", StringComparison.Ordinal);
            if (looksSelfContained == isSelfContained)
                score += 15;

            if (score > bestScore)
            {
                bestScore = score;
                best = asset;
            }
        }

        return best;
    }

    internal static int CompareVersions(string? currentVersion, string? latestVersion)
    {
        if (!TryParseVersion(currentVersion, out SemanticVersion cur) ||
            !TryParseVersion(latestVersion, out SemanticVersion lat))
        {
            return StringComparer.OrdinalIgnoreCase.Compare(
                NormalizeVersionTag(currentVersion),
                NormalizeVersionTag(latestVersion));
        }

        return cur.CompareTo(lat);
    }

    internal static bool TryParseVersion(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = NormalizeVersionTag(raw);
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
            s = s[..plusIdx];

        string? preRelease = null;
        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            preRelease = s[(dashIdx + 1)..];
            s = s[..dashIdx];
        }

        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4)
            return false;

        if (!int.TryParse(parts[0], out int major) || major < 0)
            return false;
        if (!int.TryParse(parts[1], out int minor) || minor < 0)
            return false;

        int patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0))
            return false;

        version = new SemanticVersion(major, minor, patch, preRelease);
        return true;
    }

    internal static string NormalizeVersionTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..];
        int plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
            trimmed = trimmed[..plusIdx];
        return trimmed.Trim();
    }

    internal static string? ExtractSha256FromDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
            return null;
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        string hex = digest[prefix.Length..].Trim();
        return hex.Length == 64 ? hex : null;
    }

    internal static string? ParseSha256Sums(string content, string assetName)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(assetName))
            return null;

        string[] lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length < 66)
                continue;

            int firstSpace = line.IndexOfAny([' ', '\t']);
            if (firstSpace != 64)
                continue;

            string hash = line[..64];
            string filePart = line[(firstSpace + 1)..].Trim().TrimStart('*');
            if (string.Equals(Path.GetFileName(filePart), assetName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        return null;
    }

    internal static bool VerifyFileSha256(string filePath, string expectedHex)
    {
        if (!File.Exists(filePath) || string.IsNullOrWhiteSpace(expectedHex))
            return false;

        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        string actualHex = Convert.ToHexString(hash);
        return string.Equals(actualHex, expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    internal static void ExtractZipSafely(string zipPath, string destinationDir)
    {
        string fullDestRoot = Path.GetFullPath(destinationDir);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
            fullDestRoot += Path.DirectorySeparatorChar;

        Directory.CreateDirectory(destinationDir);

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string fullTargetPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
            if (!fullTargetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Blocked unsafe zip entry path: {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(fullTargetPath);
                continue;
            }

            string? parentDir = Path.GetDirectoryName(fullTargetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            entry.ExtractToFile(fullTargetPath, overwrite: true);
        }
    }

    internal static string FindPayloadDirectory(string extractDir, string expectedExeName)
    {
        string rootExe = Path.Combine(extractDir, expectedExeName);
        if (File.Exists(rootExe))
            return extractDir;

        foreach (string subDir in Directory.EnumerateDirectories(extractDir))
        {
            if (File.Exists(Path.Combine(subDir, expectedExeName)))
                return subDir;
        }

        throw new InvalidDataException($"Expected executable '{expectedExeName}' not found in update archive.");
    }

    internal static string BuildUpdateScript(
        int processId,
        PreparedUpdate prepared,
        string targetDir,
        string exeName,
        string previousVersion)
    {
        string escapedSource = EscapePsSingleQuoted(prepared.SourceDirectory);
        string escapedTarget = EscapePsSingleQuoted(targetDir);
        string escapedStaging = EscapePsSingleQuoted(prepared.StagingRoot);
        string escapedExe = EscapePsSingleQuoted(exeName);
        string escapedPrevVer = EscapePsSingleQuoted(previousVersion);
        string escapedSingleExe = EscapePsSingleQuoted(prepared.SingleExePath ?? string.Empty);
        string isSingleLiteral = prepared.IsSingleExeFile ? "$true" : "$false";

        return $$"""
$ErrorActionPreference = 'Stop'
$TargetPid = {{processId}}
$SourceDir = '{{escapedSource}}'
$TargetDir = '{{escapedTarget}}'
$StagingRoot = '{{escapedStaging}}'
$ExeName = '{{escapedExe}}'
$PreviousVersion = '{{escapedPrevVer}}'
$IsSingleExe = {{isSingleLiteral}}
$SingleExePath = '{{escapedSingleExe}}'

for ($i = 0; $i -lt 75; $i++) {
    $proc = Get-Process -Id $TargetPid -ErrorAction SilentlyContinue
    if ($null -eq $proc) { break }
    Start-Sleep -Milliseconds 200
}
Start-Sleep -Milliseconds 400

$destExe = Join-Path $TargetDir $ExeName
$copied = $false
for ($attempt = 0; $attempt -lt 15; $attempt++) {
    try {
        if ($IsSingleExe) {
            Copy-Item -LiteralPath $SingleExePath -Destination $destExe -Force
        } else {
            Copy-Item -Path (Join-Path $SourceDir '*') -Destination $TargetDir -Recurse -Force
        }
        $copied = $true
        break
    } catch {
        Start-Sleep -Milliseconds 300
    }
}

if ($copied -and (Test-Path -LiteralPath $destExe)) {
    Start-Process -FilePath $destExe -ArgumentList @('--updated-from', $PreviousVersion) -WorkingDirectory $TargetDir
}

try {
    if (Test-Path -LiteralPath $StagingRoot) {
        Remove-Item -LiteralPath $StagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
} catch { }
""";
    }

    private static string EscapePsSingleQuoted(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static string SanitizePathSegment(string segment)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(segment.Length);
        foreach (char c in segment)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        string result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "latest" : result;
    }

    private static bool HasWritePermission(string directoryPath)
    {
        string probePath = Path.Combine(directoryPath, $".sbt_write_test_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probePath, "ok");
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsRunningSelfContained()
    {
        try
        {
            string baseDir = AppContext.BaseDirectory;
            return File.Exists(Path.Combine(baseDir, "coreclr.dll"));
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
