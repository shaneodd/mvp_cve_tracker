# Developing .NET entirely inside Docker

No .NET SDK on the host. The SDK lives in `mcr.microsoft.com/dotnet/sdk:10.0` and every command —
restore, build, test, migrate, run — executes in that image against the bind-mounted working copy.
`git`, `docker` and an editor are the only host requirements.

## Two shapes of container command

**Long-running, part of the stack** — `docker compose up` starts the `app` service:

```yaml
app:
  image: mcr.microsoft.com/dotnet/sdk:10.0
  working_dir: /src
  command: >
    bash -c "dotnet tool restore &&
             dotnet watch --project src/CveTracker.Web/CveTracker.Web.csproj run --no-launch-profile"
  volumes:
    - .:/src
    - nuget-packages:/root/.nuget/packages
    - dotnet-cli:/root/.dotnet
  ports:
    - "5123:8080"
```

**One-off commands** — `docker compose run --rm` starts a *new* container from the same service
definition, runs the command, then deletes the container:

```bash
docker compose run --rm app bash                        # a shell in the same world
docker compose run --rm app dotnet build CveTracker.slnx
docker compose run --rm app dotnet test
docker compose run --rm app bash -c 'dotnet tool restore && dotnet ef migrations list --project src/CveTracker.Web'
```

`run` ignores `ports` by default (so it cannot clash with the already-running app) but does apply
`volumes` and `environment`: the one-off command sees the same source, package cache and connection
string. That symmetry is the main reason to use `compose run` rather than ad-hoc `docker run`.

When there is no service to borrow (fixing ownership, scaffolding a new project), plain `docker run`
with an explicit mount is enough:

```bash
docker run --rm -v "$PWD":/src -w /src -e HOME=/tmp mcr.microsoft.com/dotnet/sdk:10.0 \
  bash -c 'dotnet new console -o Scratch'
docker run --rm -v "$PWD":/src mcr.microsoft.com/dotnet/sdk:10.0 chown -R 1000:1000 /src
```

`-e HOME=/tmp` matters for scaffolding: the SDK writes temporary NuGet state under `$HOME` and the
default `/root` may not be writable in every image variant.

## Why each volume exists

| Mount | Why |
|---|---|
| `.:/src` | the working copy. Edits on the host are visible inside the container immediately — this is what makes `dotnet watch` work. |
| `nuget-packages:/root/.nuget/packages` | the package cache. Without it every `compose run` re-downloads all of EF Core and friends. |
| `dotnet-cli:/root/.dotnet` | where `dotnet tool restore` installs `dotnet-ef`, plus the workload/telemetry state. |
| `db-data:/var/lib/mysql` (named volume on the `db` service) | the database files. Named volumes survive `docker compose down`; they are wiped only by `down -v`. |

Two caches are *not* volumes: `obj/` and `bin/` live inside the bind mount, so the host editor sees
generated files (useful for reading `Migrations/*.Designer.cs`) and the incremental build state
survives container restarts.

## `dotnet watch` across a bind mount

```yaml
environment:
  DOTNET_USE_POLLING_FILE_WATCHER: "1"
```

Linux inotify events do not propagate through a bind mount on some setups (and not at all for
gRPC-FUSE style mounts on macOS). The polling watcher walks the tree instead — slightly more CPU, but
it always fires. Without it `dotnet watch` sits idle while you edit files.

## The `--no-launch-profile` trap

`launchSettings.json` says `applicationUrl: http://localhost:5123`. Inside the container that would
make Kestrel listen on the container's own loopback, and the published port `5123:8080` would reach
nothing. `--no-launch-profile` skips that file, so `ASPNETCORE_URLS=http://*:8080` from the compose
environment wins and Kestrel binds all interfaces on 8080.

The trade-off: `launchSettings.json` is still what `dotnet run` uses on a machine with the SDK
installed, so keeping it costs nothing — it is simply ignored by the container.

## Healthchecks and start order

```yaml
db:
  healthcheck:
    test: ["CMD", "healthcheck.sh", "--connect", "--innodb_initialized"]
    start_period: 20s
app:
  depends_on:
    db:
      condition: service_healthy
```

`depends_on: service_healthy` waits for the healthcheck, not just for the container to start. The
`healthcheck.sh` script ships with the MariaDB image; `--connect` proves a client can log in, which a
port-open test would not.

Even so, the app retries migrations for up to 30 seconds (`Data/DatabaseBootstrapper.cs`) because
"healthy" and "ready for DDL" are not the same instant. Belt and braces, documented in
[ef-migrations.md](ef-migrations.md).

## Inspecting a stack that will not come up

```bash
docker compose ps                       # states, health, published ports
docker compose logs app                  # the ASP.NET Core startup log, incl. EF retries
docker compose logs db | tail -50
docker compose exec app bash             # inside the running app container
docker compose exec db mariadb -ucvetracker -pcvetracker cvetracker
docker compose restart app               # after a change compose cannot see
docker compose up -d --build             # no Dockerfile to build here — a no-op in this project
curl -sf -o /dev/null -w '%{http_code}\n' http://localhost:5123/cves
```

Useful one-offs inside the app container: `curl -v http://db:3306` (proves DNS + routing to the
database even though it is not HTTP), `env | sort` (which environment variables actually arrived),
`dotnet ef migrations list --project src/CveTracker.Web` (what the container's connection string sees).

## Files created by the container are owned by root

The app container runs as root (the SDK image default), so anything it writes into the bind mount —
generated migrations, `obj/`, `bin/` — lands as `root:root` and the host user cannot edit it. Two
ways to deal with it:

```bash
# fix it after the fact
docker run --rm -v "$PWD":/src mcr.microsoft.com/dotnet/sdk:10.0 chown -R 1000:1000 /src
```

or run the container with the host identity (`user: "1000:1000"` plus `-e HOME=/tmp`), which the SDK
image tolerates but complicates the tool cache paths. For a prototype, `chown` after generating is
the cheaper fix.

## What a production image would look like

Deliberately not used here, but the shape to know:

```dockerfile
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["src/CveTracker.Web/CveTracker.Web.csproj", "src/CveTracker.Web/"]
RUN dotnet restore src/CveTracker.Web/CveTracker.Web.csproj   # cached layer: restore before COPY .
COPY . .
RUN dotnet publish src/CveTracker.Web -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID          # non-root, built into the aspnet image
ENTRYPOINT ["dotnet", "CveTracker.Web.dll"]
```

The prototype instead mounts the SDK image and the raw source: the SDK is ~1 GB versus ~115 MB for
`aspnet`, it runs as root, and it recompiles on every boot. That is the price of a fast inner loop
without a build pipeline — see README "Deliberately not here".
