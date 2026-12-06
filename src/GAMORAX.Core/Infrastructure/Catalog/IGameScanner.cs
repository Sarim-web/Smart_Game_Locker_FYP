namespace GAMORAX.Core.Infrastructure.Catalog;

/// <summary>
/// Finds installed games on this PC. Implemented by <see cref="GameScanner"/> (Steam, Epic, Riot, GOG);
/// the teammate's identification module can replace it behind the same interface.
/// </summary>
public interface IGameScanner
{
    ScanResult ScanAll();
}
