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
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

public sealed class MerchantService : IMerchantService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IValidator<CreateMerchantRequest> _createValidator;
    private readonly IValidator<UpdateMerchantRequest> _updateValidator;
    private readonly IValidator<PageRequest> _pageValidator;

    public MerchantService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        ICorrelationContext correlationContext,
        IValidator<CreateMerchantRequest> createValidator,
        IValidator<UpdateMerchantRequest> updateValidator,
        IValidator<PageRequest> pageValidator)
    {
        _dbContext = dbContext;
        _clock = clock;
        _correlationContext = correlationContext;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _pageValidator = pageValidator;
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
        var merchant = Merchant.Create(normalizedName, currencies, now, request.DefaultProvider);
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
        PageRequest pageRequest,
        CancellationToken cancellationToken = default)
    {
        await _pageValidator.ValidateAndThrowAsync(pageRequest, cancellationToken);

        var pageSize = Math.Clamp(pageRequest.PageSize, 1, PageRequestValidator.MaxPageSize);
        var query = _dbContext.Merchants.AsNoTracking();

        if (TryDecodeCursor(pageRequest.Cursor, out var cursorCreatedAt, out var cursorId))
        {
            query = query.Where(m =>
                m.CreatedAtUtc > cursorCreatedAt ||
                (m.CreatedAtUtc == cursorCreatedAt && m.Id.CompareTo(cursorId) > 0));
        }

        var items = await query
            .OrderBy(m => m.CreatedAtUtc)
            .ThenBy(m => m.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = items.Count > pageSize;
        var pageItems = hasMore ? items.Take(pageSize).ToList() : items;
        var nextCursor = hasMore && pageItems.Count > 0
            ? EncodeCursor(pageItems[^1].CreatedAtUtc, pageItems[^1].Id)
            : null;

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
            merchant.UpdatedAtUtc);

    private static string EncodeCursor(DateTimeOffset createdAtUtc, Guid id)
    {
        var raw = $"{createdAtUtc.UtcTicks}|{id:N}";
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
    }

    private static bool TryDecodeCursor(string? cursor, out DateTimeOffset createdAtUtc, out Guid id)
    {
        createdAtUtc = default;
        id = Guid.Empty;

        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }

        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var parts = raw.Split('|');
            if (parts.Length != 2 ||
                !long.TryParse(parts[0], out var ticks) ||
                !Guid.TryParseExact(parts[1], "N", out id))
            {
                return false;
            }

            createdAtUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
