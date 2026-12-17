using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

public sealed class MerchantService : IMerchantService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IValidator<CreateMerchantRequest> _createValidator;
    private readonly IValidator<UpdateMerchantRequest> _updateValidator;
    private readonly IValidator<AdminListMerchantsQuery> _listValidator;
    private readonly IValidator<AdminMerchantPaymentSummaryQuery> _summaryValidator;

    public MerchantService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        ICorrelationContext correlationContext,
        IValidator<CreateMerchantRequest> createValidator,
        IValidator<UpdateMerchantRequest> updateValidator,
        IValidator<AdminListMerchantsQuery> listValidator,
        IValidator<AdminMerchantPaymentSummaryQuery> summaryValidator)
    {
        _dbContext = dbContext;
        _clock = clock;
        _correlationContext = correlationContext;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _listValidator = listValidator;
        _summaryValidator = summaryValidator;
    }

    public async Task<MerchantDto> CreateAsync(
        CreateMerchantRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedName = request.Name.Trim();
        var duplicateExists = await _dbContext.Merchants
            .AsNoTracking()
            .AnyAsync(m => m.Name.ToLower() == normalizedName.ToLower(), cancellationToken);

        if (duplicateExists)
        {
            throw new ConflictException(
                "duplicate_merchant",
                $"A merchant named '{normalizedName}' already exists.");
        }

        var currencies = request.AllowedCurrencies.Select(Currency.FromCode).ToArray();
        var now = _clock.UtcNow;
        var merchant = Merchant.Create(
            normalizedName,
            currencies,
            now,
            request.DefaultProvider,
            request.ContactPerson,
            request.Email,
            request.Phone,
            request.BusinessAddress,
            request.BusinessType);

        if (request.MaxPaymentAmountMinorUnits.HasValue || request.AllowedReturnDomains is not null)
        {
            merchant.UpdatePaymentPolicies(request.MaxPaymentAmountMinorUnits, request.AllowedReturnDomains, now);
        }

        _dbContext.Merchants.Add(merchant);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "merchant.created",
            resourceType: "Merchant",
            resourceId: merchant.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchant.Id,
            correlationId: _correlationContext.CorrelationId,
            details: $"Currencies={string.Join(',', merchant.AllowedCurrencies)}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(merchant);
    }

    public async Task<PagedResult<MerchantDto>> ListAsync(
        AdminListMerchantsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _listValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);

        // Step 1: Base read-only query (Admin authorization enforced by API controller policy)
        var merchantsQuery = _dbContext.Merchants.AsNoTracking();

        // Step 2: Server-side search across Name, PublicId, Email, ContactPerson, Phone
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            merchantsQuery = merchantsQuery.Where(m =>
                m.Name.Contains(term) ||
                m.PublicId.Contains(term) ||
                (m.Email != null && m.Email.Contains(term)) ||
                (m.ContactPerson != null && m.ContactPerson.Contains(term)) ||
                (m.Phone != null && m.Phone.Contains(term)));
        }

        // Step 3: Server-side status filter
        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<MerchantStatus>(query.Status.Trim(), ignoreCase: true, out var statusFilter))
        {
            merchantsQuery = merchantsQuery.Where(m => m.Status == statusFilter);
        }

        // Step 4: Server-side UTC date range filter on CreatedAtUtc (inclusive boundaries)
        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value.ToUniversalTime();
            merchantsQuery = merchantsQuery.Where(m => m.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value.ToUniversalTime();
            merchantsQuery = merchantsQuery.Where(m => m.CreatedAtUtc <= to);
        }

        // Step 5: Allowlisted server-side sorting with deterministic secondary tie-breaker
        var sortBy = query.SortBy?.Trim().ToLowerInvariant() ?? "createdatutc";
        var ascending = string.Equals(query.SortDirection?.Trim(), "asc", StringComparison.OrdinalIgnoreCase);

        merchantsQuery = sortBy switch
        {
            "name" => ascending
                ? merchantsQuery.OrderBy(m => m.Name).ThenBy(m => m.Id)
                : merchantsQuery.OrderByDescending(m => m.Name).ThenByDescending(m => m.Id),
            "status" => ascending
                ? merchantsQuery.OrderBy(m => m.Status).ThenBy(m => m.Id)
                : merchantsQuery.OrderByDescending(m => m.Status).ThenByDescending(m => m.Id),
            "updatedatutc" => ascending
                ? merchantsQuery.OrderBy(m => m.UpdatedAtUtc).ThenBy(m => m.Id)
                : merchantsQuery.OrderByDescending(m => m.UpdatedAtUtc).ThenByDescending(m => m.Id),
            _ => ascending
                ? merchantsQuery.OrderBy(m => m.CreatedAtUtc).ThenBy(m => m.Id)
                : merchantsQuery.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id),
        };

        // Step 6: Cursor pagination applied after all filters and sorting
        var offset = DecodeOffsetCursor(query.Cursor);
        var rows = await merchantsQuery
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageItems = hasMore ? rows.Take(pageSize).ToList() : rows;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        return new PagedResult<MerchantDto>(
            pageItems.Select(ToDto).ToArray(),
            pageSize,
            nextCursor,
            hasMore);
    }

    public async Task<MerchantDto> GetByPublicIdAsync(
        string merchantPublicId,
        CancellationToken cancellationToken = default)
    {
        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.PublicId == merchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{merchantPublicId}' was not found.");

        return ToDto(merchant);
    }

    public async Task<AdminMerchantPaymentSummaryDto> GetPaymentSummaryAsync(
        AdminMerchantPaymentSummaryQuery query,
        CancellationToken cancellationToken = default)
    {
        await _summaryValidator.ValidateAndThrowAsync(query, cancellationToken);

        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.PublicId == query.MerchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{query.MerchantPublicId}' was not found.");

        var paymentsQuery = _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.MerchantId == merchant.Id);

        var refundsQuery = _dbContext.Refunds
            .AsNoTracking()
            .Where(r => r.MerchantId == merchant.Id);

        var fromUtc = query.FromUtc?.ToUniversalTime();
        var toUtc = query.ToUtc?.ToUniversalTime();

        if (fromUtc.HasValue)
        {
            var from = fromUtc.Value;
            paymentsQuery = paymentsQuery.Where(p => p.CreatedAtUtc >= from);
            refundsQuery = refundsQuery.Where(r => r.CreatedAtUtc >= from);
        }

        if (toUtc.HasValue)
        {
            var to = toUtc.Value;
            paymentsQuery = paymentsQuery.Where(p => p.CreatedAtUtc <= to);
            refundsQuery = refundsQuery.Where(r => r.CreatedAtUtc <= to);
        }

        var totals = await PaymentSummaryAggregator.AggregateAsync(
            paymentsQuery,
            refundsQuery,
            cancellationToken);

        var lastPaymentAtUtc = await paymentsQuery
            .MaxAsync(p => (DateTimeOffset?)p.CreatedAtUtc, cancellationToken);

        return new AdminMerchantPaymentSummaryDto(
            merchant.PublicId,
            merchant.Name,
            merchant.Status.ToString(),
            fromUtc,
            toUtc,
            totals.TotalPayments,
            totals.SuccessfulPayments,
            totals.FailedPayments,
            totals.PendingPayments,
            totals.CancelledPayments,
            totals.PaymentSuccessRate,
            totals.TotalRefunds,
            totals.SucceededRefunds,
            totals.PendingRefunds,
            totals.FailedRefunds,
            totals.CancelledRefunds,
            lastPaymentAtUtc,
            totals.VolumeByCurrency,
            totals.RefundsByCurrency);
    }

    public async Task<MerchantDto> UpdateAsync(
        string merchantPublicId,
        UpdateMerchantRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await _updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var merchant = await _dbContext.Merchants
            .FirstOrDefaultAsync(m => m.PublicId == merchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{merchantPublicId}' was not found.");

        var normalizedName = request.Name.Trim();
        var duplicateExists = await _dbContext.Merchants
            .AsNoTracking()
            .AnyAsync(
                m => m.Id != merchant.Id && m.Name.ToLower() == normalizedName.ToLower(),
                cancellationToken);

        if (duplicateExists)
        {
            throw new ConflictException(
                "duplicate_merchant",
                $"A merchant named '{normalizedName}' already exists.");
        }

        var now = _clock.UtcNow;
        var currencies = request.AllowedCurrencies.Select(Currency.FromCode).ToArray();
        merchant.UpdateDetails(normalizedName, currencies, request.DefaultProvider, now);
        merchant.UpdateBusinessProfile(
            request.ContactPerson,
            request.Email,
            request.Phone,
            request.BusinessAddress,
            request.BusinessType,
            now);

        if (request.MaxPaymentAmountMinorUnits.HasValue || request.AllowedReturnDomains is not null)
        {
            merchant.UpdatePaymentPolicies(request.MaxPaymentAmountMinorUnits, request.AllowedReturnDomains, now);
        }

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "merchant.updated",
            resourceType: "Merchant",
            resourceId: merchant.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchant.Id,
            correlationId: _correlationContext.CorrelationId,
            details: $"Currencies={string.Join(',', merchant.AllowedCurrencies)}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(merchant);
    }

    public async Task<MerchantDto> ActivateAsync(
        string merchantPublicId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var merchant = await _dbContext.Merchants
            .FirstOrDefaultAsync(m => m.PublicId == merchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{merchantPublicId}' was not found.");

        var now = _clock.UtcNow;
        merchant.Activate(now);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "merchant.activated",
            resourceType: "Merchant",
            resourceId: merchant.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchant.Id,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(merchant);
    }

    public async Task<MerchantDto> DeactivateAsync(
        string merchantPublicId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var merchant = await _dbContext.Merchants
            .FirstOrDefaultAsync(m => m.PublicId == merchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{merchantPublicId}' was not found.");

        var now = _clock.UtcNow;
        merchant.Suspend(now);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "merchant.deactivated",
            resourceType: "Merchant",
            resourceId: merchant.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchant.Id,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(merchant);
    }

    private static MerchantDto ToDto(Merchant merchant) =>
        new(
            merchant.PublicId,
            merchant.Name,
            merchant.Status.ToString(),
            merchant.AllowedCurrencies.ToArray(),
            merchant.DefaultProvider,
            merchant.MaxPaymentAmountMinorUnits,
            merchant.AllowedReturnDomains.ToArray(),
            merchant.CreatedAtUtc,
            merchant.UpdatedAtUtc,
            merchant.ContactPerson,
            merchant.Email,
            merchant.Phone,
            merchant.BusinessAddress,
            merchant.BusinessType);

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
            // Handled cleanly via validator on invalid cursors
        }

        return 0;
    }
}
