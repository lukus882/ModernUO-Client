using System.Text.Json.Serialization;

namespace ModernUoLauncher.Models;

// ModernUoLauncher.json, published next to ModernUoLauncher.exe. Size and Sha256
// describe the executable itself, not a compressed payload.
public sealed class LauncherManifest
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
}
