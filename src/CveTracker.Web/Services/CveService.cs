using CveTracker.Web.Data;
using CveTracker.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace CveTracker.Web.Services;

/// <summary>
/// Application service around the Cves table: CRUD plus duplicate protection.
///
/// DI lifetime: Scoped — registered in Program.cs; one instance per request /
/// Blazor circuit, sharing that scope's DbContext. A fresh context per operation
/// (via the injected factory function) also works, so the unit tests can run the
/// exact same code against an in-memory SQLite database.
/// </summary>
public class CveService(Func<CveTrackerDbContext> dbContextFactory)
{
    /// <summary>Queryable entry point so list pages can compose server-side
    /// filters/sorts/paging that EF Core translates into one SQL query.</summary>
    public IQueryable<Cve> Queryable() => dbContextFactory().Cves.AsNoTracking();

    public async Task<Cve?> GetByIdAsync(int id) =>
        await dbContextFactory().Cves.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);

    public async Task<Cve> AddAsync(Cve cve)
    {
        var db = dbContextFactory();

        cve.CveId = NormalizeId(cve.CveId);
        if (await db.Cves.AnyAsync(x => x.CveId == cve.CveId))
            throw new InvalidOperationException($"{cve.CveId} is already tracked.");

        cve.CreatedAt = cve.UpdatedAt = DateTime.UtcNow;
        db.Cves.Add(cve);
        await db.SaveChangesAsync();
        return cve;
    }

    public async Task UpdateAsync(Cve cve)
    {
        var db = dbContextFactory();

        var tracked = await db.Cves.FirstOrDefaultAsync(x => x.Id == cve.Id)
            ?? throw new InvalidOperationException($"CVE row {cve.Id} no longer exists.");

        cve.CveId = NormalizeId(cve.CveId);
        if (await db.Cves.AnyAsync(x => x.CveId == cve.CveId && x.Id != cve.Id))
            throw new InvalidOperationException($"{cve.CveId} is already tracked.");

        tracked.CveId = cve.CveId;
        tracked.Description = cve.Description;
        tracked.Severity = cve.Severity;
        tracked.CvssScore = cve.CvssScore;
        tracked.AffectedProduct = cve.AffectedProduct;
        tracked.Status = cve.Status;
        tracked.DueDate = cve.DueDate;
        tracked.Notes = cve.Notes;
        tracked.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync();
    }

    public async Task DeleteAsync(int id)
    {
        var db = dbContextFactory();
        await db.Cves.Where(x => x.Id == id).ExecuteDeleteAsync();
    }

    /// <summary>"cve-2021-44228 " becomes "CVE-2021-44228" so uniqueness actually works.</summary>
    private static string NormalizeId(string cveId) => cveId.Trim().ToUpperInvariant();
}

/// <summary>
/// The filter/sort logic of the list page, kept separate so unit tests can cover
/// it directly. Everything here is expression-based: EF Core translates the whole
/// chain (WHERE + ORDER BY + LIMIT/OFFSET) into a single SQL statement — the
/// filtering never pulls the full table into memory.
/// </summary>
public static class CveQuery
{
    public static IQueryable<Cve> Filter(
        IQueryable<Cve> source, string? search, Severity? severity, CveStatus? status)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            // Explicit lower-casing: EF Core translates string.Contains to the
            // database's instr()/LOCATE function, which is case-SENSITIVE in SQLite
            // and case-insensitive in MariaDB (ci collation). Comparing lower-cased
            // values makes "fortios" find "FortiOS" on both engines.
            var s = search.Trim().ToLower();
            source = source.Where(x =>
                x.CveId.ToLower().Contains(s) ||
                x.Description.ToLower().Contains(s) ||
                x.AffectedProduct.ToLower().Contains(s));
        }

        if (severity is not null)
            source = source.Where(x => x.Severity == severity);

        if (status is not null)
            source = source.Where(x => x.Status == status);

        return source;
    }

    /// <summary>Column key → ordering. Unknown keys fall back to newest first.</summary>
    public static IQueryable<Cve> Sort(IQueryable<Cve> source, string column, bool descending)
    {
        IOrderedQueryable<Cve> ordered = column switch
        {
            "severity" => descending
                ? source.OrderByDescending(x => x.Severity).ThenBy(x => x.CveId)
                : source.OrderBy(x => x.Severity).ThenBy(x => x.CveId),
            "cvss" => descending
                ? source.OrderByDescending(x => x.CvssScore).ThenBy(x => x.CveId)
                : source.OrderBy(x => x.CvssScore).ThenBy(x => x.CveId),
            "due" => descending
                ? source.OrderByDescending(x => x.DueDate).ThenBy(x => x.CveId)
                : source.OrderBy(x => x.DueDate).ThenBy(x => x.CveId),
            _ => descending
                ? source.OrderByDescending(x => x.CveId)
                : source.OrderBy(x => x.CveId),
        };
        return ordered;
    }
}
