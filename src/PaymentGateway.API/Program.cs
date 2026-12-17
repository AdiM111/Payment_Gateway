using Microsoft.EntityFrameworkCore;
using PaymentGateway.API.Extensions;
using PaymentGateway.Application;
using PaymentGateway.Infrastructure;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateLogger();

try
{
    var isMigrateOnly = args.Any(arg =>
        string.Equals(arg, "--migrate-only", StringComparison.OrdinalIgnoreCase));

    Log.Information(
        isMigrateOnly
            ? "Starting PaymentGateway.API in dedicated EF Core migration mode..."
            : "Starting PaymentGateway.API host...");

    var builder = WebApplication.CreateBuilder(args);

    builder.Services.Configure<HostOptions>(options =>
    {
        options.ShutdownTimeout = TimeSpan.FromSeconds(25);
    });

    builder.Host.UseSerilog((context, services, loggerConfiguration) =>
    {
        loggerConfiguration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services);
        SerilogSetup.ApplyGatewayObservability(
            loggerConfiguration,
            context.Configuration,
            services,
            context.HostingEnvironment,
            "PaymentGateway.API");
    }, preserveStaticLogger: true);

    builder.Services
        .AddApplication()
        .AddInfrastructure(builder.Configuration)
        .AddApiServices(builder.Configuration);

    var app = builder.Build();

    if (isMigrateOnly)
    {
        var connStr = app.Configuration.GetConnectionString("Payments");
        if (string.IsNullOrWhiteSpace(connStr) || (connStr.Contains('<') && connStr.Contains('>')))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Payments must be configured with a real SQL Server connection string before running migrations.");
        }

        using var migrationScope = app.Services.CreateScope();
        var dbContext = migrationScope.ServiceProvider.GetRequiredService<PaymentGatewayDbContext>();
        Log.Information("Applying pending EF Core database migrations cleanly under exclusive database lock...");
        await dbContext.Database.MigrateAsync();
        Log.Information("EF Core database migrations completed successfully.");
        return;
    }

    PaymentGateway.API.Configurations.ProductionConfigValidator.ValidateOrThrow(app.Services, app.Environment);

    if (app.Environment.IsDevelopment())
    {
        using var seedScope = app.Services.CreateScope();
        var devSeeder = seedScope.ServiceProvider.GetRequiredService<PaymentGateway.Infrastructure.Security.IDevelopmentAdminSeeder>();
        await devSeeder.SeedIfEligibleAsync();
    }

    app.UseApiPipeline();

    Log.Information("PaymentGateway.API started in {Environment} environment.", app.Environment.EnvironmentName);
    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "PaymentGateway.API terminated unexpectedly during startup or execution.");
    throw;
}
finally
{
    Log.Information("PaymentGateway.API shutting down.");
    await Log.CloseAndFlushAsync();
}

/// <summary>
/// Exposed for WebApplicationFactory in integration tests.
/// </summary>
public partial class Program;
