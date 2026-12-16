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
/// Read-only cross-merchant query service for Admin payment and transaction attempt inspection.
/// Never exposes sensitive secrets, credential hashes, raw card details, or raw provider payloads.
/// </summary>
public sealed class AdminPaymentQueryService : IAdminPaymentQueryService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IValidator<AdminListPaymentsQuery> _paymentsValidator;
    private readonly IValidator<AdminListTransactionsQuery> _transactionsValidator;

    public AdminPaymentQueryService(
        PaymentGatewayDbContext dbContext,
        IValidator<AdminListPaymentsQuery> paymentsValidator,
        IValidator<AdminListTransactionsQuery> transactionsValidator)
    {
        _dbContext = dbContext;
        _paymentsValidator = paymentsValidator;
        _transactionsValidator = transactionsValidator;
    }

    public async Task<PagedResult<AdminPaymentSummaryDto>> ListPaymentsAsync(
        AdminListPaymentsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _paymentsValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var joined =
            from p in _dbContext.Payments.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on p.MerchantId equals m.Id
            select new { Payment = p, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var merchantPublicId = query.MerchantPublicId.Trim();
            joined = joined.Where(x => x.Merchant.PublicId == merchantPublicId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<PaymentStatus>(query.Status, ignoreCase: true, out var statusFilter))
        {
            joined = joined.Where(x => x.Payment.Status == statusFilter);
        }

        if (!string.IsNullOrWhiteSpace(query.Currency))
        {
            var currency = query.Currency.Trim().ToUpperInvariant();
            joined = joined.Where(x => x.Payment.Amount.Currency == Domain.ValueObjects.Currency.FromCode(currency));
        }

        if (query.MinAmountMinorUnits.HasValue)
        {
            var min = query.MinAmountMinorUnits.Value;
            joined = joined.Where(x => x.Payment.Amount.MinorUnits >= min);
        }

        if (query.MaxAmountMinorUnits.HasValue)
        {
            var max = query.MaxAmountMinorUnits.Value;
            joined = joined.Where(x => x.Payment.Amount.MinorUnits <= max);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            joined = joined.Where(x => x.Payment.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            joined = joined.Where(x => x.Payment.CreatedAtUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            joined = joined.Where(x =>
                x.Payment.PublicId.Contains(term) ||
                (x.Payment.MerchantReference != null && x.Payment.MerchantReference.Contains(term)) ||
                (x.Payment.ProviderReference != null && x.Payment.ProviderReference.Contains(term)) ||
                x.Merchant.Name.Contains(term) ||
                x.Merchant.PublicId.Contains(term));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        var sortBy = query.SortBy?.Trim().ToLowerInvariant() ?? "createdatutc";

        joined = sortBy switch
        {
            "amount" => ascending
                ? joined.OrderBy(x => x.Payment.Amount.MinorUnits).ThenBy(x => x.Payment.Id)
                : joined.OrderByDescending(x => x.Payment.Amount.MinorUnits).ThenByDescending(x => x.Payment.Id),
            "status" => ascending
                ? joined.OrderBy(x => x.Payment.Status).ThenBy(x => x.Payment.Id)
                : joined.OrderByDescending(x => x.Payment.Status).ThenByDescending(x => x.Payment.Id),
            _ => ascending
                ? joined.OrderBy(x => x.Payment.CreatedAtUtc).ThenBy(x => x.Payment.Id)
                : joined.OrderByDescending(x => x.Payment.CreatedAtUtc).ThenByDescending(x => x.Payment.Id),
        };

        var rows = await joined
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageItems = hasMore ? rows.Take(pageSize).ToList() : rows;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        var dtos = pageItems
            .Select(x => new AdminPaymentSummaryDto(
                x.Payment.PublicId,
                x.Merchant.PublicId,
                x.Merchant.Name,
                x.Payment.MerchantReference,
                x.Payment.Amount.MinorUnits,
                x.Payment.Amount.Currency.Code,
                x.Payment.CapturedMinorUnits,
                x.Payment.RefundedMinorUnits,
                x.Payment.Status.ToString(),
                x.Payment.Provider,
                x.Payment.ProviderReference,
                x.Payment.CreatedAtUtc,
                x.Payment.UpdatedAtUtc,
                string.Equals(x.Payment.Provider, "mock", StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        return new PagedResult<AdminPaymentSummaryDto>(dtos, pageSize, nextCursor, hasMore);
    }

    public async Task<AdminPaymentDetailsDto> GetPaymentDetailsAsync(
        string paymentPublicId,
        CancellationToken cancellationToken = default)
    {
        var payment = await _dbContext.Payments
            .AsNoTracking()
            .Include(p => p.Attempts)
            .Include(p => p.Refunds)
            .FirstOrDefaultAsync(p => p.PublicId == paymentPublicId, cancellationToken)
            ?? throw new NotFoundException("payment_not_found", $"Payment '{paymentPublicId}' was not found.");

        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == payment.MerchantId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", "Owning merchant was not found.");

        var idempotency = await _dbContext.IdempotencyRecords
            .AsNoTracking()
            .Where(r => r.MerchantId == payment.MerchantId && r.ResponseResourceId == payment.PublicId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => new AdminIdempotencyInfoDto(
                r.Operation,
                r.Status.ToString(),
                r.ResponseStatusCode,
                r.CreatedAtUtc,
                r.ExpiresAtUtc,
                r.CompletedAtUtc))
            .FirstOrDefaultAsync(cancellationToken);

        var providerEvents = await _dbContext.ProviderEvents
            .AsNoTracking()
            .Where(e => e.PaymentId == payment.Id)
            .Select(e => new AdminPaymentEventDto(
                $"ProviderWebhook:{e.Provider}",
                e.EventType,
                e.Outcome.ToString(),
                e.ReceivedAtUtc,
                e.ProviderEventId))
            .ToListAsync(cancellationToken);

        var outboxEvents = await _dbContext.OutboxMessages
            .AsNoTracking()
            .Where(o => o.AggregateType == "Payment" && o.AggregateId == payment.Id)
            .Select(o => new AdminPaymentEventDto(
                "Outbox",
                o.EventType,
                o.Status.ToString(),
                o.CreatedAtUtc,
                o.CorrelationId))
            .ToListAsync(cancellationToken);

        var combinedEvents = providerEvents
            .Concat(outboxEvents)
            .OrderByDescending(e => e.OccurredAtUtc)
            .ToArray();

        var attempts = payment.Attempts
            .OrderBy(a => a.AttemptNumber)
            .Select(a => new PaymentAttemptDto(
                a.PublicId,
                a.AttemptNumber,
                a.Operation.ToString(),
                a.Status.ToString(),
                a.Provider,
                a.ProviderReference,
                a.FailureCode,
                a.FailureMessage,
                a.StartedAtUtc,
                a.CompletedAtUtc))
            .ToArray();

        var isSimulated = string.Equals(payment.Provider, "mock", StringComparison.OrdinalIgnoreCase);

        var refunds = payment.Refunds
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => new RefundDto(
                r.PublicId,
                payment.PublicId,
                r.Amount.MinorUnits,
                r.Amount.Currency.Code,
                r.Status.ToString(),
                r.Provider,
                r.ProviderReference,
                r.ProviderStatus,
                r.MerchantReference,
                r.Reason,
                null,
                r.FailureCode,
                r.FailureReason,
                r.CreatedAtUtc,
                r.UpdatedAtUtc,
                r.CompletedAtUtc,
                isSimulated))
            .ToArray();

        return new AdminPaymentDetailsDto(
            payment.PublicId,
            merchant.PublicId,
            merchant.Name,
            merchant.Status.ToString(),
            payment.MerchantReference,
            payment.Amount.MinorUnits,
            payment.Amount.Currency.Code,
            payment.CapturedMinorUnits,
            payment.RefundedMinorUnits,
            payment.Status.ToString(),
            payment.Provider,
            payment.ProviderReference,
            payment.ProviderStatus,
            payment.Description,
            payment.FailureCode,
            payment.FailureReason,
            payment.CreatedAtUtc,
            payment.UpdatedAtUtc,
            payment.AuthorizedAtUtc,
            payment.CapturedAtUtc,
            payment.CancelledAtUtc,
            payment.FailedAtUtc,
            isSimulated,
            idempotency,
            attempts,
            refunds,
            combinedEvents);
    }

    public async Task<PagedResult<AdminTransactionDto>> ListTransactionsAsync(
        AdminListTransactionsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _transactionsValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = DecodeOffsetCursor(query.Cursor);

        var joined =
            from a in _dbContext.PaymentAttempts.AsNoTracking()
            join p in _dbContext.Payments.AsNoTracking() on a.PaymentId equals p.Id
            join m in _dbContext.Merchants.AsNoTracking() on p.MerchantId equals m.Id
            select new { Attempt = a, Payment = p, Merchant = m };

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
            Enum.TryParse<PaymentAttemptStatus>(query.Status, ignoreCase: true, out var statusFilter))
        {
            joined = joined.Where(x => x.Attempt.Status == statusFilter);
        }

        if (!string.IsNullOrWhiteSpace(query.Operation) &&
            Enum.TryParse<PaymentOperationType>(query.Operation, ignoreCase: true, out var opFilter))
        {
            joined = joined.Where(x => x.Attempt.Operation == opFilter);
        }

        if (query.MinAmountMinorUnits.HasValue)
        {
            var min = query.MinAmountMinorUnits.Value;
            joined = joined.Where(x => x.Payment.Amount.MinorUnits >= min);
        }

        if (query.MaxAmountMinorUnits.HasValue)
        {
            var max = query.MaxAmountMinorUnits.Value;
            joined = joined.Where(x => x.Payment.Amount.MinorUnits <= max);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            joined = joined.Where(x => x.Attempt.StartedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            joined = joined.Where(x => x.Attempt.StartedAtUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            joined = joined.Where(x =>
                x.Attempt.PublicId.Contains(term) ||
                x.Payment.PublicId.Contains(term) ||
                (x.Payment.MerchantReference != null && x.Payment.MerchantReference.Contains(term)) ||
                (x.Attempt.ProviderReference != null && x.Attempt.ProviderReference.Contains(term)) ||
                x.Merchant.Name.Contains(term));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        joined = ascending
            ? joined.OrderBy(x => x.Attempt.StartedAtUtc).ThenBy(x => x.Attempt.Id)
            : joined.OrderByDescending(x => x.Attempt.StartedAtUtc).ThenByDescending(x => x.Attempt.Id);

        var rows = await joined
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageItems = hasMore ? rows.Take(pageSize).ToList() : rows;
        var nextCursor = hasMore ? EncodeOffsetCursor(offset + pageSize) : null;

        var dtos = pageItems
            .Select(x => new AdminTransactionDto(
                x.Attempt.PublicId,
                x.Attempt.AttemptNumber,
                x.Payment.PublicId,
                x.Payment.MerchantReference,
                x.Merchant.PublicId,
                x.Merchant.Name,
                x.Attempt.Operation.ToString(),
                x.Payment.Amount.MinorUnits,
                x.Payment.Amount.Currency.Code,
                x.Attempt.Status.ToString(),
                x.Attempt.Provider,
                x.Attempt.ProviderReference,
                x.Attempt.FailureCode,
                x.Attempt.FailureMessage,
                x.Attempt.StartedAtUtc,
                x.Attempt.CompletedAtUtc))
            .ToArray();

        return new PagedResult<AdminTransactionDto>(dtos, pageSize, nextCursor, hasMore);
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
