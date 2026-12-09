using System.Text.Json;
using CveTracker.Web.Models;

namespace CveTracker.Web.Services;

/// <summary>
/// Downloads the whole CISA KEV catalog (~2 MB JSON) — a *stateless* typed client.
///
/// Registered in Program.cs via AddHttpClient&lt;KevCatalogClient&gt;: the framework hands out
/// an HttpClient that already carries the base address, timeout and User-Agent, while
/// HttpClientFactory keeps pooling the underlying handlers.
///
/// Caching deliberately does NOT live here: typed clients are registered **transient**, so an
/// instance field would be thrown away on every page render. The cache lives in the singleton
/// <see cref="KevCatalogStore"/> instead. See docs/di-and-http-clients.md.
///
/// Gotcha: cisa.gov sits behind Akamai and rejects default library user agents with a cryptic
/// connection reset, so Program.cs sets a real User-Agent header on this client.
/// </summary>
public class KevCatalogClient(HttpClient http)
{
    // "web" defaults = camel-case, case-insensitive property matching, which is what the KEV
    // document needs (its first property is spelled "cveID").
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<KevCatalog> DownloadAsync(CancellationToken ct = default)
    {
        // Explicit deserialization: the catalog is one big stream, so pull it and run it through
        // JsonSerializer with web defaults rather than buffering + default (PascalCase) options.
        await using var stream = await http.GetStreamAsync("", ct);
        return await JsonSerializer.DeserializeAsync<KevCatalog>(stream, JsonOptions, ct)
            ?? new KevCatalog();
    }
}

/// <summary>
/// Singleton holder for the KEV catalog. The catalog is republished roughly once a business day,
/// so an hour of caching is generous; a production app would persist it in the database instead.
/// </summary>
public class KevCatalogStore(Func<KevCatalogClient> clientFactory, ILogger<KevCatalogStore> logger)
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private IReadOnlyList<KevVulnerability>? _cache;
    private DateTime _cachedAt;

    /// <summary>Catalog version of the cached document, e.g. "2026.12.08".</summary>
    public string? CatalogVersion { get; private set; }

    public async Task<IReadOnlyList<KevVulnerability>> GetCatalogAsync(CancellationToken ct = default)
    {
        if (_cache is not null && DateTime.UtcNow - _cachedAt < CacheDuration)
            return _cache;

        await Gate.WaitAsync(ct);
        try
        {
            // Another caller may have refreshed while we queued on the semaphore.
            if (_cache is not null && DateTime.UtcNow - _cachedAt < CacheDuration)
                return _cache;

            var catalog = await clientFactory().DownloadAsync(ct);
            var entries = catalog.Vulnerabilities ?? [];

            _cache = entries;
            CatalogVersion = catalog.CatalogVersion;
            _cachedAt = DateTime.UtcNow;

            logger.LogInformation("Cached {Count} KEV entries (catalog {Version}).",
                entries.Count, catalog.CatalogVersion);
            return entries;
        }
        finally
        {
            Gate.Release();
        }
    }
}
