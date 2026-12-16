using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

public sealed class DevelopmentAdminSeedOptions
{
    public const string SectionName = "DevSeedAdmin";

    public bool Enabled { get; set; }

    public string FullName { get; set; } = "Local Development SuperAdmin";

    public string Email { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

public interface IDevelopmentAdminSeeder
{
    Task SeedIfEligibleAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Strictly Development-only, idempotent seeder for the local SuperAdmin account.
/// Uses the existing IAdminUserService (salted PBKDF2 hashing + audit logging) and never overwrites existing accounts.
/// Refuses execution in Production, Staging, Testing, or any non-Development environment.
/// </summary>
public sealed class DevelopmentSuperAdminSeeder : IDevelopmentAdminSeeder
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IAdminUserService _adminUserService;
    private readonly IHostEnvironment _environment;
    private readonly IOptionsMonitor<DevelopmentAdminSeedOptions> _options;
    private readonly ILogger<DevelopmentSuperAdminSeeder> _logger;

    public DevelopmentSuperAdminSeeder(
        PaymentGatewayDbContext dbContext,
        IAdminUserService adminUserService,
        IHostEnvironment environment,
        IOptionsMonitor<DevelopmentAdminSeedOptions> options,
        ILogger<DevelopmentSuperAdminSeeder> logger)
    {
        _dbContext = dbContext;
        _adminUserService = adminUserService;
        _environment = environment;
        _options = options;
        _logger = logger;
    }

    public async Task SeedIfEligibleAsync(CancellationToken cancellationToken = default)
    {
        if (!string.Equals(_environment.EnvironmentName, Environments.Development, StringComparison.OrdinalIgnoreCase) ||
            _environment.IsProduction() ||
            _environment.IsStaging())
        {
            _logger.LogWarning(
                "Development SuperAdmin seeder blocked in non-Development environment '{EnvironmentName}'.",
                _environment.EnvironmentName);
            return;
        }

        var opts = _options.CurrentValue;
        if (!opts.Enabled)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(opts.Email) || string.IsNullOrWhiteSpace(opts.Password))
        {
            _logger.LogWarning("DevSeedAdmin is enabled in Development, but Email or Password is missing in User Secrets / local configuration.");
            return;
        }

        if (!await _dbContext.Database.CanConnectAsync(cancellationToken))
        {
            return;
        }

        var appliedMigrations = await _dbContext.Database.GetAppliedMigrationsAsync(cancellationToken);
        if (!appliedMigrations.Any())
        {
            return;
        }

        var cleanEmail = opts.Email.Trim();
        var normalizedEmail = cleanEmail.ToUpperInvariant();

        var exists = await _dbContext.AdminUsers
            .AsNoTracking()
            .AnyAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (exists)
        {
            return;
        }

        var cleanName = string.IsNullOrWhiteSpace(opts.FullName)
            ? "Local Development SuperAdmin"
            : opts.FullName.Trim();

        try
        {
            await _adminUserService.CreateUserAsync(
                new CreateAdminUserRequest(
                    cleanName,
                    cleanEmail,
                    opts.Password,
                    AdminRole.SuperAdmin.ToString(),
                    MustChangePassword: false),
                actor: "system:dev-seed",
                isBootstrapOnly: false,
                cancellationToken);

            _logger.LogInformation(
                "Provisioned local Development SuperAdmin account '{Email}' via existing salted credential pipeline.",
                cleanEmail);
        }
        catch (ConflictException)
        {
            // Concurrent startup race; existing account preserved untouched.
        }
    }
}
