using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Application.Enforcement;

/// <summary>
/// Closes games when a child's time is used up. Implemented by <see cref="GameCloser"/> (inside GAMORAX);
/// later the Windows Service can provide a tamper-proof version behind the same interface.
/// </summary>
public interface IGameCloser
{
    /// <summary>How long a game gets to close by itself before it is ended.</summary>
    TimeSpan GracePeriod { get; }

    List<int> FindGameProcesses(IEnumerable<Game> games, IEnumerable<(int Id, string Path)> running);
    int RequestClose(IEnumerable<int> processIds);
    int ForceClose(IEnumerable<int> processIds);
}
