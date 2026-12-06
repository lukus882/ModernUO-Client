namespace ModernUoLauncher.Models;

public sealed class LauncherConfig
{
    public string? SelectedShardId { get; set; }
    public string ClientPath { get; set; } = "";
    public string UoPath { get; set; } = "";
    public string ClientVersion { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public string UpdateUrl { get; set; } = "";
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool? WindowMaximized { get; set; }
    public List<ShardEntry> Shards { get; set; } = new();
}
