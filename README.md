# CVE Tracker

Note this is just a MVP to try out some asp/c# coding since I have not touched it in a long time. This was also worked with the unsloth'd version of qwen8.3-flash-next. I will say doing this in a docker container was a bit wild since the last time I was installing this all on a windows computer with the schools liscenses.

A small sample application for tracking **CVEs** — what is affected, how severe it is, and where
each one stands on the road to remediation. It exists to explore one vertical slice of the modern
.NET stack end to end:

**ASP.NET Core 10 · Blazor Server · Entity Framework Core 9 (MariaDB) · Docker-only development**

There is no .NET SDK on the host: every build, test, migration and run happens inside containers.

---

## Quick start

```bash
docker compose up          # first run restores NuGet packages — give it a minute
```

| Where | URL | Notes |
|---|---|---|
| CVE Tracker | <http://localhost:5123> | app runs `dotnet watch`, edits hot-reload |
| Adminer | <http://localhost:8081> | server `db`, user/password/db `cvetracker` |

On first start the app waits for MariaDB, applies EF migrations, and seeds five well-known CVEs
(Log4Shell, Dirty Pipe, EternalBlue, MOVEit Transfer, PAN-OS GlobalProtect) so there is something
to look at.

Background mode and teardown:

```bash
docker compose up -d      # detach
docker compose logs -f app
docker compose down       # stop (data stays in the db-data volume)
docker compose down -v    # stop and wipe the database
```

The only prerequisite is Docker (Compose v2+).

## Pages

| Route | What it does |
|---|---|
| `/` | Counts: tracked, critical, open, KEV-sourced |
| `/cves` | Server-side search + severity/status filters, sortable columns, paging (10/page), two-click delete |
| `/cves/new` | Create form, with **Fetch from NVD** prefill |
| `/cves/{id}`, `/cves/{id}/edit` | Details and edit |
| `/cves/kev` | Browse the CISA KEV catalog in memory and import an entry |

## Commands

Everything runs through Compose so the toolchain, the database and the app always agree.

```bash
# Build / test / run
# One-off commands share bin/ and obj/ with the running app container, so stop it first
# (otherwise the build fails with MSB3027 "Text file busy").
docker compose stop app
docker compose run --rm app dotnet build CveTracker.slnx
docker compose run --rm app dotnet test
docker compose start app

# Run with hot reload — this is what `docker compose up` does (note --no-launch-profile)
docker compose run --rm app dotnet watch --project src/CveTracker.Web run --no-launch-profile

# EF Core migrations (dotnet-ef comes from dotnet-tools.json)
docker compose run --rm app bash -c 'dotnet tool restore && dotnet ef migrations add InitialCreate --project src/CveTracker.Web'
docker compose run --rm app bash -c 'dotnet tool restore && dotnet ef migrations list   --project src/CveTracker.Web'
docker compose run --rm app bash -c 'dotnet tool restore && dotnet ef database update   --project src/CveTracker.Web'
docker compose run --rm app bash -c 'dotnet tool restore && dotnet ef migrations script --project src/CveTracker.Web -o /src/migrations.sql'

# A plain shell inside the app image
docker compose run --rm app bash

# Talk to MariaDB directly
docker compose exec db mariadb -ucvetracker -pcvetracker cvetracker -e 'select CveId, Severity, Status from Cves;'
```

Note `--no-launch-profile` in the compose `app` command: the launch profile would make Kestrel bind
`localhost:5123` *inside* the container, so the published `5123:8080` port would serve nothing.
See [docs/docker-workflow.md](docs/docker-workflow.md).

## Project map

```
CveTracker.slnx                     solution (SDK 10 uses the .slnx format)
dotnet-tools.json                   pinned CLI tools: dotnet-ef 9.0.23
docker-compose.yml                  app (sdk:10.0 + bind mount) · db (mariadb:lts) · adminer

src/CveTracker.Web/
  Program.cs                        DI wiring: DbContext, CveService, typed HttpClients, pipeline
  Models/Cve.cs                     the entity + Severity/CveStatus enums + badge CSS
  Models/NvdLookupDtos.cs           DTOs mirroring the NVD API 2.0 JSON shape
  Models/KevDtos.cs                 DTOs for the CISA KEV catalog + KevVulnerability.ToCve()
  Data/CveTrackerDbContext.cs       DbSet, enum-as-string conversions, unique index on CveId
  Data/CveTrackerDbContextFactory.cs design-time factory for dotnet-ef
  Data/DatabaseBootstrapper.cs      wait for DB → MigrateAsync → seed sample CVEs
  Services/CveService.cs            CRUD + CveQuery.Filter/Sort (the list page's query logic)
  Services/NvdLookupClient.cs       typed HttpClient: fetch one CVE from NVD
  Services/KevCatalogClient.cs      typed HttpClient: KEV catalog, cached ~1 h
  Components/Pages/Cves/*.razor     List · New · Edit · Details · Kev
  Migrations/                       InitialCreate (generated)

tests/CveTracker.Tests/             xUnit + EF Core on in-memory SQLite — no containers needed
  SqliteFixture.cs                  one open connection per fixture, schema via EnsureCreated
  CveServiceTests.cs                uniqueness, normalisation, timestamps, enum round trip
  CveQueryTests.cs                  filtering, sorting, paging translated to SQL
```

### Request flow, in one paragraph

A Blazor Server page such as `/cves` is rendered on the server. During prerender and again inside
the persistent SignalR **circuit**, `LoadAsync()` asks `CveService` for an `IQueryable`, then
`CveQuery.Filter` / `Sort` add `WHERE` / `ORDER BY` and EF Core adds `LIMIT`/`OFFSET` — so the
database does the filtering, sorting and paging, not the browser. User actions (typing in the
search box, clicking a column header) travel over the circuit, re-run `LoadAsync()`, and Blazor
sends only the resulting DOM diff back to the client. No JavaScript, no separate Web API: the
razor component *is* the UI and the caller of the service layer.

## Data sources

| Source | Used for | Notes |
|---|---|---|
| [NVD API 2.0](https://nvd.nist.gov/developers/vulnerabilities) | prefill description, product, CVSS on the add form | `/rest/json/cves/2.0?cveId=…`; 5 requests / 30 s unauthenticated, 50 with a key (`Nvd__ApiKey`) |
| [CISA KEV](https://www.cisa.gov/known-exploited-vulnerabilities-catalog) | browse & import vulnerabilities exploited in the wild | ~2 MB JSON, cached in memory for an hour; needs a custom `User-Agent` |
| [OSV](https://osv.dev/) | not wired up | per-package advisories for open source; a natural extension, see [docs/cve-feeds.md](docs/cve-feeds.md) |

Because NVD stopped analysing most new CVEs on publication (2025 onwards), a fetched record often
has no CVSS score — the UI leaves it *Unknown* and you fill in severity, status and due date by hand.

### Optional: an NVD API key

```bash
# docker-compose.yml, app service
#   Nvd__ApiKey: "your-key"
# or appsettings.Development.json
{ "Nvd": { "ApiKey": "your-key" } }
```

## Learning notes

- [docs/blazor-server.md](docs/blazor-server.md) — render modes, circuits, prerender + `OnInitializedAsync`, `@bind`, `EditForm` validation, why no JS
- [docs/ef-migrations.md](docs/ef-migrations.md) — DbContext, design-time factory, generating/applying migrations **inside a container**, MariaDB specifics, enum-as-string
- [docs/di-and-http-clients.md](docs/di-and-http-clients.md) — service lifetimes, `AddDbContext` in a Blazor circuit, typed `HttpClient`s and `HttpClientFactory`
- [docs/docker-workflow.md](docs/docker-workflow.md) — the SDK-container workflow, bind mounts, file watchers, health checks, one-off `docker compose run` commands
- [docs/cve-feeds.md](docs/cve-feeds.md) — NVD / KEV / OSV: JSON shapes, rate limits, and the quirks each one forces on the code
- [docs/testing.md](docs/testing.md) — xUnit + EF Core on SQLite in memory, fixture lifetimes, what to test in this architecture

## Deliberately not here

This is a prototype, so the following are absent on purpose: authentication and per-user
visibility, HTTPS/TLS termination, a production multi-stage Dockerfile, pagination UI polish,
audit history, concurrency conflict handling, and CI. A real deployment would also need CVE
*affected-version ranges* (currently a single free-text product field) and soft deletes.
