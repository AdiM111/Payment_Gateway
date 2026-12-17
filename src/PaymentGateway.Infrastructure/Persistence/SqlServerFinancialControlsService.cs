using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Persistence;

/// <summary>
/// Verifies database-wide payment, refund, status-balance, and idempotency financial invariants
/// using read-only SQL aggregations without exposing customer or provider credentials.
/// </summary>
public sealed class SqlServerFinancialControlsService : IFinancialControlsService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;

    public SqlServerFinancialControlsService(PaymentGatewayDbContext dbContext, IClock clock)
    {
        _dbContext = dbContext;
        _clock = clock;
    }

    public async Task<FinancialIntegrityReportDto> VerifyLedgerIntegrityAsync(
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        var totalPayments = await _dbContext.Payments.AsNoTracking().CountAsync(cancellationToken);
        var totalRefunds = await _dbContext.Refunds.AsNoTracking().CountAsync(cancellationToken);

        var amountBoundViolations = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(p =>
                p.Amount.MinorUnits <= 0 ||
                p.CapturedMinorUnits < 0 ||
                p.CapturedMinorUnits > p.Amount.MinorUnits ||
                p.RefundedMinorUnits < 0 ||
                p.RefundedMinorUnits > p.CapturedMinorUnits,
                cancellationToken);

        var statusBalanceViolations = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(p =>
                (p.Status == PaymentStatus.Refunded && (p.CapturedMinorUnits <= 0 || p.RefundedMinorUnits != p.CapturedMinorUnits)) ||
                (p.Status == PaymentStatus.PartiallyRefunded && (p.RefundedMinorUnits <= 0 || p.RefundedMinorUnits >= p.CapturedMinorUnits)) ||
                (p.Status == PaymentStatus.Captured && p.CapturedMinorUnits <= 0),
                cancellationToken);

        var refundLedgerMismatchCount = await _dbContext.Payments
            .AsNoTracking()
            .CountAsync(p =>
                p.RefundedMinorUnits != (
                    _dbContext.Refunds
                        .Where(r => r.PaymentId == p.Id && r.Status == RefundStatus.Succeeded)
                        .Sum(r => (long?)r.Amount.MinorUnits) ?? 0L),
                cancellationToken);

        var expiredInProgressIdempotencyCount = await _dbContext.IdempotencyRecords
            .AsNoTracking()
            .CountAsync(i => i.Status == IdempotencyStatus.InProgress && i.ExpiresAtUtc <= now, cancellationToken);

        var paymentCurrencyRollups = await _dbContext.Payments
            .AsNoTracking()
            .GroupBy(p => p.Amount.Currency)
            .Select(g => new
            {
                Currency = g.Key.Code,
                PaymentCount = g.Count(),
                CapturedOrRefundedCount = g.Sum(p =>
                    (p.Status == PaymentStatus.Captured ||
                     p.Status == PaymentStatus.PartiallyRefunded ||
                     p.Status == PaymentStatus.Refunded) ? 1 : 0),
                GrossCapturedMinorUnits = g.Sum(p => p.CapturedMinorUnits)
            })
            .ToListAsync(cancellationToken);

        var refundCurrencyRollups = await _dbContext.Refunds
            .AsNoTracking()
            .GroupBy(r => r.Amount.Currency)
            .Select(g => new
            {
                Currency = g.Key.Code,
                SucceededMinorUnits = g.Sum(r => r.Status == RefundStatus.Succeeded ? r.Amount.MinorUnits : 0L),
                PendingMinorUnits = g.Sum(r =>
                    (r.Status == RefundStatus.Created ||
                     r.Status == RefundStatus.Pending ||
                     r.Status == RefundStatus.Processing) ? r.Amount.MinorUnits : 0L)
            })
            .ToListAsync(cancellationToken);

        var paymentMap = paymentCurrencyRollups.ToDictionary(x => x.Currency.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);
        var refundMap = refundCurrencyRollups.ToDictionary(x => x.Currency.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);

        var currencies = paymentMap.Keys
            .Union(refundMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Select(code =>
            {
                paymentMap.TryGetValue(code, out var p);
                refundMap.TryGetValue(code, out var r);
                var gross = p?.GrossCapturedMinorUnits ?? 0L;
                var refunded = r?.SucceededMinorUnits ?? 0L;
                var pendingRefund = r?.PendingMinorUnits ?? 0L;
                var exponent = Currency.FromCode(code).Exponent;

                return new FinancialCurrencyLedgerDto(
                    code,
                    exponent,
                    p?.PaymentCount ?? 0,
                    p?.CapturedOrRefundedCount ?? 0,
                    gross,
                    refunded,
                    pendingRefund,
                    gross - refunded);
            })
            .ToArray();

        var isBalanced = amountBoundViolations == 0 &&
                         refundLedgerMismatchCount == 0 &&
                         statusBalanceViolations == 0;

        return new FinancialIntegrityReportDto(
            now,
            isBalanced,
            totalPayments,
            totalRefunds,
            amountBoundViolations,
            refundLedgerMismatchCount,
            statusBalanceViolations,
            expiredInProgressIdempotencyCount,
            currencies);
    }
}
