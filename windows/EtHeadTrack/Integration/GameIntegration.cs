using Microsoft.Win32;

namespace EtHeadTrack.Integration;

internal sealed record GameIntegrationStatus(
    bool FreeTrackRegistered,
    bool NpClientRegistered,
    string LibraryPath,
    bool Ets2Running,
    bool ConflictingHeadTrackRunning);

internal static class GameIntegration
{
    public static GameIntegrationStatus Inspect()
    {
        var freeTrack = ReadPath(@"Software\FreeTrack\FreeTrackClient");
        var npClient = ReadPath(
            @"Software\NaturalPoint\NATURALPOINT\NPClient Location");
        var bestPath = Directory.Exists(npClient) ? npClient : freeTrack;

        return new GameIntegrationStatus(
            Directory.Exists(freeTrack) &&
                (File.Exists(Path.Combine(freeTrack, "freetrackclient64.dll")) ||
                 File.Exists(Path.Combine(freeTrack, "freetrackclient.dll"))),
            Directory.Exists(npClient) &&
                File.Exists(Path.Combine(npClient, "NPClient64.dll")),
            bestPath,
            System.Diagnostics.Process.GetProcessesByName("eurotrucks2").Length > 0,
            System.Diagnostics.Process.GetProcessesByName("HeadTrack").Length > 0);
    }

    private static string ReadPath(string key)
    {
        using var node = Registry.CurrentUser.OpenSubKey(key);
        return (node?.GetValue("Path") as string ?? "")
            .Replace('/', Path.DirectorySeparatorChar)
            .TrimEnd(Path.DirectorySeparatorChar);
    }
}
