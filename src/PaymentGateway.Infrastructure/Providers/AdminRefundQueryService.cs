using System.Text;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Read-only administrative query service for cross-merchant refund inspection, totals, and event timelines.
/// Never exposes sensitive card fields, secrets, or idempotency hashes.
/// </summary>
public sealed class AdminRefundQueryService : IAdminRefundQueryService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IValidator<AdminListRefundsQuery> _queryValidator;

    public AdminRefundQueryService(
        PaymentGatewayDbContext dbContext,
        IValidator<AdminListRefundsQuery> queryValidator)
    {
        _dbContext = dbContext;
        _queryValidator = queryValidator;
    }

    public async Task<AdminRefundPageResult> ListRefundsAsync(
        AdminListRefundsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _queryValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var joined =
            from r in _dbContext.Refunds.AsNoTracking()
            join p in _dbContext.Payments.AsNoTracking() on r.PaymentId equals p.Id
            join m in _dbContext.Merchants.AsNoTracking() on r.MerchantId equals m.Id
            select new { Refund = r, Payment = p, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var merchantPublicId = query.MerchantPublicId.Trim();
            joined = joined.Where(x => x.Merchant.PublicId == merchantPublicId);
        }

        if (!string.IsNullOrWhiteSpace(query.PaymentPublicId))
        {
            var paymentPublicId = query.PaymentPublicId.Trim();
            joined = joined.Where(x => x.Payment.PublicId == paymentPublicId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<RefundStatus>(query.Status, ignoreCase: true, out var statusFilter))
        {
            joined = joined.Where(x => x.Refund.Status == statusFilter);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            joined = joined.Where(x => x.Refund.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            joined = joined.Where(x => x.Refund.CreatedAtUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            joined = joined.Where(x =>
                x.Refund.PublicId.Contains(term) ||
                x.Payment.PublicId.Contains(term) ||
                (x.Refund.MerchantReference != null && x.Refund.MerchantReference.Contains(term)) ||
                (x.Refund.ProviderReference != null && x.Refund.ProviderReference.Contains(term)) ||
                x.Merchant.Name.Contains(term) ||
                x.Merchant.PublicId.Contains(term));
        }

        // Compute server-side counts and per-currency totals matching active filters
        var totalMatchingCount = await joined.CountAsync(cancellationToken);

        var totalsRaw = await joined
            .GroupBy(x => x.Refund.Amount.Currency)
            .Select(g => new
            {
                Currency = g.Key.Code,
                TotalAmount = g.Sum(x => x.Refund.Amount.MinorUnits),
                SucceededAmount = g.Sum(x => x.Refund.Status == RefundStatus.Succeeded ? x.Refund.Amount.MinorUnits : 0L),
                Count = g.Count()
            })
            .ToListAsync(cancellationToken);

        var totalsByCurrency = totalsRaw
            .OrderBy(t => t.Currency, StringComparer.Ordinal)
            .Select(t => new CurrencyRefundTotalDto(t.Currency, t.TotalAmount, t.SucceededAmount, t.Count))
            .ToArray();

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var sortBy = query.SortBy?.Trim().ToLowerInvariant() ?? "createdatutc";

        joined = sortBy switch
        {
            "amount" => ascending
                ? joined.OrderBy(x => x.Refund.Amount.MinorUnits).ThenBy(x => x.Refund.Id)
                : joined.OrderByDescending(x => x.Refund.Amount.MinorUnits).ThenByDescending(x => x.Refund.Id),
            "status" => ascending
                ? joined.OrderBy(x => x.Refund.Status).ThenBy(x => x.Refund.Id)
                : joined.OrderByDescending(x => x.Refund.Status).ThenByDescending(x => x.Refund.Id),
            _ => ascending
                ? joined.OrderBy(x => x.Refund.CreatedAtUtc).ThenBy(x => x.Refund.Id)
                : joined.OrderByDescending(x => x.Refund.CreatedAtUtc).ThenByDescending(x => x.Refund.Id),
        };

        var rows = await joined
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageItems = hasMore ? rows.Take(pageSize).ToList() : rows;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        var dtos = pageItems
            .Select(x => new AdminRefundSummaryDto(
                x.Refund.PublicId,
                x.Payment.PublicId,
                x.Merchant.PublicId,
                x.Merchant.Name,
                x.Refund.Amount.MinorUnits,
                x.Refund.Amount.Currency.Code,
                x.Refund.Status.ToString(),
                x.Refund.Reason,
                x.Refund.MerchantReference,
                x.Refund.Provider,
                x.Refund.ProviderReference,
                x.Refund.CreatedAtUtc,
                x.Refund.UpdatedAtUtc,
                x.Refund.CompletedAtUtc,
                string.Equals(x.Refund.Provider, "mock", StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        return new AdminRefundPageResult(
            dtos,
            pageSize,
            nextCursor,
            hasMore,
            totalMatchingCount,
            totalsByCurrency);
    }

    public async Task<AdminRefundDetailsDto> GetRefundDetailsAsync(
        string refundPublicId,
        CancellationToken cancellationToken = default)
    {
        var refund = await _dbContext.Refunds
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.PublicId == refundPublicId, cancellationToken)
            ?? throw new NotFoundException("refund_not_found", $"Refund '{refundPublicId}' was not found.");

        var payment = await _dbContext.Payments
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == refund.PaymentId, cancellationToken)
            ?? throw new NotFoundException("payment_not_found", "Owning payment was not found.");

        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == refund.MerchantId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", "Owning merchant was not found.");

        var idempotency = await _dbContext.IdempotencyRecords
            .AsNoTracking()
            .Where(i => i.MerchantId == refund.MerchantId && i.ResponseResourceId == refund.PublicId)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Select(i => new AdminIdempotencyInfoDto(
                i.Operation,
                i.Status.ToString(),
                i.ResponseStatusCode,
                i.CreatedAtUtc,
                i.ExpiresAtUtc,
                i.CompletedAtUtc))
            .FirstOrDefaultAsync(cancellationToken);

        var outboxEvents = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(o => o.AggregateType == "Refund" && o.AggregateId == refund.Id)
            .Select(o => new AdminPaymentEventDto(
                "Outbox",
                o.EventType,
                o.Status.ToString(),
                o.CreatedAtUtc,
                o.CorrelationId))
            .ToListAsync(cancellationToken);

        var auditEvents = await _dbContext.AuditEntries
            .AsNoTracking()
            .Where(a => a.ResourceType == "Refund" && a.ResourceId == refund.PublicId)
            .Select(a => new AdminPaymentEventDto(
                $"Audit:{a.Actor}",
                a.Action,
                a.Outcome,
                a.TimestampUtc,
                a.CorrelationId))
            .ToListAsync(cancellationToken);

        var combinedEvents = outboxEvents
            .Concat(auditEvents)
            .OrderByDescending(e => e.OccurredAtUtc)
            .ToArray();

        return new AdminRefundDetailsDto(
            refund.PublicId,
            payment.PublicId,
            merchant.PublicId,
            merchant.Name,
            merchant.Status.ToString(),
            payment.Amount.MinorUnits,
            payment.CapturedMinorUnits,
            payment.RefundedMinorUnits,
            payment.RemainingRefundableMinorUnits,
            payment.Status.ToString(),
            refund.Amount.MinorUnits,
            refund.Amount.Currency.Code,
            refund.Status.ToString(),
            refund.Reason,
            refund.MerchantReference,
            refund.Provider,
            refund.ProviderReference,
            refund.ProviderStatus,
            refund.FailureCode,
            refund.FailureReason,
            refund.CreatedAtUtc,
            refund.UpdatedAtUtc,
            refund.CompletedAtUtc,
            string.Equals(refund.Provider, "mock", StringComparison.OrdinalIgnoreCase),
            idempotency,
            combinedEvents);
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
            // Fall back safely to page 0
        }

        return 0;
    }
}
