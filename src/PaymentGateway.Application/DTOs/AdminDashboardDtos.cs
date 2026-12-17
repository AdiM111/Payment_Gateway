namespace PaymentGateway.Application.DTOs;

public sealed record AdminDashboardQuery(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? Currency = null);

public sealed record DashboardCurrencyVolumeDto(
    string Currency,
    int PaymentCount,
    int SuccessfulPaymentCount,
    long CapturedMinorUnits,
    long RefundedMinorUnits);

public sealed record DashboardCurrencyRefundDto(
    string Currency,
    int TotalCount,
    int SucceededCount,
    int PendingCount,
    int FailedCount,
    long SucceededMinorUnits,
    long PendingMinorUnits);

public sealed record AdminDashboardSummaryDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int TotalMerchants,
    int ActiveMerchants,
    int NewMerchantsInPeriod,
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

public sealed record DashboardDailyAnalyticsPointDto(
    string Date,
    int TotalPayments,
    int SuccessfulPayments,
    int FailedPayments,
    int PendingPayments,
    int CancelledPayments,
    int AttemptCount,
    int AttemptSucceededCount,
    int AttemptFailedCount,
    int RefundCount,
    int SucceededRefundCount,
    long CapturedMinorUnits,
    long RefundedMinorUnits);

public sealed record DashboardDailyCurrencyPointDto(
    string Date,
    string Currency,
    int PaymentCount,
    int SuccessfulPaymentCount,
    long CapturedMinorUnits,
    int RefundCount,
    int SucceededRefundCount,
    long RefundedMinorUnits);

public sealed record DashboardStatusCountDto(
    string Status,
    int Count);

public sealed record AdminDashboardAnalyticsDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    string? SelectedCurrency,
    IReadOnlyCollection<string> AvailableCurrencies,
    IReadOnlyCollection<DashboardDailyAnalyticsPointDto> DailySeries,
    IReadOnlyCollection<DashboardDailyCurrencyPointDto> DailyCurrencySeries,
    IReadOnlyCollection<DashboardStatusCountDto> StatusDistribution);
