using CveTracker.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace CveTracker.Web.Data;

/// <summary>
/// Prototype convenience: on startup, wait for the database to accept connections,
/// apply any pending migrations, then insert a handful of sample CVEs once.
/// A real deployment usually runs migrations as a separate step or job — see
/// docs/ef-migrations.md.
/// </summary>
public static class DatabaseBootstrapper
{
    public static async Task InitializeAsync(IServiceProvider services, ILogger logger, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CveTrackerDbContext>();

        // `docker compose up` starts MariaDB in parallel; it can take a few seconds
        // before it accepts connections even after its healthcheck passes.
        const int maxAttempts = 10;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                break;
            }
            catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}/{Max}): {Message}",
                    attempt, maxAttempts, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }

        if (!await db.Cves.AnyAsync(ct))
        {
            db.Cves.AddRange(SeedCves());
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Seeded {Count} sample CVEs.", 5);
        }
    }

    /// <summary>
    /// Real-world CVEs; scores are the published CVSS v3.1 base scores, due dates
    /// mirror the remediation deadlines from the CISA KEV catalog.
    /// </summary>
    private static Cve[] SeedCves()
    {
        var now = DateTime.UtcNow;
        return
        [
            new Cve
            {
                CveId = "CVE-2021-44228",
                Description = "Apache Log4j2 JNDI features do not protect against attacker controlled LDAP and other JNDI related endpoints (Log4Shell).",
                Severity = Severity.Critical,
                CvssScore = 10.0,
                AffectedProduct = "Apache Log4j2 2.0-beta9 - 2.15.0",
                Status = CveStatus.Remediated,
                DueDate = new DateOnly(2021, 12, 23),
                Notes = "CISA KEV. Upgraded Log4j to 2.17+ across all services.",
                CreatedAt = now, UpdatedAt = now,
            },
            new Cve
            {
                CveId = "CVE-2022-0847",
                Description = "Improper initialization of the pipe buffer 'flags' member in the Linux kernel allows unprivileged local privilege escalation (Dirty Pipe).",
                Severity = Severity.High,
                CvssScore = 7.8,
                AffectedProduct = "Linux kernel 5.8 - 5.16.10",
                Status = CveStatus.Remediated,
                DueDate = new DateOnly(2022, 4, 26),
                Notes = "CISA KEV. Base images rebuilt with patched kernel.",
                CreatedAt = now, UpdatedAt = now,
            },
            new Cve
            {
                CveId = "CVE-2017-0144",
                Description = "The SMBv1 server in Microsoft Windows fails to properly validate crafted requests, allowing remote code execution (EternalBlue).",
                Severity = Severity.Critical,
                CvssScore = 8.1,
                AffectedProduct = "Microsoft Windows (SMBv1)",
                Status = CveStatus.InRemediation,
                DueDate = new DateOnly(2017, 5, 1),
                Notes = "CISA KEV. SMBv1 disabled on the legacy fleet except isolated hosts.",
                CreatedAt = now, UpdatedAt = now,
            },
            new Cve
            {
                CveId = "CVE-2023-34362",
                Description = "SQL injection in the MOVEit Transfer web application allows an authenticated attacker to execute arbitrary code on the underlying database.",
                Severity = Severity.Critical,
                CvssScore = 9.8,
                AffectedProduct = "Progress MOVEit Transfer",
                Status = CveStatus.Triaged,
                DueDate = new DateOnly(2023, 6, 25),
                Notes = "CISA KEV. Patched vendor build pending validation.",
                CreatedAt = now, UpdatedAt = now,
            },
            new Cve
            {
                CveId = "CVE-2024-3400",
                Description = "Command injection in the GlobalProtect feature of PAN-OS when device management is enabled, allowing unauthenticated remote code execution.",
                Severity = Severity.Critical,
                CvssScore = 10.0,
                AffectedProduct = "Palo Alto Networks PAN-OS 10.2, 11.0, 11.1",
                Status = CveStatus.New,
                DueDate = new DateOnly(2024, 5, 6),
                Notes = "CISA KEV. Threat watch in place; hotfix scheduling pending.",
                CreatedAt = now, UpdatedAt = now,
            },
        ];
    }
}
