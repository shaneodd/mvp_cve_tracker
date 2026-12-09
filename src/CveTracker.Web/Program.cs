using CveTracker.Web.Components;
using CveTracker.Web.Data;
using CveTracker.Web.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// --- UI: Razor components with Blazor Server interactivity -------------------
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// --- Data access: EF Core against MariaDB (docker compose service "db") ------
// The connection string comes from configuration; docker-compose.yml sets it via
// the environment variable ConnectionStrings__CveTracker (double underscore = nesting).
var connectionString = builder.Configuration.GetConnectionString("CveTracker")
    ?? throw new InvalidOperationException("Missing connection string 'CveTracker'.");

builder.Services.AddDbContext<CveTrackerDbContext>(options =>
    options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));

// --- Application services ------------------------------------------------------

// Scoped: one instance per request/Blazor circuit. CveService takes a factory
// function for its DbContext — easy to register here, easy to fake in tests.
builder.Services.AddScoped<CveService>(sp =>
    new CveService(() => sp.GetRequiredService<CveTrackerDbContext>()));

// Typed HttpClient clients for the two public CVE feeds. AddHttpClient<T> wires
// up HttpClientFactory: transient service instances over a pooled underlying handler.
builder.Services.AddHttpClient<NvdLookupClient>(client =>
{
    client.BaseAddress = new Uri("https://services.nvd.nist.gov/rest/json/cves/2.0/");
    client.Timeout = TimeSpan.FromSeconds(30);

    // A free NVD API key raises the rate limit from 5 to 50 requests per 30 s.
    // Set appsettings "Nvd:ApiKey" or environment variable Nvd__ApiKey.
    var apiKey = builder.Configuration["Nvd:ApiKey"];
    if (!string.IsNullOrEmpty(apiKey))
        client.DefaultRequestHeaders.Add("apiKey", apiKey);
});

builder.Services.AddHttpClient<KevCatalogClient>(client =>
{
    client.BaseAddress = new Uri(
        "https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json");
    client.Timeout = TimeSpan.FromSeconds(60);

    // cisa.gov (Akamai) drops requests carrying a default library user agent.
    client.DefaultRequestHeaders.UserAgent.ParseAdd("cve-tracker-sample/1.0 (learning project)");
});

// The KEV catalog should be downloaded once and reused for an hour — but typed clients are
// registered *transient*, so a field on KevCatalogClient would be discarded on every render.
// Caching therefore lives in a singleton store, which creates a fresh typed client per download
// (cheap: HttpClientFactory pools the handlers). See docs/di-and-http-clients.md.
builder.Services.AddSingleton(sp => new KevCatalogStore(
    () => sp.GetRequiredService<KevCatalogClient>(),
    sp.GetRequiredService<ILogger<KevCatalogStore>>()));

// --- HTTP request pipeline -----------------------------------------------------
var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// No UseHttpsRedirection: inside the container the app serves plain HTTP on :8080;
// TLS termination is not part of this prototype.

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// --- Prototype convenience: wait for the DB, apply migrations, seed sample data.
await DatabaseBootstrapper.InitializeAsync(app.Services, app.Logger);

await app.RunAsync();
