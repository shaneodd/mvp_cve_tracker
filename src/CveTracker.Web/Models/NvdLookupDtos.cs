using System.Text.Json.Serialization;

namespace CveTracker.Web.Models;

// DTOs for the NVD REST API 2.0 ("fetch by id"):
//   GET https://services.nvd.nist.gov/rest/json/cves/2.0?cveId=CVE-2021-44228
//
// System.Text.Json deserialises case-insensitively by default, so these PascalCase
// records bind to the API's camelCase JSON without any naming-policy configuration.
// Only the pieces this app needs are modelled — unknown JSON properties are ignored.

public record NvdApiResponse(
    [property: JsonPropertyName("totalResults")] int TotalResults,
    [property: JsonPropertyName("vulnerabilities")] IReadOnlyList<NvdEnvelope> Vulnerabilities);

/// <summary>Each item in "vulnerabilities" is a wrapper whose only member is "cve".</summary>
public record NvdEnvelope(
    [property: JsonPropertyName("cve")] NvdCve Cve);

public record NvdCve(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("vulnStatus")] string? VulnStatus,
    [property: JsonPropertyName("descriptions")] IReadOnlyList<NvdDescription>? Descriptions,
    [property: JsonPropertyName("metrics")] NvdMetrics? Metrics,
    [property: JsonPropertyName("configurations")] IReadOnlyList<NvdConfiguration>? Configurations);

public record NvdDescription(
    [property: JsonPropertyName("lang")] string Lang,
    [property: JsonPropertyName("value")] string Value);

/// <summary>A CVE can carry several CVSS generations (v2, v3.0, v3.1) and several
/// submissions; we read the first CVSS v3.1 metric.</summary>
public record NvdMetrics(
    [property: JsonPropertyName("cvssMetricV31")] IReadOnlyList<NvdCvssMetric>? CvssMetricV31);

public record NvdCvssMetric(
    [property: JsonPropertyName("cvssData")] NvdCvssData? CvssData);

public record NvdCvssData(
    [property: JsonPropertyName("baseScore")] double BaseScore,
    [property: JsonPropertyName("baseSeverity")] string? BaseSeverity);

/// <summary>CVE "configurations" describe affected software as CPE match expressions.
/// The first criteria string (cpe:2.3:a:apache:log4j2:2.14.1:*) is a pragmatic
/// human-readable "affected product" for this sample app.</summary>
public record NvdConfiguration(
    [property: JsonPropertyName("nodes")] IReadOnlyList<NvdNode>? Nodes);

public record NvdNode(
    [property: JsonPropertyName("cpeMatch")] IReadOnlyList<NvdCpeMatch>? CpeMatch);

public record NvdCpeMatch(
    [property: JsonPropertyName("criteria")] string? Criteria);
