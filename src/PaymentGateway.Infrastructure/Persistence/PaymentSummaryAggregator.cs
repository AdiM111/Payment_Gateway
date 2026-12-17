using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;

namespace PaymentGateway.Infrastructure.Persistence;

internal sealed record AggregatedPaymentAndRefundTotals(
    int TotalPayments,
    int SuccessfulPayments,
    int FailedPayments,
    int PendingPayments,
    int CancelledPayments,
    decimal? PaymentSuccessRate,
    int TotalRefunds,
    int SucceededRefunds,
    int PendingRefunds,
    int FailedRefunds,
    int CancelledRefunds,
    IReadOnlyCollection<DashboardCurrencyVolumeDto> VolumeByCurrency,
    IReadOnlyCollection<DashboardCurrencyRefundDto> RefundsByCurrency);

internal static class PaymentSummaryAggregator
{
    public static async Task<AggregatedPaymentAndRefundTotals> AggregateAsync(
        IQueryable<Payment> paymentsQuery,
        IQueryable<Refund> refundsQuery,
        CancellationToken cancellationToken)
    {
        var paymentsByCurrencyRaw = await paymentsQuery
            .GroupBy(p => p.Amount.Currency)
            .Select(g => new
            {
                Currency = g.Key.Code,
                TotalCount = g.Count(),
                SuccessfulCount = g.Sum(p =>
                    (p.Status == PaymentStatus.Authorized ||
                     p.Status == PaymentStatus.Captured ||
                     p.Status == PaymentStatus.PartiallyRefunded ||
                     p.Status == PaymentStatus.Refunded) ? 1 : 0),
                FailedCount = g.Sum(p => p.Status == PaymentStatus.Failed ? 1 : 0),
                PendingCount = g.Sum(p =>
                    (p.Status == PaymentStatus.Created ||
                     p.Status == PaymentStatus.RequiresAction ||
                     p.Status == PaymentStatus.Processing) ? 1 : 0),
                CancelledCount = g.Sum(p => p.Status == PaymentStatus.Cancelled ? 1 : 0),
                CapturedMinorUnits = g.Sum(p => p.CapturedMinorUnits)
            })
            .ToListAsync(cancellationToken);

        var refundsByCurrencyRaw = await refundsQuery
            .GroupBy(r => r.Amount.Currency)
            .Select(g => new
            {
                Currency = g.Key.Code,
                TotalCount = g.Count(),
                SucceededCount = g.Sum(r => r.Status == RefundStatus.Succeeded ? 1 : 0),
                PendingCount = g.Sum(r =>
                    (r.Status == RefundStatus.Created ||
                     r.Status == RefundStatus.Pending ||
                     r.Status == RefundStatus.Processing) ? 1 : 0),
                FailedCount = g.Sum(r => r.Status == RefundStatus.Failed ? 1 : 0),
                CancelledCount = g.Sum(r => r.Status == RefundStatus.Cancelled ? 1 : 0),
                SucceededMinorUnits = g.Sum(r => r.Status == RefundStatus.Succeeded ? r.Amount.MinorUnits : 0L),
                PendingMinorUnits = g.Sum(r =>
                    (r.Status == RefundStatus.Created ||
                     r.Status == RefundStatus.Pending ||
                     r.Status == RefundStatus.Processing)
                        ? r.Amount.MinorUnits
                        : 0L)
            })
            .ToListAsync(cancellationToken);

        var totalPayments = paymentsByCurrencyRaw.Sum(x => x.TotalCount);
        var successfulPayments = paymentsByCurrencyRaw.Sum(x => x.SuccessfulCount);
        var failedPayments = paymentsByCurrencyRaw.Sum(x => x.FailedCount);
        var pendingPayments = paymentsByCurrencyRaw.Sum(x => x.PendingCount);
        var cancelledPayments = paymentsByCurrencyRaw.Sum(x => x.CancelledCount);

        decimal? paymentSuccessRate = totalPayments > 0
            ? Math.Round((decimal)successfulPayments * 100m / totalPayments, 1, MidpointRounding.AwayFromZero)
            : null;

        var totalRefunds = refundsByCurrencyRaw.Sum(x => x.TotalCount);
        var succeededRefunds = refundsByCurrencyRaw.Sum(x => x.SucceededCount);
        var pendingRefunds = refundsByCurrencyRaw.Sum(x => x.PendingCount);
        var failedRefunds = refundsByCurrencyRaw.Sum(x => x.FailedCount);
        var cancelledRefunds = refundsByCurrencyRaw.Sum(x => x.CancelledCount);

        var refundMap = refundsByCurrencyRaw.ToDictionary(
            x => x.Currency.ToUpperInvariant(),
            StringComparer.OrdinalIgnoreCase);

        var paymentMap = paymentsByCurrencyRaw.ToDictionary(
            x => x.Currency.ToUpperInvariant(),
            StringComparer.OrdinalIgnoreCase);

        var allCurrencies = paymentMap.Keys
            .Union(refundMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var volumeByCurrency = allCurrencies
            .Select(code =>
            {
                paymentMap.TryGetValue(code, out var p);
                refundMap.TryGetValue(code, out var r);
                return new DashboardCurrencyVolumeDto(
                    code,
                    p?.TotalCount ?? 0,
                    p?.SuccessfulCount ?? 0,
                    p?.CapturedMinorUnits ?? 0L,
                    r?.SucceededMinorUnits ?? 0L);
            })
            .ToArray();

        var refundsByCurrency = refundsByCurrencyRaw
            .OrderBy(x => x.Currency, StringComparer.OrdinalIgnoreCase)
            .Select(x => new DashboardCurrencyRefundDto(
                x.Currency.ToUpperInvariant(),
                x.TotalCount,
                x.SucceededCount,
                x.PendingCount,
                x.FailedCount,
                x.SucceededMinorUnits,
                x.PendingMinorUnits))
            .ToArray();

        return new AggregatedPaymentAndRefundTotals(
            totalPayments,
            successfulPayments,
            failedPayments,
            pendingPayments,
            cancelledPayments,
            paymentSuccessRate,
            totalRefunds,
            succeededRefunds,
            pendingRefunds,
            failedRefunds,
            cancelledRefunds,
            volumeByCurrency,
            refundsByCurrency);
    }
}
