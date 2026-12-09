using CveTracker.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace CveTracker.Web.Data;

/// <summary>
/// The EF Core DbContext: the gateway between LINQ queries and MariaDB tables.
/// One instance per dependency-injection scope (per request / per Blazor circuit).
/// </summary>
public class CveTrackerDbContext(DbContextOptions<CveTrackerDbContext> options) : DbContext(options)
{
    public DbSet<Cve> Cves => Set<Cve>();

    /// <summary>
    /// "Fluent API" mapping — configuration that data annotations can't express.
    /// EF has no built-in convention for uniqueness or enum storage format,
    /// so we state it here instead of cluttering the model class.
    /// </summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var cve = modelBuilder.Entity<Cve>();

        // Uniqueness enforced by the database itself, not just by a "check before insert"
        // in application code (which has race conditions).
        cve.HasIndex(x => x.CveId).IsUnique();

        // Store enums as readable text ("Critical") instead of magic numbers (4).
        cve.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
        cve.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
    }
}
