using CveTracker.Web.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CveTracker.Tests;

/// <summary>
/// Shared test harness: the real CveTrackerDbContext on an in-memory SQLite database.
///
/// A "Filename=:memory:" SQLite database only exists while its connection stays open,
/// so we open one connection and hand every DbContext in the test the same connection.
/// Result: real EF Core SQL against a throwaway database — no MariaDB container needed
/// and no test runs leaking state.
///
/// (Caveat worth knowing: SQLite and MariaDB are not identical SQL dialects; queries
/// this simple translate to both. Integration tests against the real engine would use
/// Testcontainers.)
/// </summary>
public sealed class SqliteFixture : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Filename=:memory:");

    public DbContextOptions<CveTrackerDbContext> Options { get; private set; } = null!;

    /// <summary>Factory stand-in for the DI registration in Program.cs.</summary>
    public CveTrackerDbContext NewDb() => new(Options);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        Options = new DbContextOptionsBuilder<CveTrackerDbContext>()
            .UseSqlite(_connection)
            .Options;

        // Build the schema straight from the model — migrations are MariaDB-shaped
        // and are covered by the app's own startup instead.
        await using var db = new CveTrackerDbContext(Options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();
}
