using GAMORAX.Core.Application.Accounts;
using GAMORAX.Core.Application.Enforcement;
using GAMORAX.Core.Application.Library;
using GAMORAX.Core.Application.Sessions;
using GAMORAX.Core.Infrastructure.Catalog;

namespace GAMORAX.UI;

/// <summary>
/// Everything the screens need from the backend, as INTERFACES only. The screens never create
/// services themselves and never see the concrete classes, so an implementation can be swapped
/// (e.g. a Windows Service client instead of the local code) without touching the screens.
/// </summary>
public sealed record AppServices(
    IAuthService Auth,
    IGameLibrary Library,
    IPlaytimeTracker Tracker,
    IPlayTimeBudget Budget,
    ITimeLimitSettings Limits,
    IGameScanner Scanner,
    IGameCloser Closer,
    IHomeClock Clock)
{
    /// <summary>The composition root: the ONE place where concrete classes are chosen.</summary>
    public static AppServices CreateLocal(string dataFolder) => new(
        new AuthService(dataFolder),
        new GameLibraryService(dataFolder),
        new PlaytimeTracker(dataFolder),
        new PlayTimeBudget(dataFolder),
        new TimeLimitSettings(dataFolder),
        new GameScanner(),
        new GameCloser(),
        new HomeClock(dataFolder));
}
