using CveTracker.Web.Models;
using CveTracker.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace CveTracker.Tests;

/// <summary>CRUD rules of CveService against real EF Core on in-memory SQLite.</summary>
public class CveServiceTests : IClassFixture<SqliteFixture>
{
    private readonly SqliteFixture _fixture;
    private readonly CveService _service;

    public CveServiceTests(SqliteFixture fixture)
    {
        _fixture = fixture;
        _service = new CveService(_fixture.NewDb);
    }

    private static Cve Sample(string cveId) => new()
    {
        CveId = cveId,
        Description = "A test vulnerability for unit tests.",
        AffectedProduct = "Test Product 1.0",
        Severity = Severity.High,
    };

    [Fact]
    public async Task AddAsync_normalises_id_and_sets_timestamps()
    {
        var created = await _service.AddAsync(Sample(" cve-2099-10001 "));

        Assert.Equal("CVE-2099-10001", created.CveId);

        var stored = await _service.GetByIdAsync(created.Id);
        Assert.NotNull(stored);
        Assert.True(stored.CreatedAt <= DateTime.UtcNow);
        Assert.Equal(stored.CreatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task AddAsync_rejects_duplicate_cve_id()
    {
        await _service.AddAsync(Sample("CVE-2099-10002"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _service.AddAsync(Sample("CVE-2099-10002")));
    }

    [Fact]
    public async Task Severity_survives_the_enum_to_string_database_round_trip()
    {
        var created = await _service.AddAsync(Sample("CVE-2099-10003"));

        // Severity is stored as text (HasConversion<string> in the DbContext);
        // reading it back through a fresh context proves the conversion works both ways.
        await using var db = _fixture.NewDb();
        var stored = await db.Cves.SingleAsync(x => x.Id == created.Id);
        Assert.Equal(Severity.High, stored.Severity);
    }

    [Fact]
    public async Task UpdateAsync_changes_fields_and_refreshes_updated_at()
    {
        var created = await _service.AddAsync(Sample("CVE-2099-10004"));
        created.Status = CveStatus.InRemediation;
        created.Notes = "Patched on staging";

        await _service.UpdateAsync(created);

        var stored = await _service.GetByIdAsync(created.Id);
        Assert.Equal(CveStatus.InRemediation, stored!.Status);
        Assert.Equal("Patched on staging", stored.Notes);
        Assert.True(stored.UpdatedAt >= created.CreatedAt);
    }

    [Fact]
    public async Task UpdateAsync_rejects_id_taken_by_another_record()
    {
        await _service.AddAsync(Sample("CVE-2099-10005"));
        var other = await _service.AddAsync(Sample("CVE-2099-10006"));

        other.CveId = "CVE-2099-10005";

        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.UpdateAsync(other));
    }

    [Fact]
    public async Task DeleteAsync_removes_the_row()
    {
        var created = await _service.AddAsync(Sample("CVE-2099-10007"));

        await _service.DeleteAsync(created.Id);

        Assert.Null(await _service.GetByIdAsync(created.Id));
    }
}
