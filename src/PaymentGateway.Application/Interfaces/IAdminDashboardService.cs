using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

/// <summary>
/// Read-only cross-merchant dashboard aggregation and analytics query service for authorized platform admins.
/// </summary>
public interface IAdminDashboardService
{
    Task<AdminDashboardSummaryDto> GetSummaryAsync(
        AdminDashboardQuery query,
        CancellationToken cancellationToken = default);

    Task<AdminDashboardAnalyticsDto> GetAnalyticsAsync(
        AdminDashboardQuery query,
        CancellationToken cancellationToken = default);
}
