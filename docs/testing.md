# Testing a Blazor Server + EF Core app without a database server

`tests/CveTracker.Tests` is a plain xUnit project (`dotnet new xunit`) referencing the web project —
no separate runner is needed. Because it references `CveTracker.Web`, building it builds the app, so
the running `dotnet watch` container holds the apphost file open:

```bash
docker compose stop app                                   # release bin/Debug/…/CveTracker.Web
docker compose run --rm app dotnet test
docker compose start app
docker compose run --rm app dotnet test --filter CveQueryTests
docker compose run --rm app dotnet test --logger "console;verbosity=detailed"
```

Without the `stop` step the build fails with `MSB3027 … Text file busy` — the same `bin/` directory is
being written by one container and executed by another.

## Why SQLite in-memory instead of MariaDB

Spinning up MariaDB per test run is slower and couples the suite to a running daemon. EF Core's SQLite
provider gives a real relational engine — real SQL translation, a real unique index, real transactions
— in a database that vanishes when the connection closes:

```csharp
public sealed class SqliteFixture : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Filename=:memory:");

    public DbContextOptions<CveTrackerDbContext> Options { get; private set; } = null!;

    /// <summary>Factory stand-in for the DI registration in Program.cs.</summary>
    public CveTrackerDbContext NewDb() => new(Options);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();                       // kept open for the whole fixture
        Options = new DbContextOptionsBuilder<CveTrackerDbContext>()
            .UseSqlite(_connection).Options;

        await using var db = new CveTrackerDbContext(Options);
        await db.Database.EnsureCreatedAsync();              // not MigrateAsync — see below
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();
}
```

Three details that are easy to get wrong:

- **`Filename=:memory:` lives only as long as a connection is open**, and EF opens/closes a connection
  around every operation. Holding one connection open for the fixture lifetime is what keeps the
  database — and therefore every `NewDb()` — pointing at the same data.
- **`EnsureCreatedAsync`, not `MigrateAsync`.** The migrations are MariaDB-shaped SQL from Pomelo;
  replaying them against SQLite fails. `EnsureCreated` builds the schema straight from the model, which
  is what tests of *queries and services* need. Migration correctness is not covered here — read
  `dotnet ef migrations script`, or add a Testcontainers-based integration test later.
- **SQLite ≠ MariaDB.** `Contains` → `instr()` on SQLite (case-sensitive) versus `LIKE` with a
  case-insensitive collation on MariaDB, for instance. That difference is used deliberately below.

## Test classes and fixture scope

Both classes declare `IClassFixture<SqliteFixture>`, so each class gets **its own** fixture — its own
connection and its own database — and classes can run in parallel safely. Inside a class the fixture is
shared by all tests, which forces discipline:

```csharp
public class CveQueryTests : IClassFixture<SqliteFixture>, IAsyncLifetime
{
    public CveQueryTests(SqliteFixture fixture)
    {
        _fixture = fixture;
        _service = new CveService(_fixture.NewDb);      // the same Func<> shape DI uses
    }

    // IAsyncLifetime runs per test (xUnit creates a new class instance each time),
    // so seeding must be idempotent: clear, then insert the same four rows.
    public async Task InitializeAsync()
    {
        await using (var db = _fixture.NewDb()) await db.Cves.ExecuteDeleteAsync();
        await _service.AddAsync(New("CVE-2021-44228", … Severity.Critical, CveStatus.Remediated, …));
        // …three more
    }
}
```

`CveServiceTests` takes the lighter route: no per-test teardown, just a unique CVE id per test
(`CVE-2099-10001`, `…-10002`, …) so the shared database never collides.

## Testing the service through its factory

`CveService` depends on `Func<CveTrackerDbContext>`, not on a context, which is exactly why it is
testable without a container: the test supplies the same shape that DI supplies per request.

```csharp
[Fact]
public async Task AddAsync_rejects_duplicate_cve_id()
{
    await _service.AddAsync(Sample("CVE-2099-10002"));
    await Assert.ThrowsAsync<InvalidOperationException>(
        () => _service.AddAsync(Sample("CVE-2099-10002")));
}
```

The duplicate test documents an architectural point: the *database unique index* is the gatekeeper and
`CveService` only translates the resulting `DbUpdateException` into a message the form can display.

`AddAsync_normalises_id_and_sets_timestamps` checks trimming/upper-casing of `cve-2099-10001` and that
`CreatedAt == UpdatedAt` on insert; `UpdateAsync_changes_fields_and_refreshes_updated_at` is its twin.
`Severity_survives_the_enum_to_string_database_round_trip` reads the row back through a **fresh**
context, so the assertion cannot pass on an entity that was merely still tracked in memory:

```csharp
await using var db = _fixture.NewDb();
var stored = await db.Cves.SingleAsync(x => x.Id == created.Id);
Assert.Equal(Severity.High, stored.Severity);
```

## Testing query semantics on the "wrong" database

`CveQueryTests` is where SQLite is genuinely useful rather than merely convenient: `Contains` becomes
`instr()`, which is case-sensitive. A search test that passes there cannot be relying on MariaDB's
insensitive collation:

```csharp
// CveQuery lower-cases both sides on purpose: string.Contains maps to instr(),
// which would be case-sensitive on SQLite and case-insensitive on MariaDB.
var byProduct = await CveQuery.Filter(_service.Queryable(), "fortios", null, null).ToListAsync();
Assert.Equal(new[] { "CVE-2024-21762" }, byProduct.Select(x => x.CveId));
```

The sorting test does the same for the enum-as-string decision: `Severity` sorts *alphabetically*, not
by logical order, and the test asserts the accepted behaviour rather than hiding it.
`Sort_by_due_date_descending_then_page` pages with `Skip`/`Take` and asserts both pages' id order, so a
missing `OrderBy` (which makes paging non-deterministic) fails loudly.

## What is deliberately *not* tested

- **No bUnit component tests.** Rendering a `.razor` page needs bUnit plus fakes for
  `NavigationManager` and the DI-provided services; the pages here are thin and the logic they use is
  covered at service level, so the pages are verified by hand in a browser.
- **No HTTP handler fakes** for `NvdLookupClient` / `KevCatalogClient`. The natural next step, in one
  sketch: subclass `HttpMessageHandler`, override `SendAsync` to return a canned
  `HttpResponseMessage`, then
  `new NvdLookupClient(new HttpClient(fake), NullLogger<NvdLookupClient>.Instance)` and assert the
  mapped result — a 503 → `NvdLookupOutcome.RateLimited` case and a missing-metrics → `Unknown` case
  would cover the two rules most likely to break.
- **No MariaDB integration tests**, no Testcontainers, no coverage tooling, no CI.

## Conventions used

`Method_Scenario_Expectation` names (`UpdateAsync_rejects_id_taken_by_another_record`), Arrange / Act /
Assert separated by blank lines, and `Assert.Equal(expected, actual)` in that order — the argument
order that yields a readable "expected X, got Y" failure message.
