using System.Text.Json.Serialization;

namespace ModernUoLauncher.Models;

public sealed class ReleaseFile
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";

    // Set when the file is served compressed; Size and Sha256 always describe
    // the unpacked file that ends up on disk. PackedPath is only present when
    // the download name differs from <path>.zst (dot names IIS will not serve).
    [JsonPropertyName("packed")] public string? Packed { get; set; }
    [JsonPropertyName("packedSize")] public long PackedSize { get; set; }
    [JsonPropertyName("packedPath")] public string? PackedPath { get; set; }

    [JsonIgnore] public bool IsPacked => string.Equals(Packed, "zstd", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore] public string WirePath => string.IsNullOrEmpty(PackedPath) ? Path + ".zst" : PackedPath;

    [JsonIgnore] public long WireSize => IsPacked ? PackedSize : Size;
}

public sealed class ReleaseManifest
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("generatedUtc")] public DateTimeOffset GeneratedUtc { get; set; }
    [JsonPropertyName("files")] public List<ReleaseFile> Files { get; set; } = new();
}
