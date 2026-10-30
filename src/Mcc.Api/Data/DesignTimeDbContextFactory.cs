using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Mcc.Api.Data;

/// <summary>
/// Lets <c>dotnet ef migrations add</c> build the model without starting the app or reaching a database.
/// Uses $MCC_DB if set, otherwise the local docker-compose database.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<MccDbContext>
{
    public MccDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("MCC_DB") ?? "Host=localhost;Port=5432;Database=mcc;Username=mcc;Password=mcc_dev";
        return new MccDbContext(new DbContextOptionsBuilder<MccDbContext>().UseMcc(connection).Options);
    }
}

public static class MccDbContextOptions
{
    public static DbContextOptionsBuilder UseMcc(this DbContextOptionsBuilder builder, string connectionString) =>
        builder.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();

    public static DbContextOptionsBuilder<MccDbContext> UseMcc(this DbContextOptionsBuilder<MccDbContext> builder, string connectionString)
    {
        ((DbContextOptionsBuilder)builder).UseMcc(connectionString);
        return builder;
    }
}
