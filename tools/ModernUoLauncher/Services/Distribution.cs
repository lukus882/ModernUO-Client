namespace ModernUoLauncher.Services;

internal static class Distribution
{
    // Public URL of the folder that hosts latest.json and the client files. Empty until this client has a feed of its
    // own: https://evorealmuo.com/download/client/ serves the Mecs build (its latest.json lists MecsClient.exe, not
    // cuo.exe) and shares that folder with package-client.ps1/publish-client.ps1 in the Mecs repo, so publishing here
    // would overwrite it. A ModernUO feed needs its own path, and one ending in /client, because SelfUpdater strips
    // that segment to find the launcher manifest beside it: https://host/download/modernuo/client/.
    public const string DefaultUpdateUrl = "";

    // The executable a release must contain for it to be this client's.
    public const string ClientExeName = "cuo.exe";

    public const string InstallFolderName = "ModernUO";

    public const string StandaloneFolderName = "ModernUO Client";
}
