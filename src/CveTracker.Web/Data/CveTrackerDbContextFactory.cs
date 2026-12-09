using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pomelo.EntityFrameworkCore.MySql.Infrastructure;

namespace CveTracker.Web.Data;

/// <summary>
/// Used by `dotnet ef` at DESIGN TIME (creating and applying migrations).
/// When an IDesignTimeDbContextFactory exists, the EF tools use it instead of
/// building the app's host — so Program.cs (and its startup DB bootstrap) does
/// not run while generating migrations, and design-time never needs the web app
/// to be configured or reachable.
/// </summary>
public class CveTrackerDbContextFactory : IDesignTimeDbContextFactory<CveTrackerDbContext>
{
    public CveTrackerDbContext CreateDbContext(string[] args)
    {
        // Matches the docker-compose "db" service. `dotnet ef` runs inside the
        // app container (see docker-compose.yml), where hostname "db" resolves.
        const string connectionString =
            "Server=db;Port=3306;Database=cvetracker;User=cvetracker;Password=cvetracker;";

        var options = new DbContextOptionsBuilder<CveTrackerDbContext>()
            // Version pinned so the factory does not need a live server to build
            // options. At runtime Program.cs uses ServerVersion.AutoDetect instead.
            .UseMySql(connectionString,
                ServerVersion.Create(new Version(11, 8, 0), ServerType.MariaDb))
            .Options;

        return new CveTrackerDbContext(options);
    }
}
