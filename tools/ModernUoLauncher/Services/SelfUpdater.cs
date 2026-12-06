using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ModernUoLauncher.Models;

namespace ModernUoLauncher.Services;

internal sealed record LauncherDownloadProgress(long DownloadedBytes, long TotalBytes);

// Keeps the launcher itself current. The build is a single self-contained exe
// published next to latest.json's parent, so an update is one file: download a
// sibling ModernUoLauncher.exe, verify its hash, leave it staged as .new and swap
// it in before the next launch starts.
internal static class SelfUpdater
{
    public const string ManifestFileName = "ModernUoLauncher.json";
    public const string ExeFileName = "ModernUoLauncher.exe";

    private const string StagedSuffix = ".new";
    private const string BackupSuffix = ".old";
    private const string PartSuffix = ".part";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpClient Http = CreateHttpClient();

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ExeFileName);

    public static string StagedPath => ExePath + StagedSuffix;

    private static string BackupPath => ExePath + BackupSuffix;

    public static Version CurrentVersion => Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0);

    // A framework-dependent build keeps its assemblies beside the exe and
    // cannot be replaced by a single file, so only the single-file publish
    // (empty entry assembly location) takes part in self-updates.
#pragma warning disable IL3000 // The empty Location is exactly the signal being tested.
    private static bool CanSelfUpdate => string.IsNullOrEmpty(Assembly.GetEntryAssembly()?.Location);
#pragma warning restore IL3000

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ModernUoLauncher/1.0");

        return client;
    }

    // The launcher sits one level above the client folder that latest.json
    // lives in; an update url pointing straight at the site root works too.
    public static Uri? ManifestUrl(string updateUrl)
    {
        if (!Uri.TryCreate(updateUrl?.Trim(), UriKind.Absolute, out Uri? uri)) return null;

        if (uri.Scheme is not ("http" or "https")) return null;

        string baseUrl = uri.AbsoluteUri.TrimEnd('/');

        if (baseUrl.EndsWith("/client", StringComparison.OrdinalIgnoreCase))
            baseUrl = baseUrl[..^"/client".Length];

        return new Uri(baseUrl + "/" + ManifestFileName);
    }

    public static async Task<LauncherManifest?> FetchAsync(string updateUrl, CancellationToken cancellationToken)
    {
        Uri? url = ManifestUrl(updateUrl);

        if (url is null) return null;

        string requestUrl = url + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using HttpResponseMessage response = await Http
            .GetAsync(requestUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        // Deployments made before the launcher manifest shipped simply have none.
        if (response.StatusCode == HttpStatusCode.NotFound) return null;

        response.EnsureSuccessStatusCode();

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        LauncherManifest? manifest = await JsonSerializer
            .DeserializeAsync<LauncherManifest>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        if (manifest is null || (string.IsNullOrWhiteSpace(manifest.Sha256) && manifest.Size <= 0)) return null;

        return manifest;
    }

    public static async Task<bool> NeedsUpdateAsync(LauncherManifest remote, CancellationToken cancellationToken)
    {
        if (!CanSelfUpdate) return false;

        Version? remoteVersion = ParseVersion(remote.Version);

        if (remoteVersion is not null && remoteVersion != CurrentVersion)
            return remoteVersion > CurrentVersion;

        // Equal or unstamped versions still differ between builds (local
        // publishes keep 1.0.0.0), so fall back to comparing the bytes.
        var local = new FileInfo(ExePath);

        if (!local.Exists || string.IsNullOrWhiteSpace(remote.Sha256)) return false;

        if (remote.Size > 0 && remote.Size != local.Length) return true;

        string hash = await HashFileAsync(ExePath, cancellationToken).ConfigureAwait(false);

        return !string.Equals(hash, remote.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task StageAsync(
        LauncherManifest manifest,
        string updateUrl,
        IProgress<LauncherDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        Uri manifestUrl = ManifestUrl(updateUrl)
                          ?? throw new InvalidOperationException("No launcher update source configured.");

        var exeUrl = new Uri(manifestUrl, ExeFileName);
        string part = StagedPath + PartSuffix;

        using HttpResponseMessage response = await Http
            .GetAsync(exeUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        long total = response.Content.Headers.ContentLength ?? manifest.Size;
        long written = 0;
        long lastReport = 0;

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            await using Stream remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var local = new FileStream(
                part,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                1 << 20,
                useAsync: true);

            byte[] buffer = new byte[1 << 20];

            while (true)
            {
                int read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

                if (read == 0) break;

                hasher.AppendData(buffer, 0, read);

                await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

                written += read;

                if (Environment.TickCount64 - lastReport >= 250)
                {
                    lastReport = Environment.TickCount64;
                    progress?.Report(new LauncherDownloadProgress(written, total));
                }
            }
        }
        catch
        {
            TryDelete(part);
            throw;
        }

        string actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());

        if (!string.Equals(actualHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(part);
            throw new InvalidDataException("The launcher download failed its checksum.");
        }

        progress?.Report(new LauncherDownloadProgress(written, total));

        File.Move(part, StagedPath, overwrite: true);
    }

    // Runs before any window exists. A running executable can be renamed but
    // not overwritten, so the old build steps aside as .old, the staged build
    // takes its place, and the new process is started fresh.
    public static bool TryApplyStaged(string[] arguments)
    {
        if (!File.Exists(StagedPath)) return false;

        try
        {
            File.Move(ExePath, BackupPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Launcher installed somewhere read-only: keep running the old build.
            TryDelete(StagedPath);
            return false;
        }

        try
        {
            File.Move(StagedPath, ExePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RestorePrevious();
            TryDelete(StagedPath);
            return false;
        }

        if (!StartUpdated(arguments))
        {
            RestorePrevious();
            return false;
        }

        return true;
    }

    public static void CleanupAfterUpdate()
    {
        TryDelete(StagedPath + PartSuffix);

        if (!File.Exists(BackupPath)) return;

        // The previous launcher is still shutting down and holds its image;
        // the delete only succeeds once that process is gone.
        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    File.Delete(BackupPath);
                    return;
                }
                catch (FileNotFoundException)
                {
                    return;
                }
                catch (IOException)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException)
                {
                    return;
                }
            }
        });
    }

    private static bool StartUpdated(string[] arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo(ExePath)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
            };

            foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);

            Process.Start(startInfo)?.Dispose();

            return true;
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static void RestorePrevious()
    {
        try
        {
            if (File.Exists(BackupPath)) File.Move(BackupPath, ExePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            1 << 20,
            useAsync: true);

        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);

        return Convert.ToHexStringLower(hash);
    }

    // FileVersion routinely arrives as "1.1.0.42 (build abc123)".
    private static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        string trimmed = text.Trim();
        int space = trimmed.IndexOf(' ');

        if (space > 0) trimmed = trimmed[..space];

        return Version.TryParse(trimmed, out Version? version) ? version : null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
