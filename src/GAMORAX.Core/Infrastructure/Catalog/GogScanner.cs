using Microsoft.Win32;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// GOG Galaxy: each installed game has a registry key under
/// HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\&lt;gameID&gt; with gameName, path and exe.
/// </summary>
public class GogScanner : ILauncherScanner
{
    public string LauncherName => GameSources.Gog;

    public List<Game> Scan()
    {
        var games = new List<Game>();
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root == null) return games;

        foreach (string id in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(id);
            string name = key?.GetValue("gameName") as string ?? "";
            string path = key?.GetValue("path") as string ?? "";
            string exe = key?.GetValue("exe") as string ?? "";

            if (name == "" || !File.Exists(exe)) continue;

            games.Add(new Game
            {
                Name = name,
                Source = GameSources.Gog,
                LauncherId = id,
                InstallPath = path,
                ExePath = exe,
                LaunchTarget = exe
            });
        }
        return games;
    }
}
