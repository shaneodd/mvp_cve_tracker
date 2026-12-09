using System.Net;
using CveTracker.Web.Models;

namespace CveTracker.Web.Services;

/// <summary>Outcome of a lookup attempt, so the UI can tell the user what happened.</summary>
public enum NvdLookupOutcome { Found, NotFound, RateLimited, Unavailable }

public record NvdLookupResult(NvdLookupOutcome Outcome, Cve? Cve = null, string? Problem = null);

/// <summary>
/// Calls the NVD API 2.0 for a single CVE id.
///
/// Registered as a *typed client* in Program.cs via AddHttpClient&lt;NvdLookupClient&gt;:
/// the framework hands out an HttpClient that already has the base address, timeout
/// and (optional) API key configured, while HttpClient pooling stays under the hood.
///
/// Rate limits: 5 requests per 30 seconds without a key, 50 per 30s with a free
/// NVD API key (config key Nvd:ApiKey). NVD answers HTTP 503 when exceeded.
/// Since 2025 NVD only fully analyses a subset of CVEs (known exploited,
/// federal-critical and critical ones), so "no analysis yet" is common — the caller
/// is expected to fill remaining fields by hand.
/// </summary>
public class NvdLookupClient(HttpClient http, ILogger<NvdLookupClient> logger)
{
    public async Task<NvdLookupResult> LookupAsync(string cveId, CancellationToken ct = default)
    {
        try
        {
            var response = await http.GetAsync($"?cveId={Uri.EscapeDataString(cveId)}", ct);

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                return new NvdLookupResult(NvdLookupOutcome.RateLimited,
                    Problem: "NVD is rate-limiting requests (5 per 30s without an API key). Try again in a moment.");

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new NvdLookupResult(NvdLookupOutcome.NotFound);

            response.EnsureSuccessStatusCode();

            var payload = await response.Content.ReadFromJsonAsync<NvdApiResponse>(cancellationToken: ct);
            var entry = payload?.Vulnerabilities.FirstOrDefault();
            if (entry is null)
                return new NvdLookupResult(NvdLookupOutcome.NotFound);

            return new NvdLookupResult(NvdLookupOutcome.Found, Map(entry.Cve));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            logger.LogWarning(ex, "NVD lookup for {CveId} failed", cveId);
            return new NvdLookupResult(NvdLookupOutcome.Unavailable, Problem: ex.Message);
        }
    }

    /// <summary>Translate NVD's record into our local shape: English description,
    /// first CVSS v3.1 score/severity, first CPE criteria as affected product.</summary>
    public static Cve Map(NvdCve entry)
    {
        var description = entry.Descriptions?.FirstOrDefault(d => d.Lang == "en")?.Value
            ?? entry.Descriptions?.FirstOrDefault()?.Value
            ?? "(no description published)";

        var cvss = entry.Metrics?.CvssMetricV31?.FirstOrDefault()?.CvssData;

        var severity = cvss?.BaseSeverity?.ToLowerInvariant() switch
        {
            "critical" => Severity.Critical,
            "high" => Severity.High,
            "medium" => Severity.Medium,
            "low" => Severity.Low,
            _ => Severity.Unknown,
        };

        var firstCpe = entry.Configurations
            ?.SelectMany(c => c.Nodes ?? [])
            .SelectMany(n => n.CpeMatch ?? [])
            .FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.Criteria))?.Criteria;

        var affected = string.IsNullOrWhiteSpace(firstCpe)
            ? "(unknown product)"
            : string.Join(" ", firstCpe.Split(':')[1..].Take(3)); // vendor:product:version

        return new Cve
        {
            CveId = entry.Id.Trim().ToUpperInvariant(),
            Description = description,
            Severity = severity,
            CvssScore = cvss?.BaseScore,
            AffectedProduct = Truncate(affected, 200),
            Status = CveStatus.New,
            Notes = $"Fetched from NVD (status: {entry.VulnStatus ?? "unknown"}).",
        };
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
