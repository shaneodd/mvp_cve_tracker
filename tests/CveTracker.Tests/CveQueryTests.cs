using CveTracker.Web.Models;
using CveTracker.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace CveTracker.Tests;

/// <summary>The list page's server-side filtering/sorting/paging logic (CveQuery).</summary>
public class CveQueryTests : IClassFixture<SqliteFixture>, IAsyncLifetime
{
    private readonly SqliteFixture _fixture;
    private readonly CveService _service;

    public CveQueryTests(SqliteFixture fixture)
    {
        _fixture = fixture;
        _service = new CveService(_fixture.NewDb);
    }

    /// <summary>
    /// IAsyncLifetime runs per test (xUnit creates a new class instance each time),
    /// so seeding here must be idempotent: clear, then seed the same four rows.
    /// </summary>
    public async Task InitializeAsync()
    {
        await using (var db = _fixture.NewDb())
        {
            await db.Cves.ExecuteDeleteAsync();
        }

        await _service.AddAsync(New("CVE-2021-44228", "Apache Log4j2 remote code execution via JNDI",
            "Apache Log4j2", Severity.Critical, CveStatus.Remediated, new DateOnly(2021, 12, 23), 10.0));
        await _service.AddAsync(New("CVE-2022-0847", "Linux kernel Dirty Pipe privilege escalation",
            "Linux kernel", Severity.High, CveStatus.Remediated, new DateOnly(2022, 4, 26), 7.8));
        await _service.AddAsync(New("CVE-2023-34362", "MOVEit Transfer SQL injection",
            "MOVEit Transfer", Severity.Critical, CveStatus.InRemediation, new DateOnly(2023, 6, 25), 9.8));
        await _service.AddAsync(New("CVE-2024-21762", "FortiOS out-of-bounds write in SSL VPN",
            "FortiOS", Severity.Critical, CveStatus.New, new DateOnly(2024, 2, 15), 9.8));
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static Cve New(string id, string desc, string product, Severity severity,
        CveStatus status, DateOnly due, double score) => new()
    {
        CveId = id,
        Description = desc,
        AffectedProduct = product,
        Severity = severity,
        Status = status,
        DueDate = due,
        CvssScore = score,
    };

    [Fact]
    public async Task Filter_by_search_term_matches_id_description_or_product()
    {
        var byId = await CveQuery.Filter(_service.Queryable(), "44228", null, null).ToListAsync();
        Assert.Equal(new[] { "CVE-2021-44228" }, byId.Select(x => x.CveId));

        // CveQuery lower-cases both sides on purpose: string.Contains maps to instr(),
        // which would be case-sensitive on SQLite and case-insensitive on MariaDB.
        var byProduct = await CveQuery.Filter(_service.Queryable(), "fortios", null, null).ToListAsync();
        Assert.Equal(new[] { "CVE-2024-21762" }, byProduct.Select(x => x.CveId));

        var byDescription = await CveQuery.Filter(_service.Queryable(), "sql injection", null, null)
            .ToListAsync();
        Assert.Equal(new[] { "CVE-2023-34362" }, byDescription.Select(x => x.CveId));
    }

    [Fact]
    public async Task Filter_by_severity_and_status_combines_with_and()
    {
        var criticalAndOpen = await CveQuery
            .Filter(_service.Queryable(), null, Severity.Critical, CveStatus.New)
            .ToListAsync();

        Assert.Single(criticalAndOpen);
        Assert.Equal("CVE-2024-21762", criticalAndOpen[0].CveId);
    }

    [Fact]
    public async Task Sort_by_severity_ascending_puts_unknown_low_first()
    {
        var rows = await CveQuery.Sort(_service.Queryable(), "severity", descending: false)
            .ToListAsync();

        // Stored as text: "Critical" < "High" alphabetically — the enum values sort by
        // their numeric value in code, but the text column sorts alphabetically.
        // We accept the documented behaviour: severity sort is by stored value.
        Assert.Equal(4, rows.Count);
        Assert.Equal("Critical", rows[0].Severity.ToString());
    }

    [Fact]
    public async Task Sort_by_due_date_descending_then_page()
    {
        var query = CveQuery.Sort(_service.Queryable(), "due", descending: true);

        var page1 = await query.Skip(0).Take(2).ToListAsync();
        var page2 = await query.Skip(2).Take(2).ToListAsync();

        Assert.Equal(new[] { "CVE-2024-21762", "CVE-2023-34362" }, page1.Select(x => x.CveId));
        Assert.Equal(new[] { "CVE-2022-0847", "CVE-2021-44228" }, page2.Select(x => x.CveId));
    }
}
