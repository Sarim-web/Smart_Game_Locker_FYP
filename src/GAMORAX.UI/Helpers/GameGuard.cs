using GAMORAX.Core.Application.Enforcement;

namespace GAMORAX.UI.Helpers;

/// <summary>
/// Closes the games that <see cref="GameRules"/> says must close: first a polite request (like the window's X),
/// then, if a game is still running after the grace period, it is ended. Used by the dashboard and by the
/// login screen (nobody signed in), so the rules are the same everywhere.
/// </summary>
public class GameGuard
{
    private readonly IGameCloser _closer;
    private readonly Dictionary<int, DateTime> _asked = new();   // process id -> when it was asked to close (UTC)

    public GameGuard(IGameCloser closer) => _closer = closer;

    /// <summary>Applies the list. Returns a message to show when a game is newly asked to close, otherwise null.</summary>
    public string? Apply(List<GameToClose> mustClose)
    {
        var now = DateTime.UtcNow;
        var ids = mustClose.Select(g => g.ProcessId).ToHashSet();
        foreach (int gone in _asked.Keys.Where(id => !ids.Contains(id)).ToList()) _asked.Remove(gone);   // closed already

        var fresh = mustClose.Where(g => !_asked.ContainsKey(g.ProcessId)).ToList();
        if (fresh.Count > 0)
        {
            _closer.RequestClose(fresh.Select(g => g.ProcessId));
            foreach (var g in fresh) _asked[g.ProcessId] = now;
        }

        var overdue = _asked.Where(a => now - a.Value >= _closer.GracePeriod).Select(a => a.Key).ToList();
        if (overdue.Count > 0) _closer.ForceClose(overdue);

        return fresh.Count == 0 ? null : Message(fresh);
    }

    private static string Message(List<GameToClose> games)
    {
        // One message for the most important reason; several processes of one game show its name once.
        var first = games.OrderBy(g => g.Reason).First();
        string names = string.Join(", ", games.Where(g => g.Reason == first.Reason).Select(g => g.GameName).Distinct());
        return first.Reason switch
        {
            CloseReason.SignedOut => $"Sign in to GAMORAX to play — closing {names}",
            CloseReason.Locked => $"{names} is locked by the parent — closing it",
            CloseReason.NotInLibrary => $"{names} is not in the GAMORAX library — closing it. Use Auto-Detect Games, then ask a parent to unlock it.",
            _ => $"Today's play time is used up — closing {names}"
        };
    }
}
