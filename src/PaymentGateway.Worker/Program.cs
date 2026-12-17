using PaymentGateway.Application;
using PaymentGateway.Infrastructure;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Worker.Configurations;
using PaymentGateway.Worker.Services;
using PaymentGateway.Worker.Workers;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    Log.Information("Starting PaymentGateway.Worker host...");

    var builder = Host.CreateApplicationBuilder(args);

    builder.Services.Configure<HostOptions>(options =>
    {
        options.ShutdownTimeout = TimeSpan.FromSeconds(25);
    });

    builder.Services.AddSerilog((services, loggerConfiguration) =>
    {
        loggerConfiguration
            .ReadFrom.Configuration(builder.Configuration)
            .ReadFrom.Services(services);
        SerilogSetup.ApplyGatewayObservability(
            loggerConfiguration,
            builder.Configuration,
            services,
            builder.Environment,
            "PaymentGateway.Worker");
    });

    builder.Services.Configure<WorkerOptions>(
        builder.Configuration.GetSection(WorkerOptions.SectionName));

    builder.Services
        .AddApplication()
        .AddInfrastructure(builder.Configuration)
        .AddGatewayOpenTelemetry(builder.Configuration, "PaymentGateway.Worker");

    builder.Services.AddScoped<IWorkerHealthReporter, WorkerHealthReporter>();
    builder.Services.AddHostedService<GatewayFoundationWorker>();
    builder.Services.AddHostedService<OutboxWorker>();
    builder.Services.AddHostedService<WebhookDeliveryWorker>();
    builder.Services.AddHostedService<ReconciliationWorker>();
    builder.Services.AddHostedService<DatabaseBackupWorker>();

    var host = builder.Build();

    WorkerConfigValidator.ValidateOrThrow(host.Services, host.Services.GetRequiredService<IHostEnvironment>());

    Log.Information("PaymentGateway.Worker started in {Environment} environment.", builder.Environment.EnvironmentName);
    await host.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "PaymentGateway.Worker terminated unexpectedly.");
    throw;
}
finally
{
    Log.Information("PaymentGateway.Worker shutting down.");
    await Log.CloseAndFlushAsync();
}
