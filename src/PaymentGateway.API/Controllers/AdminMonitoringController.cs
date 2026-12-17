using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PaymentGateway.API.Security;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.API.Controllers;

/// <summary>
/// Read-only privileged administrative observability endpoints for Audit Logs, Transactional Outbox,
/// Reconciliation Diagnostics, and Background Worker Health.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/admin")]
[Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminRead)]
public sealed class AdminMonitoringController : ControllerBase
{
    private readonly IAdminMonitoringService _monitoringService;
    private readonly IAdminObservabilityService _observabilityService;
    private readonly IDatabaseBackupService _backupService;
    private readonly IFinancialControlsService _financialControlsService;

    public AdminMonitoringController(
        IAdminMonitoringService monitoringService,
        IAdminObservabilityService observabilityService,
        IDatabaseBackupService backupService,
        IFinancialControlsService financialControlsService)
    {
        _monitoringService = monitoringService;
        _observabilityService = observabilityService;
        _backupService = backupService;
        _financialControlsService = financialControlsService;
    }

    [HttpGet("audit-logs")]
    [ProducesResponseType(typeof(PagedResult<AdminAuditLogSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminAuditLogSummaryDto>>> ListAuditLogs(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? actorType = null,
        [FromQuery] string? action = null,
        [FromQuery] string? resourceType = null,
        [FromQuery] string? outcome = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListAuditLogsQuery(
            pageSize,
            cursor,
            search,
            actorType,
            action,
            resourceType,
            outcome,
            merchantId,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _monitoringService.ListAuditLogsAsync(query, cancellationToken));
    }

    [HttpGet("audit-logs/{id:guid}")]
    [ProducesResponseType(typeof(AdminAuditLogDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminAuditLogDetailsDto>> GetAuditLogDetails(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetAuditLogDetailsAsync(id, cancellationToken));
    }

    [HttpGet("outbox")]
    [ProducesResponseType(typeof(PagedResult<AdminOutboxSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminOutboxSummaryDto>>> ListOutboxMessages(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? eventType = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListOutboxQuery(
            pageSize,
            cursor,
            search,
            status,
            eventType,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _monitoringService.ListOutboxMessagesAsync(query, cancellationToken));
    }

    [HttpGet("outbox/{id:guid}")]
    [ProducesResponseType(typeof(AdminOutboxDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminOutboxDetailsDto>> GetOutboxMessageDetails(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetOutboxMessageDetailsAsync(id, cancellationToken));
    }

    [HttpGet("reconciliation")]
    [ProducesResponseType(typeof(PagedResult<AdminReconciliationSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminReconciliationSummaryDto>>> ListReconciliations(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? search = null,
        [FromQuery] string? provider = null,
        [FromQuery] string? result = null,
        [FromQuery] string? merchantId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListReconciliationQuery(
            pageSize,
            cursor,
            search,
            provider,
            result,
            merchantId,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _monitoringService.ListReconciliationsAsync(query, cancellationToken));
    }

    [HttpGet("reconciliation/{id}")]
    [ProducesResponseType(typeof(AdminReconciliationDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AdminReconciliationDetailsDto>> GetReconciliationDetails(
        string id,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetReconciliationDetailsAsync(id, cancellationToken));
    }

    [HttpGet("workers/health")]
    [ProducesResponseType(typeof(AdminWorkersHealthResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminWorkersHealthResponseDto>> GetWorkersHealth(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _monitoringService.GetWorkersHealthAsync(cancellationToken));
    }

    [HttpGet("observability/summary")]
    [ProducesResponseType(typeof(AdminObservabilitySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminObservabilitySummaryDto>> GetObservabilitySummary(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _observabilityService.GetSummaryAsync(cancellationToken));
    }

    [HttpGet("observability/health")]
    [ProducesResponseType(typeof(AdminDetailedHealthDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AdminDetailedHealthDto>> GetDetailedHealth(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _observabilityService.GetDetailedHealthAsync(cancellationToken));
    }

    [HttpGet("observability/logs")]
    [ProducesResponseType(typeof(PagedResult<AdminApplicationLogEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AdminApplicationLogEntryDto>>> ListApplicationLogs(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        [FromQuery] string? level = null,
        [FromQuery] string? search = null,
        [FromQuery] string? correlationId = null,
        [FromQuery] DateTimeOffset? fromUtc = null,
        [FromQuery] DateTimeOffset? toUtc = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new AdminListApplicationLogsQuery(
            pageSize,
            cursor,
            level,
            search,
            correlationId,
            fromUtc,
            toUtc,
            sortDirection);

        return Ok(await _observabilityService.ListApplicationLogsAsync(query, cancellationToken));
    }

    [HttpGet("backups/capabilities")]
    [ProducesResponseType(typeof(DatabaseCapabilitiesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<DatabaseCapabilitiesDto>> GetBackupCapabilities(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _backupService.GetCapabilitiesAsync(cancellationToken));
    }

    [HttpGet("backups/history")]
    [ProducesResponseType(typeof(PagedResult<DatabaseBackupRecordDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<DatabaseBackupRecordDto>>> ListBackupHistory(
        [FromQuery] int pageSize = 25,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _backupService.ListBackupHistoryAsync(new PageRequest(pageSize, cursor), cancellationToken));
    }

    [HttpPost("backups")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(DatabaseBackupRecordDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DatabaseBackupRecordDto>> CreateDatabaseBackup(
        [FromBody] CreateDatabaseBackupRequest? request,
        CancellationToken cancellationToken = default)
    {
        var actor = User.Identity?.Name ?? "superadmin:unknown";
        var created = await _backupService.CreateBackupAsync(
            (request ?? new CreateDatabaseBackupRequest()).BackupType,
            actor,
            cancellationToken);

        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPost("backups/prune")]
    [Authorize(AuthenticationSchemes = AuthConstants.AdminScheme, Policy = AuthConstants.Policies.AdminSuperAdmin)]
    [ProducesResponseType(typeof(BackupRetentionPruneResultDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<BackupRetentionPruneResultDto>> PruneExpiredBackups(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _backupService.PruneExpiredBackupsAsync(cancellationToken));
    }

    [HttpGet("financial-controls/integrity")]
    [ProducesResponseType(typeof(FinancialIntegrityReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<FinancialIntegrityReportDto>> VerifyFinancialIntegrity(
        CancellationToken cancellationToken = default)
    {
        return Ok(await _financialControlsService.VerifyLedgerIntegrityAsync(cancellationToken));
    }
}
