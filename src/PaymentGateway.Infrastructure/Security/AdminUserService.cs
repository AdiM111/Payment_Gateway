using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

public sealed class AdminUserService : IAdminUserService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IValidator<CreateAdminUserRequest> _createValidator;
    private readonly IValidator<UpdateAdminUserRoleRequest> _roleValidator;

    public AdminUserService(
        PaymentGatewayDbContext dbContext,
        IPasswordHasher passwordHasher,
        IClock clock,
        ICorrelationContext correlationContext,
        IValidator<CreateAdminUserRequest> createValidator,
        IValidator<UpdateAdminUserRoleRequest> roleValidator)
    {
        _dbContext = dbContext;
        _passwordHasher = passwordHasher;
        _clock = clock;
        _correlationContext = correlationContext;
        _createValidator = createValidator;
        _roleValidator = roleValidator;
    }

    public async Task<IReadOnlyCollection<AdminUserSummaryDto>> ListUsersAsync(
        CancellationToken cancellationToken = default)
    {
        return await _dbContext.AdminUsers
            .AsNoTracking()
            .OrderByDescending(u => u.CreatedAtUtc)
            .Select(u => new AdminUserSummaryDto(
                u.Id,
                u.FullName,
                u.Email,
                u.Role.ToString(),
                u.IsActive,
                u.MustChangePassword,
                u.CreatedAtUtc,
                u.UpdatedAtUtc,
                u.LastLoginAtUtc,
                u.MfaEnabled))
            .ToListAsync(cancellationToken);
    }

    public async Task<AdminUserSummaryDto> CreateUserAsync(
        CreateAdminUserRequest request,
        string actor,
        bool isBootstrapOnly = false,
        CancellationToken cancellationToken = default)
    {
        await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedEmail = request.Email.Trim().ToUpperInvariant();
        if (await _dbContext.AdminUsers.AsNoTracking().AnyAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken))
        {
            throw new ConflictException("admin_email_exists", $"An admin account for '{request.Email.Trim()}' already exists.");
        }

        if (isBootstrapOnly)
        {
            var hasExistingSuperAdmin = await _dbContext.AdminUsers
                .AsNoTracking()
                .AnyAsync(u => u.Role == AdminRole.SuperAdmin && u.IsActive, cancellationToken);

            if (hasExistingSuperAdmin)
            {
                throw new ForbiddenException(
                    "bootstrap_completed",
                    "Initial SuperAdmin bootstrap has already been completed. Authenticate as a SuperAdmin user to create additional accounts.");
            }
        }

        var role = Enum.Parse<AdminRole>(request.Role.Trim(), ignoreCase: true);
        if (isBootstrapOnly && role != AdminRole.SuperAdmin)
        {
            throw new DomainException("bootstrap_must_be_superadmin", "Initial bootstrap account must have role SuperAdmin.");
        }

        var now = _clock.UtcNow;
        var (hash, salt) = _passwordHasher.HashPassword(request.Password);
        var user = AdminUser.Create(
            request.FullName,
            request.Email,
            hash,
            salt,
            role,
            now,
            request.MustChangePassword);

        _dbContext.AdminUsers.Add(user);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: isBootstrapOnly ? "admin_user.bootstrapped" : "admin_user.created",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: $"Email={user.Email};Role={user.Role};MustChangePassword={user.MustChangePassword}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToSummaryDto(user);
    }

    public async Task<AdminUserSummaryDto> UpdateRoleAsync(
        Guid userId,
        UpdateAdminUserRoleRequest request,
        string actor,
        Guid? actingUserId,
        CancellationToken cancellationToken = default)
    {
        await _roleValidator.ValidateAndThrowAsync(request, cancellationToken);

        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", $"Admin user '{userId}' was not found.");

        var newRole = Enum.Parse<AdminRole>(request.Role.Trim(), ignoreCase: true);
        if (actingUserId.HasValue && actingUserId.Value == userId && newRole != user.Role)
        {
            throw new ForbiddenException("cannot_change_own_role", "Administrators cannot change their own assigned role.");
        }

        var previousRole = user.Role;
        var now = _clock.UtcNow;
        user.ChangeRole(newRole, now);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "admin_user.role_updated",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId,
            details: $"PreviousRole={previousRole};NewRole={newRole}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToSummaryDto(user);
    }

    public async Task<AdminUserSummaryDto> SetActiveStatusAsync(
        Guid userId,
        bool isActive,
        string actor,
        Guid? actingUserId,
        CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.AdminUsers
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new NotFoundException("admin_user_not_found", $"Admin user '{userId}' was not found.");

        if (!isActive && actingUserId.HasValue && actingUserId.Value == userId)
        {
            throw new ForbiddenException("cannot_deactivate_self", "Administrators cannot deactivate their own active account.");
        }

        var now = _clock.UtcNow;
        if (isActive)
        {
            user.Activate(now);
        }
        else
        {
            user.Deactivate(now);
            await _dbContext.RefreshTokens
                .Where(t => t.UserId == user.Id && t.RevokedAtUtc == null)
                .ExecuteUpdateAsync(
                    s => s
                        .SetProperty(t => t.RevokedAtUtc, now)
                        .SetProperty(t => t.RevocationReason, "account_deactivated"),
                    cancellationToken);
        }

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: isActive ? "admin_user.activated" : "admin_user.deactivated",
            resourceType: "AdminUser",
            resourceId: user.Id.ToString("D"),
            outcome: "success",
            utcNow: now,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToSummaryDto(user);
    }

    private static AdminUserSummaryDto ToSummaryDto(AdminUser user) =>
        new(
            user.Id,
            user.FullName,
            user.Email,
            user.Role.ToString(),
            user.IsActive,
            user.MustChangePassword,
            user.CreatedAtUtc,
            user.UpdatedAtUtc,
            user.LastLoginAtUtc,
            user.MfaEnabled);
}
