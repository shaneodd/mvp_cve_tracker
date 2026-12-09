using System.ComponentModel.DataAnnotations;

namespace CveTracker.Web.Models;

/// <summary>
/// A tracked CVE record: what the vulnerability is, how bad it is, and where
/// we are with fixing it. Database mapping (unique index, enum-as-string) is
/// configured in <see cref="Data.CveTrackerDbContext"/>.
/// </summary>
public class Cve
{
    public int Id { get; set; }

    /// <summary>Canonical identifier, e.g. CVE-2021-44228. Must be unique.</summary>
    [Required, StringLength(32)]
    [RegularExpression(@"^CVE-\d{4}-[0-9A-Za-z]{4,}$",
        ErrorMessage = "Must look like CVE-2021-44228.")]
    public string CveId { get; set; } = string.Empty;

    [Required, StringLength(4000)]
    public string Description { get; set; } = string.Empty;

    public Severity Severity { get; set; } = Severity.Unknown;

    [Range(0, 10)]
    public double? CvssScore { get; set; }

    [Required, StringLength(200)]
    public string AffectedProduct { get; set; } = string.Empty;

    public CveStatus Status { get; set; } = CveStatus.New;

    /// <summary>Remediation deadline — often the CISA KEV "due date".</summary>
    public DateOnly? DueDate { get; set; }

    [StringLength(2000)]
    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>CVE severity. Stored as text so database values stay readable.</summary>
public enum Severity { Unknown, Low, Medium, High, Critical }

/// <summary>Lifecycle of handling a CVE inside an organisation.</summary>
public enum CveStatus { New, Triaged, InRemediation, Remediated, RiskAccepted }

/// <summary>Maps model values to Bootstrap badge CSS classes (UI helper).</summary>
public static class SeverityBadge
{
    public static string Css(Severity severity) => severity switch
    {
        Severity.Critical => "badge text-bg-danger",
        Severity.High => "badge text-bg-warning",
        Severity.Medium => "badge text-bg-info",
        Severity.Low => "badge text-bg-secondary",
        _ => "badge text-bg-light",
    };

    public static string StatusCss(CveStatus status) => status switch
    {
        CveStatus.New => "badge text-bg-secondary",
        CveStatus.Triaged => "badge text-bg-info",
        CveStatus.InRemediation => "badge text-bg-warning",
        CveStatus.Remediated => "badge text-bg-success",
        CveStatus.RiskAccepted => "badge text-bg-dark",
        _ => "badge text-bg-light",
    };
}
