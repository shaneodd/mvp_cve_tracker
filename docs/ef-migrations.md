# Entity Framework Core and migrations — in a container

## The model and the DbContext

`Models/Cve.cs` is a plain class; nothing in it mentions a database except data annotations used for
*validation* (`[Required]`, `[RegularExpression]`, `[Range]`, `[StringLength]`), which EF also reads
for column lengths. Everything about how it maps to MariaDB lives in the context:

```csharp
public class CveTrackerDbContext(DbContextOptions<CveTrackerDbContext> options) : DbContext(options)
{
    public DbSet<Cve> Cves => Set<Cve>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var cve = modelBuilder.Entity<Cve>();

        // Uniqueness enforced by the database, not by "check then insert" in code.
        cve.HasIndex(x => x.CveId).IsUnique();

        // Store enums as readable text ("Critical") instead of magic numbers (4).
        cve.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
        cve.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
    }
}
```

Two ideas worth naming:

- **Convention over configuration.** `DbSet<Cve> Cves` → table `Cves`, properties keep their CLR names
  (`CveId`, `CvssScore` → nullable `double`, `DateOnly?` → `date`, unbounded `string` → `longtext`
  unless `[StringLength]`/`HasMaxLength` says otherwise). Pomelo only snake-cases if you opt in with
  `UseSnakeCaseNamingConvention()`. The fluent API below is therefore reserved for what conventions
  cannot know.
- **Value conversions.** `HasConversion<string>()` makes the column `varchar` and translates both ways.
  Browsing the table in Adminer shows `Critical` rather than `4`. The cost: `ORDER BY severity` sorts
  alphabetically, not by logical order — visible in `CveQueryTests.Sort_by_severity_ascending_puts_unknown_low_first`.
  A production schema would store the number and expose a generated/virtual column for reading.

The unique index is the *only* correct place for the business rule "one row per CVE id": two parallel
requests that both pass a `WHERE CveId = …` check would otherwise insert duplicates.
`CveService` catches the resulting `DbUpdateException` and rethrows `InvalidOperationException` with a
message the form can show.

The table that comes out of `InitialCreate` (`docker compose exec db mariadb … -e 'describe Cves;'`):

```
Id              int(11)       NO  PRI  auto_increment
CveId           varchar(32)   NO  UNI
Description     varchar(4000) NO
Severity        varchar(20)   NO
CvssScore       double        YES
AffectedProduct varchar(200)  NO
Status          varchar(20)   NO
DueDate         date          YES
Notes           varchar(2000) YES
CreatedAt       datetime(6)   NO
UpdatedAt       datetime(6)   NO
```

## Registering the context (runtime)

```csharp
builder.Services.AddDbContext<CveTrackerDbContext>(options =>
    options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));
```

`AddDbContext` registers the context as **scoped** and `DbContextOptions<T>` as a singleton.

`ServerVersion.AutoDetect` opens a connection at startup to ask MariaDB which version it is — Pomelo
needs that to decide which SQL dialect, JSON functions and column types to generate. It means the
database must be reachable when the *first* options object is built. Alternatives that avoid the round
trip: `ServerVersion.Create(new Version(11, 8, 0), ServerType.MariaDb)` (what the design-time factory
uses) or the string form `"Auto:ServerVersion=11.8.0-mariadb"`.

## Generating migrations — inside the container

`dotnet ef` is a local tool pinned in `dotnet-tools.json`:

```bash
docker compose run --rm app bash -c \
  'dotnet tool restore && dotnet ef migrations add InitialCreate --project src/CveTracker.Web'
```

- `dotnet tool restore` installs `dotnet-ef 9.0.23` into the container (cached in the `dotnet-cli`
  volume), because the SDK image does not ship it.
- `dotnet ef` **builds the project and executes it** to inspect the model. At design time there is no
  running host, so it looks for either a `Program` that resolves `GetService<DbContext>()` (the
  `Microsoft.EntityFrameworkCore.Design` package makes that work) or a design-time factory:

```csharp
public class CveTrackerDbContextFactory : IDesignTimeDbContextFactory<CveTrackerDbContext>
{
    public CveTrackerDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CveTrackerDbContext>()
            .UseMySql("Server=db;Port=3306;Database=cvetracker;User=cvetracker;Password=cvetracker;",
                      ServerVersion.Create(new Version(11, 8, 0), ServerType.MariaDb))
            .Options;
        return new CveTrackerDbContext(options);
    }
}
```

The factory exists so `dotnet ef` can run without booting the web app (and without `AutoDetect`,
which would need the `db` host name to resolve — it only resolves *inside* the compose network, which
`docker compose run` gives us).

Generating a migration does **not** touch the database. It writes C# `Up`/`Down` classes:

```
Migrations/20261209001501_InitialCreate.cs
Migrations/20261209001501_InitialCreate.Designer.cs
Migrations/CveTrackerDbContextModelSnapshot.cs
```

The snapshot is what later `migrations add` commands diff against — commit it.

Other commands you will actually use (`docs/docker-workflow.md` has the container wrappers):

```bash
dotnet ef migrations list      # what has and has not been applied
dotnet ef migrations script    # emit SQL instead of applying
dotnet ef database update      # apply now, from the CLI
dotnet ef migrations remove    # undo the last, never-applied migration
```

## Applying migrations at startup (prototype choice)

```csharp
// Data/DatabaseBootstrapper.cs — called from Program.cs before app.RunAsync()
for (var attempt = 1; ; attempt++)
{
    try { await db.Database.MigrateAsync(ct); break; }
    catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested)
    {
        logger.LogWarning("Database not ready (attempt {Attempt}/{Max}): {Message}", …);
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
    }
}

if (!await db.Cves.AnyAsync(ct))
{
    db.Cves.AddRange(SeedCves());
    await db.SaveChangesAsync(ct);
}
```

`MigrateAsync` applies any pending migrations in order, creating the `__EFMigrationsHistory` table as
needed. The retry loop exists because `docker compose up` starts containers in parallel: `depends_on`
with `condition: service_healthy` covers most of it, but MariaDB can still refuse connections
momentarily. Complementary belt: the compose `db` healthcheck plus `start_period` on the app.

**Why this is a prototype shortcut.** With several instances or a real deployment, "everyone migrates
at boot" races and couples deployment to the app's lifetime. Normal practice is an explicit step —
a CI job, an init container, or `dotnet ef database update` as a dedicated
`docker compose run --rm app …` before rolling new app containers. Seeding likewise belongs in an
idempotent migration or a one-off job; here it is guarded by `AnyAsync()` so it runs exactly once.

## Things that bit me

| Symptom | Cause / fix |
|---|---|
| `ServerVersion.CreateVersion(11, 8, 0)` does not compile | The API is `ServerVersion.Create(new Version(11, 8, 0), ServerType.MariaDb)`, and `ServerType` comes from `Pomelo.EntityFrameworkCore.MySql.Infrastructure` — not from `Microsoft.EntityFrameworkCore.Storage`. |
| `dotnet ef` says "No designs were found" | Missing `Microsoft.EntityFrameworkCore.Design` package (same major version as EF Core), or the factory/`Program` cannot be executed. |
| Pomelo refuses to build the model | `UseMySql` needs a `ServerVersion`; with `AutoDetect` the DB must be up. |
| Files created by the container are owned by `root` | The compose `app` container runs as root, so generated migrations land as `root:root` and the editor on the host cannot change them. Fix: `docker run --rm -v "$PWD":/src mcr.microsoft.com/dotnet/sdk:10.0 chown -R 1000:1000 /src`. |
| `NU1902` warnings about MySqlConnector | Pomelo 9.0.0 pulls MySqlConnector 2.4.0, which has a moderate advisory. Acceptable for a prototype; a real app would pin a patched MySqlConnector. |
| EF Core 9 but SDK 10 | Normal. Package versions are independent of the TFM: `net10.0` + `Microsoft.EntityFrameworkCore.* 9.0.23`, because the MariaDB provider (Pomelo) currently targets EF Core 9. `dotnet-ef` is pinned to the same 9.0.x line to keep the tool and library in step. |
