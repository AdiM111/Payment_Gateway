using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace PaymentGateway.Infrastructure.Persistence.Context;

/// <summary>
/// Design-time factory for EF Core tooling (migrations) without booting the full web host.
/// Reads ConnectionStrings:Payments from environment variables or API appsettings.
/// </summary>
public sealed class PaymentGatewayDbContextFactory : IDesignTimeDbContextFactory<PaymentGatewayDbContext>
{
    public PaymentGatewayDbContext CreateDbContext(string[] args)
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
        var apiBasePath = ResolveApiProjectDirectory();

        var configuration = new ConfigurationBuilder()
            .SetBasePath(apiBasePath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile($"appsettings.{environment}.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("Payments")
            ?? throw new InvalidOperationException(
                "ConnectionStrings:Payments must be configured via appsettings or environment variables to run EF Core design-time commands.");

        var optionsBuilder = new DbContextOptionsBuilder<PaymentGatewayDbContext>();
        optionsBuilder.UseSqlServer(connectionString, sqlOptions =>
        {
            sqlOptions.MigrationsAssembly(typeof(PaymentGatewayDbContext).Assembly.FullName);
            sqlOptions.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), errorNumbersToAdd: null);
        });

        return new PaymentGatewayDbContext(optionsBuilder.Options);
    }

    private static string ResolveApiProjectDirectory()
    {
        var current = Directory.GetCurrentDirectory();
        var candidate = Path.Combine(current, "src", "PaymentGateway.API");
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        var siblingCandidate = Path.GetFullPath(Path.Combine(current, "..", "PaymentGateway.API"));
        return Directory.Exists(siblingCandidate) ? siblingCandidate : current;
    }
}
