using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using ModernUoLauncher.Models;

namespace ModernUoLauncher.Services;

internal sealed record InstallProgress(long DownloadedBytes, long TotalBytes, string CurrentFile, bool Verifying);

internal sealed record ManifestSource(string BaseUrl, ReleaseManifest Manifest);

// Bytes written across every parallel transfer, shared by all workers so the
// progress bar keeps a single running total.
internal sealed class ByteCounter
{
    private long _value;

    public long Value => Interlocked.Read(ref _value);

    public long Add(long delta) => Interlocked.Add(ref _value, delta);
}

// One file's share of the counter, so a failed attempt can give its bytes back
// without disturbing the other workers.
internal sealed class TransferMeter
{
    private readonly ByteCounter _counter;
    private long _bytes;

    public TransferMeter(ByteCounter counter) => _counter = counter;

    public long Bytes => Interlocked.Read(ref _bytes);

    public void Add(long delta)
    {
        if (delta <= 0) return;

        Interlocked.Add(ref _bytes, delta);
        _counter.Add(delta);
    }

    public void Reset()
    {
        long bytes = Interlocked.Exchange(ref _bytes, 0);

        if (bytes > 0) _counter.Add(-bytes);
    }
}

internal static class ClientUpdater
{
    public const string ManifestFileName = "latest.json";
    public const string InstalledManifestFileName = "installed.json";

    // Each file is its own request and the server answers in ~0.4 s regardless
    // of size, so the install is latency bound: overlapping requests is what
    // turns a ten minute download into a minute or two.
    private const int MaxParallelDownloads = 12;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ModernUoLauncher/1.0");

        return client;
    }

    // Earlier builds saved the site root as updateUrl while the payload moved
    // into client/, so a 404 there gets one retry one level down.
    public static async Task<ManifestSource> FetchManifestAsync(string baseUrl, CancellationToken cancellationToken)
    {
        try
        {
            return new ManifestSource(baseUrl, await FetchManifestOnceAsync(baseUrl, cancellationToken).ConfigureAwait(false));
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound
                                              && !baseUrl.TrimEnd('/').EndsWith("/client", StringComparison.OrdinalIgnoreCase))
        {
            string nested = baseUrl.TrimEnd('/') + "/client/";

            return new ManifestSource(nested, await FetchManifestOnceAsync(nested, cancellationToken).ConfigureAwait(false));
        }
    }

    private static async Task<ReleaseManifest> FetchManifestOnceAsync(string baseUrl, CancellationToken cancellationToken)
    {
        string url = BuildUrl(baseUrl, ManifestFileName) + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using HttpResponseMessage response = await Http
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        ReleaseManifest? manifest = await JsonSerializer
            .DeserializeAsync<ReleaseManifest>(stream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Version) || manifest.Files.Count == 0)
            throw new InvalidDataException("latest.json is empty or malformed.");

        if (!manifest.Files.Any(f => string.Equals(f.Path, Distribution.ClientExeName, StringComparison.OrdinalIgnoreCase)))
        {
            string exe = string.Join(", ", manifest.Files.Where(f => f.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                                       .Select(f => f.Path).Take(3));

            throw new InvalidDataException(
                $"'{url}' is not a {Distribution.ClientExeName} release (it lists {(string.IsNullOrEmpty(exe) ? "no executable" : exe)}). " +
                "Point updateUrl at the folder hosting this client's files, not another client's.");
        }

        return manifest;
    }

    public static ReleaseManifest? ReadInstalled(string installDir)
    {
        try
        {
            string path = Path.Combine(installDir, InstalledManifestFileName);

            if (!File.Exists(path)) return null;

            return JsonSerializer.Deserialize<ReleaseManifest>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static bool IsInstalled(string installDir, string exeName) => File.Exists(Path.Combine(installDir, exeName));

    public static long PendingBytes(ReleaseManifest remote, ReleaseManifest? installed)
    {
        Dictionary<string, string> hashes = installed is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : installed.Files.ToDictionary(f => f.Path, f => f.Sha256, StringComparer.OrdinalIgnoreCase);

        long total = 0;

        foreach (ReleaseFile file in remote.Files)
        {
            if (!hashes.TryGetValue(file.Path, out string? hash) || !string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                total += file.WireSize;
        }

        return total;
    }

    public static async Task InstallAsync(
        ReleaseManifest manifest,
        string baseUrl,
        string installDir,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(installDir);

        ReleaseManifest? installed = ReadInstalled(installDir);
        Dictionary<string, string> installedHashes = installed is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : installed.Files.ToDictionary(f => f.Path, f => f.Sha256, StringComparer.OrdinalIgnoreCase);

        var pending = new List<ReleaseFile>();

        foreach (ReleaseFile file in manifest.Files)
        {
            string destination = ResolvePath(installDir, file.Path);

            bool alreadyCurrent = installedHashes.TryGetValue(file.Path, out string? hash)
                                  && string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase)
                                  && File.Exists(destination)
                                  && new FileInfo(destination).Length == file.Size;

            if (!alreadyCurrent) pending.Add(file);
        }

        long totalBytes = pending.Sum(f => f.WireSize);
        var counter = new ByteCounter();
        int nextIndex = -1;

        using var failureCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = failureCts.Token;

        async Task RunWorkerAsync()
        {
            while (true)
            {
                int index = Interlocked.Increment(ref nextIndex);

                if (index >= pending.Count) return;

                ReleaseFile file = pending[index];

                try
                {
                    await DownloadFileAsync(baseUrl, installDir, file, counter, totalBytes, progress, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    failureCts.Cancel();
                    throw;
                }

                progress.Report(new InstallProgress(counter.Value, totalBytes, file.Path, false));
            }
        }

        int workerCount = Math.Min(MaxParallelDownloads, pending.Count);

        if (workerCount > 0)
        {
            Task[] workers = new Task[workerCount];

            for (int i = 0; i < workers.Length; i++) workers[i] = Task.Run(RunWorkerAsync, CancellationToken.None);

            await Task.WhenAll(workers).ConfigureAwait(false);
        }

        if (installed is not null)
        {
            HashSet<string> currentPaths = manifest.Files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (ReleaseFile stale in installed.Files.Where(f => !currentPaths.Contains(f.Path)))
            {
                string path = ResolvePath(installDir, stale.Path);

                if (File.Exists(path)) File.Delete(path);
            }
        }

        WriteInstalled(installDir, manifest);
    }

    private static async Task DownloadFileAsync(
        string baseUrl,
        string installDir,
        ReleaseFile file,
        ByteCounter counter,
        long totalBytes,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        string destination = ResolvePath(installDir, file.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        string part = destination + ".part";
        string url = BuildUrl(baseUrl, file.IsPacked ? file.WirePath : file.Path);

        const int attempts = 3;
        var meter = new TransferMeter(counter);

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await TransferAsync(url, part, file, meter, totalBytes, progress, cancellationToken)
                    .ConfigureAwait(false);

                break;
            }
            catch (Exception ex) when (attempt < attempts
                                       && !cancellationToken.IsCancellationRequested
                                       && ex is HttpRequestException or IOException)
            {
                // Give back this attempt's bytes so the bar does not drift
                // upward as the resume re-reads what was already saved.
                meter.Reset();

                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
            }
        }

        string payload = part;
        string actualHash;

        if (file.IsPacked)
        {
            string unpacked = part + ".raw";

            progress.Report(new InstallProgress(counter.Value, totalBytes, file.Path, true));

            actualHash = await UnpackZstdAsync(part, unpacked, cancellationToken).ConfigureAwait(false);
            payload = unpacked;
        }
        else
        {
            progress.Report(new InstallProgress(counter.Value, totalBytes, file.Path, true));

            actualHash = await ComputeSha256Async(payload, cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(payload);
            File.Delete(part);
            throw new InvalidDataException($"{file.Path} failed its checksum. The download is corrupt, please retry.");
        }

        File.Move(payload, destination, overwrite: true);

        if (file.IsPacked) File.Delete(part);
    }

    // Hashes the unpacked bytes while they stream out, so the 8+ GB install
    // never has to be read a second time just to verify it.
    private static async Task<string> UnpackZstdAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);
        await using var decompressor = new ZstdSharp.DecompressionStream(input);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1 << 20];

        while (true)
        {
            int read = await decompressor.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (read == 0) break;

            hasher.AppendData(buffer, 0, read);

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return Convert.ToHexStringLower(hasher.GetHashAndReset());
    }

    private static async Task TransferAsync(
        string url,
        string partPath,
        ReleaseFile file,
        TransferMeter meter,
        long totalBytes,
        IProgress<InstallProgress> progress,
        CancellationToken cancellationToken)
    {
        long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        long expectedBytes = file.WireSize;

        if (existingBytes > expectedBytes)
        {
            File.Delete(partPath);
            existingBytes = 0;
        }

        if (expectedBytes == 0)
        {
            await File.WriteAllBytesAsync(partPath, Array.Empty<byte>(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (existingBytes == expectedBytes)
        {
            meter.Add(existingBytes);
            progress.Report(new InstallProgress(meter.Bytes, totalBytes, file.Path, true));
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        if (existingBytes > 0) request.Headers.Range = new RangeHeaderValue(existingBytes, null);

        using HttpResponseMessage response = await Http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        bool resume = existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent;

        if (!resume) existingBytes = 0;

        meter.Add(existingBytes);

        await using Stream remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var local = new FileStream(
            partPath,
            resume ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            131072,
            useAsync: true);

        byte[] buffer = new byte[131072];
        long lastReport = Environment.TickCount64;

        while (true)
        {
            int read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (read == 0) break;

            await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

            meter.Add(read);

            if (Environment.TickCount64 - lastReport >= 250)
            {
                lastReport = Environment.TickCount64;
                progress.Report(new InstallProgress(meter.Bytes, totalBytes, file.Path, false));
            }
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);

        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);

        return Convert.ToHexStringLower(hash);
    }

    private static void WriteInstalled(string installDir, ReleaseManifest manifest)
    {
        string path = Path.Combine(installDir, InstalledManifestFileName);
        string temp = path + ".tmp";

        File.WriteAllText(temp, JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonOptions) { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }

    private static string BuildUrl(string baseUrl, string relativePath) =>
        baseUrl.TrimEnd('/')
        + "/"
        + string.Join("/", relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    private static string ResolvePath(string installDir, string relativePath)
    {
        string root = Path.GetFullPath(installDir);
        string full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Release manifest contains an invalid path: {relativePath}");

        return full;
    }
}
