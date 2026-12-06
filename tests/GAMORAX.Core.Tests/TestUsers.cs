using GAMORAX.Core.Domain.Entities;

namespace GAMORAX.Core.Tests;

/// <summary>Ready-made accounts for tests (no database row needed: the services only look at the role).</summary>
internal static class TestUsers
{
    public static readonly UserAccount Parent = new() { Username = "mom", DisplayName = "Mom", Role = UserRole.Parent };
    public static readonly UserAccount Ali = new() { Username = "ali", DisplayName = "Ali", Role = UserRole.Child };
    public static readonly UserAccount Sara = new() { Username = "sara", DisplayName = "Sara", Role = UserRole.Child };
}
