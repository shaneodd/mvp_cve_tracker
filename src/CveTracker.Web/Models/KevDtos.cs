namespace CveTracker.Web.Models;

// DTOs for the CISA Known Exploited Vulnerabilities (KEV) catalog — one large JSON
// document listing every vulnerability confirmed to be exploited in the wild:
//   GET https://www.cisa.gov/sites/default/files/feeds/known_exploited_vulnerabilities.json
//
// Note the JSON property "cveID": camel-casing yields "cveId", which binds to the
// record's CveId parameter without extra attributes.

public record KevCatalog(
    string? Title = null,
    string? CatalogVersion = null,
    DateTime? DateReleased = null,
    int Count = 0,
    IReadOnlyList<KevVulnerability>? Vulnerabilities = null);

public record KevVulnerability(
    string CveId,
    string? VendorProject,
    string? Product,
    string? VulnerabilityName,
    DateOnly? DateAdded,
    DateOnly? DueDate,
    string? KnownRansomwareCampaignUse)
{
    /// <summary>
    /// Turn a KEV entry into a trackable CVE. The catalog has no CVSS score or
    /// severity — that is what the NVD lookup is for — so the imported record
    /// starts as "Unknown" with the KEV due date and provenance in the notes.
    /// </summary>
    public Cve ToCve() => new()
    {
        CveId = CveId.Trim().ToUpperInvariant(),
        Description = $"{VulnerabilityName} ({VendorProject} {Product}). " +
                      "Imported from the CISA KEV catalog: this vulnerability is known to be exploited in the wild.",
        AffectedProduct = Truncate($"{VendorProject} {Product}".Trim(), 200),
        Severity = Severity.Unknown,
        Status = CveStatus.New,
        DueDate = DueDate,
        // KEV spells this "Known" or "Unknown" — not true/false.
        Notes = "KEV" + (KnownRansomwareCampaignUse == "Known" ? " · ransomware campaign use" : ""),
    };

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
