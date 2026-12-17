using System.Globalization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.ValueObjects;
using PaymentGateway.Infrastructure.Persistence;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Server-side cross-merchant dashboard aggregation and analytics service executing SQL-grouped queries.
/// </summary>
public sealed class AdminDashboardService : IAdminDashboardService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IValidator<AdminDashboardQuery> _queryValidator;
    private readonly IClock _clock;

    public AdminDashboardService(
        PaymentGatewayDbContext dbContext,
        IValidator<AdminDashboardQuery> queryValidator,
        IClock clock)
    {
        _dbContext = dbContext;
        _queryValidator = queryValidator;
        _clock = clock;
    }

    public async Task<AdminDashboardSummaryDto> GetSummaryAsync(
        AdminDashboardQuery query,
        CancellationToken cancellationToken = default)
    {
        await _queryValidator.ValidateAndThrowAsync(query, cancellationToken);
        var (fromUtc, toUtc) = ResolveDateRange(query);

        var merchantCounts = await _dbContext.Merchants
            .AsNoTracking()
            .GroupBy(m => m.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var totalMerchants = merchantCounts.Sum(x => x.Count);
        var activeMerchants = merchantCounts
            .Where(x => x.Status == MerchantStatus.Active)
            .Sum(x => x.Count);

        var newMerchantsInPeriod = await _dbContext.Merchants
            .AsNoTracking()
            .CountAsync(m => m.CreatedAtUtc >= fromUtc && m.CreatedAtUtc <= toUtc, cancellationToken);

        var paymentsQuery = _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.CreatedAtUtc >= fromUtc && p.CreatedAtUtc <= toUtc);

        var refundsQuery = _dbContext.Refunds
            .AsNoTracking()
            .Where(r => r.CreatedAtUtc >= fromUtc && r.CreatedAtUtc <= toUtc);

        var totals = await PaymentSummaryAggregator.AggregateAsync(
            paymentsQuery,
            refundsQuery,
            cancellationToken);

        return new AdminDashboardSummaryDto(
            fromUtc,
            toUtc,
            totalMerchants,
            activeMerchants,
            newMerchantsInPeriod,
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
            totals.VolumeByCurrency,
            totals.RefundsByCurrency);
    }

    public async Task<AdminDashboardAnalyticsDto> GetAnalyticsAsync(
        AdminDashboardQuery query,
        CancellationToken cancellationToken = default)
    {
        await _queryValidator.ValidateAndThrowAsync(query, cancellationToken);
        var (fromUtc, toUtc) = ResolveDateRange(query);
        var requestedCurrency = string.IsNullOrWhiteSpace(query.Currency)
            ? null
            : Currency.FromCode(query.Currency);

        var paymentsBase = _dbContext.Payments
            .AsNoTracking()
            .Where(p => p.CreatedAtUtc >= fromUtc && p.CreatedAtUtc <= toUtc);

        var refundsBase = _dbContext.Refunds
            .AsNoTracking()
            .Where(r => r.CreatedAtUtc >= fromUtc && r.CreatedAtUtc <= toUtc);

        string[]? explicitAvailableCurrencies = null;
        if (requestedCurrency is not null)
        {
            var paymentCurrencies = await paymentsBase
                .Select(p => p.Amount.Currency)
                .Distinct()
                .ToListAsync(cancellationToken);

            var refundCurrencies = await refundsBase
                .Select(r => r.Amount.Currency)
                .Distinct()
                .ToListAsync(cancellationToken);

            explicitAvailableCurrencies = paymentCurrencies
                .Select(c => c.Code)
                .Union(refundCurrencies.Select(c => c.Code), StringComparer.OrdinalIgnoreCase)
                .Select(c => c.ToUpperInvariant())
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            paymentsBase = paymentsBase.Where(p => p.Amount.Currency == requestedCurrency);
            refundsBase = refundsBase.Where(r => r.Amount.Currency == requestedCurrency);
        }

        // Single SQL group-by over Day + Currency + Status eliminates 2 redundant full-range scans of Payments.
        var paymentDayStatusRaw = await paymentsBase
            .GroupBy(p => new
            {
                p.CreatedAtUtc.Year,
                p.CreatedAtUtc.Month,
                p.CreatedAtUtc.Day,
                Currency = p.Amount.Currency,
                p.Status
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                Currency = g.Key.Currency.Code,
                g.Key.Status,
                Count = g.Count(),
                CapturedMinorUnits = g.Sum(p => p.CapturedMinorUnits)
            })
            .ToListAsync(cancellationToken);

        var dailyPaymentsRaw = paymentDayStatusRaw
            .GroupBy(x => new { x.Year, x.Month, x.Day, x.Currency })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Currency,
                TotalCount = g.Sum(x => x.Count),
                SuccessfulCount = g.Sum(x =>
                    (x.Status == PaymentStatus.Authorized ||
                     x.Status == PaymentStatus.Captured ||
                     x.Status == PaymentStatus.PartiallyRefunded ||
                     x.Status == PaymentStatus.Refunded) ? x.Count : 0),
                FailedCount = g.Sum(x => x.Status == PaymentStatus.Failed ? x.Count : 0),
                PendingCount = g.Sum(x =>
                    (x.Status == PaymentStatus.Created ||
                     x.Status == PaymentStatus.RequiresAction ||
                     x.Status == PaymentStatus.Processing) ? x.Count : 0),
                CancelledCount = g.Sum(x => x.Status == PaymentStatus.Cancelled ? x.Count : 0),
                CapturedMinorUnits = g.Sum(x => x.CapturedMinorUnits)
            })
            .ToList();

        var dailyRefundsRaw = await refundsBase
            .GroupBy(r => new
            {
                r.CreatedAtUtc.Year,
                r.CreatedAtUtc.Month,
                r.CreatedAtUtc.Day,
                Currency = r.Amount.Currency
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                Currency = g.Key.Currency.Code,
                RefundCount = g.Count(),
                SucceededRefundCount = g.Sum(r => r.Status == RefundStatus.Succeeded ? 1 : 0),
                SucceededMinorUnits = g.Sum(r => r.Status == RefundStatus.Succeeded ? r.Amount.MinorUnits : 0L)
            })
            .ToListAsync(cancellationToken);

        var availableCurrencies = explicitAvailableCurrencies
            ?? dailyPaymentsRaw
                .Select(x => x.Currency)
                .Union(dailyRefundsRaw.Select(x => x.Currency), StringComparer.OrdinalIgnoreCase)
                .Select(c => c.ToUpperInvariant())
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        var attemptsBase =
            from a in _dbContext.PaymentAttempts.AsNoTracking()
            join p in _dbContext.Payments.AsNoTracking() on a.PaymentId equals p.Id
            where a.StartedAtUtc >= fromUtc && a.StartedAtUtc <= toUtc
                  && (requestedCurrency == null || p.Amount.Currency == requestedCurrency)
            select a;

        var dailyAttemptsRaw = await attemptsBase
            .GroupBy(a => new
            {
                a.StartedAtUtc.Year,
                a.StartedAtUtc.Month,
                a.StartedAtUtc.Day
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                AttemptCount = g.Count(),
                AttemptSucceededCount = g.Sum(a => a.Status == PaymentAttemptStatus.Succeeded ? 1 : 0),
                AttemptFailedCount = g.Sum(a => a.Status == PaymentAttemptStatus.Failed ? 1 : 0)
            })
            .ToListAsync(cancellationToken);

        var statusCountMap = paymentDayStatusRaw
            .GroupBy(x => x.Status)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Count));

        var effectiveVolumeCurrency = requestedCurrency?.Code
            ?? availableCurrencies.FirstOrDefault();

        var currencySeriesLookup = new Dictionary<(string Date, string Currency), CurrencyDailyBucket>();

        foreach (var row in dailyPaymentsRaw)
        {
            var dateKey = FormatDateKey(row.Year, row.Month, row.Day);
            var code = row.Currency.ToUpperInvariant();
            var bucket = GetOrCreateCurrencyBucket(currencySeriesLookup, dateKey, code);
            bucket.PaymentCount += row.TotalCount;
            bucket.SuccessfulPaymentCount += row.SuccessfulCount;
            bucket.FailedPaymentCount += row.FailedCount;
            bucket.PendingPaymentCount += row.PendingCount;
            bucket.CancelledPaymentCount += row.CancelledCount;
            bucket.CapturedMinorUnits += row.CapturedMinorUnits;
        }

        foreach (var row in dailyRefundsRaw)
        {
            var dateKey = FormatDateKey(row.Year, row.Month, row.Day);
            var code = row.Currency.ToUpperInvariant();
            var bucket = GetOrCreateCurrencyBucket(currencySeriesLookup, dateKey, code);
            bucket.RefundCount += row.RefundCount;
            bucket.SucceededRefundCount += row.SucceededRefundCount;
            bucket.RefundedMinorUnits += row.SucceededMinorUnits;
        }

        var dailyCurrencySeries = currencySeriesLookup.Values
            .OrderBy(x => x.Date, StringComparer.Ordinal)
            .ThenBy(x => x.Currency, StringComparer.OrdinalIgnoreCase)
            .Select(x => new DashboardDailyCurrencyPointDto(
                x.Date,
                x.Currency,
                x.PaymentCount,
                x.SuccessfulPaymentCount,
                x.CapturedMinorUnits,
                x.RefundCount,
                x.SucceededRefundCount,
                x.RefundedMinorUnits))
            .ToArray();

        var dailyMap = new SortedDictionary<string, DailyTotalsBucket>(StringComparer.Ordinal);

        foreach (var row in dailyPaymentsRaw)
        {
            var dateKey = FormatDateKey(row.Year, row.Month, row.Day);
            var bucket = GetOrCreateDailyBucket(dailyMap, dateKey);
            bucket.TotalPayments += row.TotalCount;
            bucket.SuccessfulPayments += row.SuccessfulCount;
            bucket.FailedPayments += row.FailedCount;
            bucket.PendingPayments += row.PendingCount;
            bucket.CancelledPayments += row.CancelledCount;
            if (effectiveVolumeCurrency is not null &&
                string.Equals(row.Currency, effectiveVolumeCurrency, StringComparison.OrdinalIgnoreCase))
            {
                bucket.CapturedMinorUnits += row.CapturedMinorUnits;
            }
        }

        foreach (var row in dailyRefundsRaw)
        {
            var dateKey = FormatDateKey(row.Year, row.Month, row.Day);
            var bucket = GetOrCreateDailyBucket(dailyMap, dateKey);
            bucket.RefundCount += row.RefundCount;
            bucket.SucceededRefundCount += row.SucceededRefundCount;
            if (effectiveVolumeCurrency is not null &&
                string.Equals(row.Currency, effectiveVolumeCurrency, StringComparison.OrdinalIgnoreCase))
            {
                bucket.RefundedMinorUnits += row.SucceededMinorUnits;
            }
        }

        foreach (var row in dailyAttemptsRaw)
        {
            var dateKey = FormatDateKey(row.Year, row.Month, row.Day);
            var bucket = GetOrCreateDailyBucket(dailyMap, dateKey);
            bucket.AttemptCount += row.AttemptCount;
            bucket.AttemptSucceededCount += row.AttemptSucceededCount;
            bucket.AttemptFailedCount += row.AttemptFailedCount;
        }

        var dailySeries = dailyMap
            .Select(kvp => new DashboardDailyAnalyticsPointDto(
                kvp.Key,
                kvp.Value.TotalPayments,
                kvp.Value.SuccessfulPayments,
                kvp.Value.FailedPayments,
                kvp.Value.PendingPayments,
                kvp.Value.CancelledPayments,
                kvp.Value.AttemptCount,
                kvp.Value.AttemptSucceededCount,
                kvp.Value.AttemptFailedCount,
                kvp.Value.RefundCount,
                kvp.Value.SucceededRefundCount,
                kvp.Value.CapturedMinorUnits,
                kvp.Value.RefundedMinorUnits))
            .ToArray();

        var statusOrder = new[]
        {
            PaymentStatus.Created,
            PaymentStatus.RequiresAction,
            PaymentStatus.Processing,
            PaymentStatus.Authorized,
            PaymentStatus.Captured,
            PaymentStatus.PartiallyRefunded,
            PaymentStatus.Refunded,
            PaymentStatus.Failed,
            PaymentStatus.Cancelled
        };

        var statusDistribution = statusOrder
            .Where(s => statusCountMap.TryGetValue(s, out var count) && count > 0)
            .Select(s => new DashboardStatusCountDto(s.ToString(), statusCountMap[s]))
            .ToArray();

        return new AdminDashboardAnalyticsDto(
            fromUtc,
            toUtc,
            effectiveVolumeCurrency,
            availableCurrencies,
            dailySeries,
            dailyCurrencySeries,
            statusDistribution);
    }

    private (DateTimeOffset FromUtc, DateTimeOffset ToUtc) ResolveDateRange(AdminDashboardQuery query)
    {
        var nowUtc = _clock.UtcNow.ToUniversalTime();
        var toUtc = (query.ToUtc ?? nowUtc).ToUniversalTime();
        var defaultFrom = new DateTimeOffset(toUtc.UtcDateTime.Date.AddDays(-30), TimeSpan.Zero);
        var fromUtc = (query.FromUtc ?? defaultFrom).ToUniversalTime();
        return (fromUtc, toUtc);
    }

    private static string FormatDateKey(int year, int month, int day)
        => string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}-{day:00}");

    private static CurrencyDailyBucket GetOrCreateCurrencyBucket(
        IDictionary<(string Date, string Currency), CurrencyDailyBucket> map,
        string date,
        string currency)
    {
        if (!map.TryGetValue((date, currency), out var bucket))
        {
            bucket = new CurrencyDailyBucket(date, currency);
            map[(date, currency)] = bucket;
        }

        return bucket;
    }

    private static DailyTotalsBucket GetOrCreateDailyBucket(
        IDictionary<string, DailyTotalsBucket> map,
        string date)
    {
        if (!map.TryGetValue(date, out var bucket))
        {
            bucket = new DailyTotalsBucket();
            map[date] = bucket;
        }

        return bucket;
    }

    private sealed class CurrencyDailyBucket(string date, string currency)
    {
        public string Date { get; } = date;
        public string Currency { get; } = currency;
        public int PaymentCount { get; set; }
        public int SuccessfulPaymentCount { get; set; }
        public int FailedPaymentCount { get; set; }
        public int PendingPaymentCount { get; set; }
        public int CancelledPaymentCount { get; set; }
        public long CapturedMinorUnits { get; set; }
        public int RefundCount { get; set; }
        public int SucceededRefundCount { get; set; }
        public long RefundedMinorUnits { get; set; }
    }

    private sealed class DailyTotalsBucket
    {
        public int TotalPayments { get; set; }
        public int SuccessfulPayments { get; set; }
        public int FailedPayments { get; set; }
        public int PendingPayments { get; set; }
        public int CancelledPayments { get; set; }
        public int AttemptCount { get; set; }
        public int AttemptSucceededCount { get; set; }
        public int AttemptFailedCount { get; set; }
        public int RefundCount { get; set; }
        public int SucceededRefundCount { get; set; }
        public long CapturedMinorUnits { get; set; }
        public long RefundedMinorUnits { get; set; }
    }
}
