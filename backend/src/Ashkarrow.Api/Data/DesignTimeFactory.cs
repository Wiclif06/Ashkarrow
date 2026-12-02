using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Ashkarrow.Api.Data;

/// <summary>Used only by `dotnet ef migrations add`; migrations target PostgreSQL (production database).</summary>
public class DesignTimeFactory : IDesignTimeDbContextFactory<GameDb>
{
    public GameDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<GameDb>()
            .UseNpgsql(Environment.GetEnvironmentVariable("ASHKARROW_DESIGN_CONNECTION") ?? "Host=localhost;Database=ashkarrow;Username=ashkarrow")
            .Options);
}
