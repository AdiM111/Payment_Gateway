using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Read-only Admin observability and operational monitoring service covering Audit Logs, Outbox, Reconciliation, and Worker Health.
/// </summary>
public interface IAdminMonitoringService
{
    Task<PagedResult<AdminAuditLogSummaryDto>> ListAuditLogsAsync(
        AdminListAuditLogsQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminAuditLogDetailsDto> GetAuditLogDetailsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdminOutboxSummaryDto>> ListOutboxMessagesAsync(
        AdminListOutboxQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminOutboxDetailsDto> GetOutboxMessageDetailsAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<PagedResult<AdminReconciliationSummaryDto>> ListReconciliationsAsync(
        AdminListReconciliationQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminReconciliationDetailsDto> GetReconciliationDetailsAsync(
        string reconciliationId,
        CancellationToken cancellationToken = default);

    Task<AdminWorkersHealthResponseDto> GetWorkersHealthAsync(
        CancellationToken cancellationToken = default);
}
