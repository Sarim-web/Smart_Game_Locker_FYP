using System.Diagnostics;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Enforcement;

/// <summary>
/// Closes a game when the play-time budget is used up.
///   Step 1: ask nicely — the same as clicking the window's X (the game can save / show "quit?").
///   Step 2: if it is still running after the grace period, end the process.
/// Only the game's own processes are touched:
///   - Steam / Epic / Riot / GOG games: processes inside the game's install folder (never the launcher itself)
///   - Manual games: only the exact .exe that was added (its folder might be a shared folder like Downloads)
/// NOTE: this runs inside GAMORAX (normal user rights). Tamper-proof enforcement is the job of the
/// teammate's Windows Service.
/// </summary>
public class GameCloser : IGameCloser
{
    public TimeSpan GracePeriod { get; } = TimeSpan.FromSeconds(10);

    public static bool IsGameProcess(string processPath, Game game) =>
        game.Source == GameSources.Manual && !string.IsNullOrEmpty(game.ExePath)
            ? GameLibraryService.SamePath(processPath, game.ExePath)
            : PlaytimeTracker.BelongsToGame(processPath, game);

    /// <summary>Process ids of the given games among the running processes.</summary>
    public List<int> FindGameProcesses(IEnumerable<Game> games, IEnumerable<(int Id, string Path)> running) =>
        running.Where(p => games.Any(g => IsGameProcess(p.Path, g))).Select(p => p.Id).Distinct().ToList();

    /// <summary>Step 1: polite close request. Returns how many windows were asked to close.</summary>
    public int RequestClose(IEnumerable<int> processIds)
    {
        int asked = 0;
        foreach (int id in processIds)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (p.CloseMainWindow()) asked++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* already gone */ }
        }
        return asked;
    }

    /// <summary>Step 2: ends whatever is still running. Returns how many processes were ended.</summary>
    public int ForceClose(IEnumerable<int> processIds)
    {
        int ended = 0;
        foreach (int id in processIds)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (p.HasExited) continue;
                p.Kill();
                ended++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // already gone, or not allowed (e.g. an elevated game): nothing more GAMORAX can do
            }
        }
        return ended;
    }
}
