# Dependency injection and typed HttpClients

## The three lifetimes, and why they matter here

| Lifetime | One instance per… | Used in this app for |
|---|---|---|
| **Singleton** | the whole `IServiceProvider` (application process) | `KevCatalogStore`, `IHttpClientFactory`, `ILogger<T>`, `IConfiguration` |
| **Scoped** | a request — or, in Blazor Server, a **circuit** | `CveTrackerDbContext`, `CveService` |
| **Transient** | every resolution | typed `HttpClient`s (`NvdLookupClient`, `KevCatalogClient`) |

Lifetimes are only interesting when they clash:

- A **singleton holding a scoped** service is a *captive dependency*: the scoped instance effectively
  becomes a singleton and is never released. `KevCatalogStore` is a singleton, so it must **not** take a
  `KevCatalogClient` (transient is fine to capture, but it takes a `Func<>` anyway — see below) and it
  must certainly not take the `DbContext` that belongs to one user's circuit.
- A **scoped service holding a transient** is fine, and cheap when the transient is a typed
  `HttpClient` (the expensive part — the message handler — is pooled elsewhere).
- Resolving a scoped service from the **root provider** (outside a scope) either throws or silently
  creates a service that outlives its expected lifetime. Never do `app.Services.GetRequiredService<CveTrackerDbContext>()`
  inline — create a scope, as the bootstrapper does:

```csharp
await using var scope = services.CreateAsyncScope();
var db = scope.ServiceProvider.GetRequiredService<CveTrackerDbContext>();
```

## DbContext and the Blazor circuit

`AddDbContext<CveTrackerDbContext>()` registers the context **scoped**. In MVC that means "one context
per HTTP request". In Blazor Server the DI scope lives as long as the **circuit**, i.e. as long as the
browser tab: every page a user navigates to inside that tab shares one context instance.

That has two practical consequences visible in this codebase:

1. `CveService.Queryable()` uses `AsNoTracking()`, so read-only list pages do not accumulate tracked
   entities in a context that lives for hours.
2. Update flows attach an explicit entity (`UpdateAsync` sets the state and saves) rather than relying
   on "the instance I loaded earlier is still tracked" reasoning that only holds per-request.

If you ever need a short-lived unit of work inside a long circuit, inject `IServiceScopeFactory`,
create a scope per operation, and dispose it — the same trick the bootstrapper uses at startup.

## Registering the services

```csharp
// Scoped: one CveService per request/circuit. It receives a factory function for its
// DbContext, which keeps it decoupled from DI and trivial to construct in tests.
builder.Services.AddScoped<CveService>(sp =>
    new CveService(() => sp.GetRequiredService<CveTrackerDbContext>()));

// Typed clients for the two public feeds.
builder.Services.AddHttpClient<NvdLookupClient>(client =>
{
    client.BaseAddress = new Uri("https://services.nvd.nist.gov/rest/json/cves/2.0/");
    client.Timeout = TimeSpan.FromSeconds(30);
    var apiKey = builder.Configuration["Nvd:ApiKey"];
    if (!string.IsNullOrEmpty(apiKey))
        client.DefaultRequestHeaders.Add("apiKey", apiKey);
});

builder.Services.AddHttpClient<KevCatalogClient>(client =>
{
    client.BaseAddress = new Uri("https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json");
    client.Timeout = TimeSpan.FromSeconds(60);
    // cisa.gov (Akamai) drops requests carrying a default library user agent.
    client.DefaultRequestHeaders.UserAgent.ParseAdd("cve-tracker-sample/1.0 (learning project)");
});

// Caching needs a longer life than a transient client → singleton store that *creates* a client.
builder.Services.AddSingleton(sp => new KevCatalogStore(
    () => sp.GetRequiredService<KevCatalogClient>(),
    sp.GetRequiredService<ILogger<KevCatalogStore>>()));
```

Three patterns to notice:

- **`AddHttpClient<T>` (typed client)**: `T` is registered as transient and receives a configured
  `HttpClient` in its constructor. You get a strongly-typed API (`LookupAsync`) while
  `IHttpClientFactory` pools the underlying `SocketsHttpHandler` (default rotation after 2 minutes, so
  DNS changes are picked up).
- **Why not `new HttpClient()`?** A hand-made client per call exhausts sockets; a static one pins DNS
  and ignores certificate/handler policy. HttpClientFactory sits between the two.
- **Constructor injection of a `Func<T>`**: `KevCatalogStore(Func<KevCatalogClient> …)` is a
  hand-rolled factory. It makes the lifetime decision explicit at the registration site instead of
  hiding a captive dependency, and it is exactly what the tests need (a fake factory returning a fake
  client). The framework equivalent is `Func<T>` support built into `AddHttpClient` —
  `services.AddHttpClient<TClient>()` plus injecting `IHttpClientFactory` and calling
  `CreateClient()`.

## Primary constructors in service classes

C# 12 primary constructors keep the service classes short — the parameters are captured and reused
throughout the body:

```csharp
public class NvdLookupClient(HttpClient http, ILogger<NvdLookupClient> logger)
{
    public async Task<NvdLookupResult> LookupAsync(string cveId, CancellationToken ct = default)
    {
        var response = await http.GetAsync($"?cveId={Uri.EscapeDataString(cveId)}", ct);
        …
    }
}
```

`ILogger<T>` is resolved automatically for any `T` once `AddLogging()` has run (the web host does that),
and the generic parameter is what makes `Logging:LogLevel:CveTracker.Web=Debug` work per category.

## Configuration: reading options

The minimal route used here is the indexer and `GetConnectionString`:

```csharp
var connectionString = builder.Configuration.GetConnectionString("CveTracker");
var apiKey = builder.Configuration["Nvd:ApiKey"];
```

The configuration providers layer in this order (later wins): `appsettings.json` →
`appsettings.{Environment}.json` → environment variables → command line. Environment variables use a
double underscore for nesting, which is why `docker-compose.yml` sets
`ConnectionStrings__CveTracker` and `Nvd__ApiKey`.

For a group of related settings the idiomatic upgrade is the options pattern —

```csharp
builder.Services.Configure<NvdOptions>(builder.Configuration.GetSection("Nvd"));
// ctor: public NvdLookupClient(HttpClient http, IOptions<NvdOptions> options) …
```

— which buys validation (`IValidateOptions`), reload-on-change (`IOptionsMonitor`) and testability.
Two settings do not justify it yet; `NvdLookupClient` reading `Nvd:ApiKey` at registration time does
mean the key is fixed at startup (a reload would need the client registration to read from
`IOptionsMonitor` instead).

## Error handling as a return value

`NvdLookupClient` never throws for the failures the UI must handle; it returns a tagged result:

```csharp
public enum NvdLookupOutcome { Found, NotFound, RateLimited, Unavailable }
public record NvdLookupResult(NvdLookupOutcome Outcome, Cve? Cve = null, string? Problem = null);
```

The page then has one `switch` and can say something different for each case ("not in NVD yet" versus
"rate limited, try again in a moment"). Exceptions stay reserved for genuinely unexpected states.
`KevCatalogStore` takes the opposite, simpler route — the page wraps the single call in `try/catch` —
which is also worth seeing, to know both shapes exist.
