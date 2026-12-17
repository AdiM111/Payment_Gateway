using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Read-only financial integrity verification and cross-currency settlement ledger summary service.
/// </summary>
public interface IFinancialControlsService
{
    Task<FinancialIntegrityReportDto> VerifyLedgerIntegrityAsync(CancellationToken cancellationToken = default);
}
