using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModernUoLauncher.Models;

namespace ModernUoLauncher.Services;

internal sealed record ClientSettingsSnapshot(string Ip, int Port, string? UoDirectory, string? LastServerName, string? ClientVersion);

internal static class ClientSettings
{
    private const string FileName = "settings.json";

    public static string PathFor(string clientExe) =>
        Path.Combine(Path.GetDirectoryName(clientExe) ?? ".", FileName);

    public static ClientSettingsSnapshot? TryRead(string clientExe)
    {
        try
        {
            string path = PathFor(clientExe);
            if (!File.Exists(path)) return null;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return null;

            string ip = root["ip"]?.GetValue<string>() ?? "";

            int port = 2593;
            if (root["port"] is JsonValue portValue)
            {
                if (portValue.TryGetValue(out int parsedPort)) port = parsedPort;
                else if (portValue.TryGetValue(out string? parsedText) && int.TryParse(parsedText, out int fromText)) port = fromText;
            }

            return new ClientSettingsSnapshot(
                ip,
                port,
                root["ultimaonlinedirectory"]?.GetValue<string>(),
                root["last_server_name"]?.GetValue<string>(),
                root["clientversion"]?.GetValue<string>());
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sets the shard address in the client's settings.json, leaving every other key untouched.
    /// </summary>
    public static void Apply(string clientExe, ShardEntry shard, string? uoDirectory, string? packRoot, string? clientVersion)
    {
        string path = PathFor(clientExe);
        JsonObject root;

        if (File.Exists(path))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"settings.json could not be read: {ex.Message}", ex);
            }
        }
        else
        {
            root = new JsonObject();
        }

        root["ip"] = NormalizeHost(shard.Host);
        root["port"] = shard.Port;

        if (!string.IsNullOrWhiteSpace(uoDirectory))
            root["ultimaonlinedirectory"] = uoDirectory;

        // Cleared means "auto": the client takes the version from the pack's manifest, which records
        // the client the pack was converted from. A value pins it, so data files are parsed the same
        // way on every launch even when a shard protocol expects a different number.
        if (string.IsNullOrWhiteSpace(clientVersion))
            root.Remove("clientversion");
        else
            root["clientversion"] = clientVersion.Trim();

        if (!string.IsNullOrWhiteSpace(packRoot) && File.Exists(Path.Combine(packRoot, "manifest.json")))
        {
            string? existingPackPath = root["pack"] is JsonValue packValue && packValue.TryGetValue(out string? packPath)
                ? packPath
                : null;

            // Replace a missing or broken path; never override packs the player set up elsewhere.
            if (string.IsNullOrWhiteSpace(existingPackPath) || !HasPackManifest(existingPackPath))
                root["pack"] = packRoot;

            // The pack is the client's only source of art, maps, statics, tiledata and hues; the
            // UO directory above is optional and feeds the few remaining loose-file reads. Nothing
            // else has to be switched on for it to be used.
        }

        string temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Fixes the address typos the client cannot survive: a comma typed instead
    /// of a dot, stray spaces from a copy/paste, a pasted tcp:// prefix.
    /// </summary>
    public static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return string.Empty;

        string value = host.Trim();

        if (value.StartsWith("tcp://", StringComparison.OrdinalIgnoreCase))
            value = value[6..];

        value = value.Replace(',', '.');
        value = new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray());
        value = value.TrimEnd('.');

        return value;
    }

    /// <summary>
    /// Mirrors the client's own parser (ClassicUO.Utility.ClientVersionHelper.IsClientVersionValid):
    /// 3 or 4 dot-separated parts, each 0-255, and at most one trailing letter a-z in the last part
    /// ("4.0.11c"). Two parts is rejected by the client, and a letter only counts before 5.0.7.
    /// Blank means auto: the client uses the version the asset pack was converted from.
    /// </summary>
    public static bool IsVersionText(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return true;

        string[] parts = version.Trim().Split('.');

        if (parts.Length is < 3 or > 4) return false;

        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            int digits = 0;

            while (digits < part.Length && char.IsAsciiDigit(part[digits])) digits++;

            if (digits == 0) return false;
            if (!int.TryParse(part.AsSpan(0, digits), out int number) || number is < 0 or > 255) return false;

            if (i < parts.Length - 1)
            {
                if (digits != part.Length) return false;

                continue;
            }

            if (part.Length - digits > 1) return false;

            if (part.Length == digits) continue;

            char letter = char.ToLowerInvariant(part[digits]);

            if (letter is < 'a' or > 'z') return false;
        }

        return true;
    }

    /// <summary>
    /// The version a pack was converted from (manifest.json "sourceClientVersion"), which is what
    /// the client falls back to when settings.json leaves "clientversion" empty. Null when there is
    /// no readable pack.
    /// </summary>
    public static string? PackVersion(string? packRoot)
    {
        if (string.IsNullOrWhiteSpace(packRoot)) return null;

        try
        {
            string manifest = Path.Combine(packRoot, "manifest.json");

            if (!File.Exists(manifest)) return null;

            return JsonNode.Parse(File.ReadAllText(manifest))?["sourceClientVersion"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when the address can be turned into a server connection. Websocket
    /// hosts keep their scheme; plain hosts must be a dotted name or IP.
    /// </summary>
    public static bool IsConnectableHost(string? host)
    {
        string value = NormalizeHost(host);

        if (value.Length == 0) return false;

        if (value.StartsWith("ws://", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            return true;

        if (value.IndexOfAny(new[] { ',', ';', '/', '\\', '@', '#', '?', ':' }) >= 0) return false;

        return value.Split('.').All(label =>
            label.Length > 0
            && !label.StartsWith('-')
            && !label.EndsWith('-'));
    }

    private static bool HasPackManifest(string path)
    {
        try
        {
            string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (File.Exists(Path.Combine(trimmed, "manifest.json"))) return true;

            string? parent = Path.GetDirectoryName(trimmed);

            return !string.IsNullOrEmpty(parent) && File.Exists(Path.Combine(parent, "manifest.json"));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }
}
