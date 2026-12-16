using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

/// <summary>
/// Read-only cross-merchant query service for Admin API credential inspection.
/// Never returns raw secrets or credential hashes.
/// </summary>
public sealed class AdminApiCredentialQueryService : IAdminApiCredentialQueryService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IValidator<AdminListApiCredentialsQuery> _queryValidator;

    public AdminApiCredentialQueryService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        IValidator<AdminListApiCredentialsQuery> queryValidator)
    {
        _dbContext = dbContext;
        _clock = clock;
        _queryValidator = queryValidator;
    }

    public async Task<PagedResult<AdminApiCredentialSummaryDto>> ListCredentialsAsync(
        AdminListApiCredentialsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _queryValidator.ValidateAndThrowAsync(query, cancellationToken);

        var now = _clock.UtcNow;
        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var joined =
            from c in _dbContext.ApiCredentials.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on c.MerchantId equals m.Id
            select new { Credential = c, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var merchantPublicId = query.MerchantPublicId.Trim();
            joined = joined.Where(x => x.Merchant.PublicId == merchantPublicId);
        }

        if (!string.IsNullOrWhiteSpace(query.Environment))
        {
            var env = query.Environment.Trim();
            if (env.Equals("Live", StringComparison.OrdinalIgnoreCase))
            {
                joined = joined.Where(x => x.Credential.KeyPrefix.StartsWith("pg_live_"));
            }
            else if (env.Equals("Test", StringComparison.OrdinalIgnoreCase))
            {
                joined = joined.Where(x => x.Credential.KeyPrefix.StartsWith("pg_test_"));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = query.Status.Trim();
            if (status.Equals("Revoked", StringComparison.OrdinalIgnoreCase))
            {
                joined = joined.Where(x => x.Credential.RevokedAtUtc != null);
            }
            else if (status.Equals("Expired", StringComparison.OrdinalIgnoreCase))
            {
                joined = joined.Where(x =>
                    x.Credential.RevokedAtUtc == null &&
                    x.Credential.ExpiresAtUtc != null &&
                    x.Credential.ExpiresAtUtc <= now);
            }
            else if (status.Equals("Active", StringComparison.OrdinalIgnoreCase))
            {
                joined = joined.Where(x =>
                    x.Credential.RevokedAtUtc == null &&
                    (x.Credential.ExpiresAtUtc == null || x.Credential.ExpiresAtUtc > now));
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            joined = joined.Where(x =>
                x.Credential.PublicId.Contains(term) ||
                x.Credential.Name.Contains(term) ||
                x.Credential.KeyPrefix.Contains(term) ||
                x.Merchant.PublicId.Contains(term) ||
                x.Merchant.Name.Contains(term));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var ordered = ascending
            ? joined.OrderBy(x => x.Credential.CreatedAtUtc).ThenBy(x => x.Credential.PublicId)
            : joined.OrderByDescending(x => x.Credential.CreatedAtUtc).ThenByDescending(x => x.Credential.PublicId);

        var rows = await ordered
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var items = rows.Take(pageSize).ToArray();
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        var dtos = items
            .Select(x => ToSummaryDto(x.Credential, x.Merchant.PublicId, x.Merchant.Name, now))
            .ToArray();

        return new PagedResult<AdminApiCredentialSummaryDto>(dtos, pageSize, nextCursor, hasMore);
    }

    public async Task<AdminApiCredentialDetailsDto> GetCredentialDetailsAsync(
        string credentialPublicId,
        CancellationToken cancellationToken = default)
    {
        var row = await (
            from c in _dbContext.ApiCredentials.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on c.MerchantId equals m.Id
            where c.PublicId == credentialPublicId
            select new { Credential = c, Merchant = m })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("credential_not_found", $"Credential '{credentialPublicId}' was not found.");

        var now = _clock.UtcNow;
        var cred = row.Credential;
        var merchant = row.Merchant;

        var auditRows = await _dbContext.AuditEntries
            .AsNoTracking()
            .Where(a =>
                a.ResourceType == "ApiCredential" &&
                (a.ResourceId == cred.PublicId || a.ResourceId == cred.KeyPrefix))
            .OrderByDescending(a => a.TimestampUtc)
            .Take(50)
            .Select(a => new AdminCredentialAuditEventDto(
                a.Action,
                a.Outcome,
                a.Actor,
                a.CorrelationId,
                a.TimestampUtc,
                a.Details))
            .ToListAsync(cancellationToken);

        return new AdminApiCredentialDetailsDto(
            cred.PublicId,
            merchant.PublicId,
            merchant.Name,
            merchant.Status.ToString(),
            cred.Name,
            cred.KeyPrefix,
            MaskKeyPrefix(cred.KeyPrefix),
            ResolveEnvironment(cred.KeyPrefix),
            GatewayScopes.Parse(cred.Scopes),
            ResolveStatus(cred, now),
            cred.IsActive(now),
            cred.CreatedAtUtc,
            cred.ExpiresAtUtc,
            cred.RevokedAtUtc,
            cred.LastUsedAtUtc,
            auditRows);
    }

    private static AdminApiCredentialSummaryDto ToSummaryDto(
        ApiCredential credential,
        string merchantPublicId,
        string merchantName,
        DateTimeOffset utcNow) =>
        new(
            credential.PublicId,
            merchantPublicId,
            merchantName,
            credential.Name,
            credential.KeyPrefix,
            MaskKeyPrefix(credential.KeyPrefix),
            ResolveEnvironment(credential.KeyPrefix),
            GatewayScopes.Parse(credential.Scopes),
            ResolveStatus(credential, utcNow),
            credential.IsActive(utcNow),
            credential.CreatedAtUtc,
            credential.ExpiresAtUtc,
            credential.RevokedAtUtc,
            credential.LastUsedAtUtc);

    private static string ResolveEnvironment(string keyPrefix) =>
        keyPrefix.StartsWith("pg_live_", StringComparison.Ordinal) ? "Live" : "Test";

    private static string MaskKeyPrefix(string keyPrefix) =>
        string.IsNullOrWhiteSpace(keyPrefix) ? "••••••••" : $"{keyPrefix}.••••••••";

    private static string ResolveStatus(ApiCredential credential, DateTimeOffset utcNow)
    {
        if (credential.RevokedAtUtc.HasValue)
        {
            return "Revoked";
        }

        if (credential.ExpiresAtUtc.HasValue && credential.ExpiresAtUtc.Value <= utcNow)
        {
            return "Expired";
        }

        return "Active";
    }

    private static string EncodeOffsetCursor(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"off|{offset}"));

    private static int DecodeOffsetCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return 0;
        }

        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = decoded.Split('|');
            if (parts.Length == 2 &&
                parts[0] == "off" &&
                int.TryParse(parts[1], out var offset) &&
                offset >= 0)
            {
                return offset;
            }
        }
        catch
        {
            // Fall back cleanly to first page on malformed cursor
        }

        return 0;
    }
}
