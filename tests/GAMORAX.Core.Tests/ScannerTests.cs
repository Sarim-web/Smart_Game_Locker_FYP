using GAMORAX.Core.Domain.Entities;
using GAMORAX.Core.Infrastructure.Catalog;


namespace GAMORAX.Core.Tests;

/// <summary>
/// Scanner tests use FAKE launcher folders created in a temp directory,
/// so they do not depend on what is installed on the test PC.
/// </summary>
public class ScannerTests
{
    [Fact]
    public void Steam_ReadsManifests_FromAllLibraries_AndSkipsTools()
    {
        using var temp = new TempFolder();
        string steam = temp.Sub("Steam");
        string extraLib = temp.Sub("SteamLibrary2");
        string steamApps = temp.Sub("Steam", "steamapps");
        string extraApps = temp.Sub("SteamLibrary2", "steamapps");

        File.WriteAllText(Path.Combine(steamApps, "libraryfolders.vdf"),
            $"\"libraryfolders\"\n{{\n \"0\" {{ \"path\" \"{steam.Replace("\\", "\\\\")}\" }}\n \"1\" {{ \"path\" \"{extraLib.Replace("\\", "\\\\")}\" }}\n}}");

        WriteAcf(steamApps, "730", "Counter-Strike 2", "Counter-Strike Global Offensive");
        WriteAcf(extraApps, "570", "Dota 2", "dota 2 beta");
        WriteAcf(steamApps, "228980", "Steamworks Common Redistributables", "Steamworks Shared");   // tool -> skipped
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_999.acf"), "\"AppState\" { \"appid\" \"999\" \"name\" \"Deleted\" \"installdir\" \"Gone\" }"); // folder missing -> skipped

        // Cover art in the newer Steam cache layout
        string cover = Path.Combine(temp.Sub("Steam", "appcache", "librarycache", "730"), "library_600x900.jpg");
        File.WriteAllText(cover, "fake");

        var games = new SteamScanner(steam).Scan();

        Assert.Equal(new[] { "570", "730" }, games.Select(g => g.LauncherId).OrderBy(x => x));
        var cs2 = games.Single(g => g.LauncherId == "730");
        Assert.Equal("Counter-Strike 2", cs2.Name);
        Assert.Equal("steam://rungameid/730", cs2.LaunchTarget);
        Assert.Equal(cover, cs2.CoverImagePath);
    }

    private static void WriteAcf(string steamApps, string appId, string name, string installDir)
    {
        Directory.CreateDirectory(Path.Combine(steamApps, "common", installDir));
        File.WriteAllText(Path.Combine(steamApps, $"appmanifest_{appId}.acf"),
            $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{appId}\"\n\t\"name\"\t\t\"{name}\"\n\t\"installdir\"\t\t\"{installDir}\"\n}}");
    }

    [Fact]
    public void Steam_MissingSteamFolder_ReturnsEmptyList()
    {
        Assert.Empty(new SteamScanner(@"Z:\does\not\exist").Scan());
    }

    [Fact]
    public void Epic_ReadsGames_SkipsEnginesAndBrokenFiles()
    {
        using var temp = new TempFolder();
        string manifests = temp.Sub("Manifests");
        string fortnite = temp.Sub("Fortnite");
        string engine = temp.Sub("UE_5");
        File.WriteAllText(Path.Combine(fortnite, "FortniteLauncher.exe"), "x");

        File.WriteAllText(Path.Combine(manifests, "a.item"), $$"""
            { "DisplayName": "Fortnite", "AppName": "Fortnite", "InstallLocation": "{{fortnite.Replace("\\", "\\\\")}}",
              "LaunchExecutable": "FortniteLauncher.exe", "CatalogNamespace": "fn", "CatalogItemId": "4fe7",
              "AppCategories": ["public", "games", "applications"] }
            """);
        File.WriteAllText(Path.Combine(manifests, "b.item"), $$"""
            { "DisplayName": "Unreal Engine", "AppName": "UE_5.3", "InstallLocation": "{{engine.Replace("\\", "\\\\")}}",
              "LaunchExecutable": "UnrealEditor.exe", "AppCategories": ["engines"] }
            """);
        File.WriteAllText(Path.Combine(manifests, "c.item"), "{ broken json");

        var games = new EpicScanner(manifests).Scan();

        var game = Assert.Single(games);
        Assert.Equal("Fortnite", game.Name);
        Assert.Equal(GameSources.Epic, game.Source);
        Assert.Equal(Path.Combine(fortnite, "FortniteLauncher.exe"), game.ExePath);
        Assert.Contains("fn%3A4fe7%3AFortnite", game.LaunchTarget);
    }

    [Fact]
    public void Riot_ReadsProductSettings_AndLaunchesThroughRiotClient()
    {
        using var temp = new TempFolder();
        string riotData = temp.Sub("Riot Games");
        string clientDir = temp.Sub("RiotClient");
        string client = Path.Combine(clientDir, "RiotClientServices.exe");
        File.WriteAllText(client, "x");
        File.WriteAllText(Path.Combine(riotData, "RiotClientInstalls.json"),
            $"{{ \"rc_default\": \"{client.Replace("\\", "/")}\" }}");

        string valorant = temp.Sub("VALORANT", "live");
        string meta = temp.Sub("Riot Games", "Metadata", "valorant.live");
        File.WriteAllText(Path.Combine(meta, "valorant.live.product_settings.yaml"),
            $"product_install_full_path: \"{valorant.Replace("\\", "/")}\"\nproduct_install_root: \"x\"");
        temp.Sub("Riot Games", "Metadata", "riot_client");   // the client itself is ignored

        var game = Assert.Single(new RiotScanner(riotData).Scan());

        Assert.Equal("VALORANT", game.Name);
        Assert.Equal("valorant.live", game.LauncherId);
        Assert.Equal(client, game.LaunchTarget);
        Assert.Equal("--launch-product=valorant --launch-patchline=live", game.LaunchArguments);
    }

    [Fact]
    public void GameScanner_OneFailingLauncher_DoesNotStopTheOthers()
    {
        var scanner = new GameScanner(new List<ILauncherScanner> { new FailingScanner(), new FixedScanner() });

        var result = scanner.ScanAll();

        Assert.Single(result.Games);
        Assert.Contains("Broken", result.Problems.Single());
    }

    [Fact]
    public void FindMainExe_IgnoresUninstallers_AndPicksBiggestExe()
    {
        using var temp = new TempFolder();
        File.WriteAllBytes(Path.Combine(temp.Path, "unins000.exe"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(temp.Path, "Game.exe"), new byte[3000]);
        File.WriteAllBytes(Path.Combine(temp.Path, "small.exe"), new byte[10]);

        Assert.Equal(Path.Combine(temp.Path, "Game.exe"), ScanHelpers.FindMainExe(temp.Path));
    }

    [Theory]
    [InlineData(@"C:\Downloads\SuperTuxKart-1.5-installer-x86_64.exe", true)]
    [InlineData(@"C:\Downloads\setup.exe", true)]
    [InlineData(@"C:\Games\X\unins000.exe", true)]
    [InlineData(@"C:\Program Files\SuperTuxKart 1.5\supertuxkart.exe", false)]
    public void LooksLikeInstaller_DetectsSetupFiles(string path, bool expected) =>
        Assert.Equal(expected, GameScanner.LooksLikeInstaller(path));

    private class FailingScanner : ILauncherScanner
    {
        public string LauncherName => "Broken";
        public List<Game> Scan() => throw new UnauthorizedAccessException("access denied");
    }

    private class FixedScanner : ILauncherScanner
    {
        public string LauncherName => "Fixed";
        public List<Game> Scan() => new() { new Game { Name = "Ok", LaunchTarget = "x" } };
    }
}
