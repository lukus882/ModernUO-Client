using System.IO;
using System.Text.Json;
using ModernUoLauncher.Models;

namespace ModernUoLauncher.Services;

internal static class LauncherConfigStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public static string FilePath { get; } = ResolveFilePath();

    public static LauncherConfig Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new LauncherConfig();

            string text = File.ReadAllText(FilePath);

            return string.IsNullOrWhiteSpace(text)
                ? new LauncherConfig()
                : JsonSerializer.Deserialize<LauncherConfig>(text, Options) ?? new LauncherConfig();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new LauncherConfig();
        }
    }

    public static void Save(LauncherConfig config)
    {
        try
        {
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(config, Options));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Portable installs can live in read-only folders; the shard list just won't persist.
        }
    }

    private static string ResolveFilePath()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "launcher.json");

        try
        {
            using (new FileStream(Path.Combine(AppContext.BaseDirectory, ".write-test"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return beside;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Distribution.InstallFolderName);
            Directory.CreateDirectory(dir);

            return Path.Combine(dir, "launcher.json");
        }
    }
}
