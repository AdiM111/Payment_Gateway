namespace PaymentGateway.Application.DTOs;

public sealed record FinancialCurrencyLedgerDto(
    string Currency,
    int CurrencyExponent,
    int PaymentCount,
    int CapturedOrRefundedPaymentCount,
    long GrossCapturedMinorUnits,
    long SucceededRefundedMinorUnits,
    long PendingRefundedMinorUnits,
    long NetSettledMinorUnits);

public sealed record FinancialIntegrityReportDto(
    DateTimeOffset CheckedAtUtc,
    bool IsBalanced,
    int TotalPaymentsChecked,
    int TotalRefundsChecked,
    int AmountBoundViolationCount,
    int RefundLedgerMismatchCount,
    int StatusBalanceViolationCount,
    int ExpiredInProgressIdempotencyCount,
    IReadOnlyCollection<FinancialCurrencyLedgerDto> Currencies);
