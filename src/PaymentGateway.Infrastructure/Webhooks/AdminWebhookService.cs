using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Application.Validators;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Webhooks;

/// <summary>
/// Cross-merchant administrative webhook endpoint & delivery monitoring and manual retry service.
/// Strictly protects signing secrets and sanitizes external HTTP error summaries.
/// </summary>
public sealed class AdminWebhookService : IAdminWebhookService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IWebhookUrlValidator _urlValidator;
    private readonly IWebhookDeliveryProcessor _deliveryProcessor;
    private readonly IAuditRecorder _auditRecorder;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IOptionsMonitor<WebhookDeliveryOptions> _deliveryOptions;
    private readonly IValidator<AdminListWebhookEndpointsQuery> _endpointsQueryValidator;
    private readonly IValidator<AdminListWebhookDeliveriesQuery> _deliveriesQueryValidator;
    private readonly IValidator<UpdateWebhookEndpointRequest> _updateValidator;

    public AdminWebhookService(
        PaymentGatewayDbContext dbContext,
        IWebhookUrlValidator urlValidator,
        IWebhookDeliveryProcessor deliveryProcessor,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        IOptionsMonitor<WebhookDeliveryOptions> deliveryOptions,
        IValidator<AdminListWebhookEndpointsQuery> endpointsQueryValidator,
        IValidator<AdminListWebhookDeliveriesQuery> deliveriesQueryValidator,
        IValidator<UpdateWebhookEndpointRequest> updateValidator)
    {
        _dbContext = dbContext;
        _urlValidator = urlValidator;
        _deliveryProcessor = deliveryProcessor;
        _auditRecorder = auditRecorder;
        _clock = clock;
        _correlationContext = correlationContext;
        _deliveryOptions = deliveryOptions;
        _endpointsQueryValidator = endpointsQueryValidator;
        _deliveriesQueryValidator = deliveriesQueryValidator;
        _updateValidator = updateValidator;
    }

    public async Task<PagedResult<AdminWebhookEndpointSummaryDto>> ListEndpointsAsync(
        AdminListWebhookEndpointsQuery query,
        CancellationToken cancellationToken = default)
    {
        await _endpointsQueryValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = WebhookManagementHelper.DecodeOffsetCursor(query.Cursor);

        var joined =
            from e in _dbContext.MerchantWebhookEndpoints.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on e.MerchantId equals m.Id
            select new { Endpoint = e, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var merchantId = query.MerchantPublicId.Trim();
            joined = joined.Where(x => x.Merchant.PublicId == merchantId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<WebhookEndpointStatus>(query.Status, ignoreCase: true, out var statusFilter))
        {
            joined = joined.Where(x => x.Endpoint.Status == statusFilter);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            joined = joined.Where(x =>
                x.Endpoint.PublicId.Contains(term) ||
                x.Endpoint.Url.Contains(term) ||
                x.Merchant.Name.Contains(term) ||
                x.Merchant.PublicId.Contains(term));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        joined = ascending
            ? joined.OrderBy(x => x.Endpoint.CreatedAtUtc).ThenBy(x => x.Endpoint.Id)
            : joined.OrderByDescending(x => x.Endpoint.CreatedAtUtc).ThenByDescending(x => x.Endpoint.Id);

        var rows = await joined
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageItems = hasMore ? rows.Take(pageSize).ToList() : rows;
        var nextCursor = hasMore ? WebhookManagementHelper.EncodeOffsetCursor(offset + pageSize) : null;

        var endpointIds = pageItems.Select(x => x.Endpoint.Id).ToArray();
        var latestDeliveries = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => endpointIds.Contains(d.MerchantWebhookEndpointId))
            .OrderByDescending(d => d.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var latestByEndpoint = latestDeliveries
            .GroupBy(d => d.MerchantWebhookEndpointId)
            .ToDictionary(g => g.Key, g => g.First());

        var dtos = pageItems.Select(x =>
        {
            latestByEndpoint.TryGetValue(x.Endpoint.Id, out var latest);
            return new AdminWebhookEndpointSummaryDto(
                x.Endpoint.PublicId,
                x.Merchant.PublicId,
                x.Merchant.Name,
                x.Endpoint.Url,
                x.Endpoint.Status.ToString(),
                x.Endpoint.SubscribedEvents.ToArray(),
                x.Endpoint.ConsecutiveFailures,
                x.Endpoint.CreatedAtUtc,
                x.Endpoint.UpdatedAtUtc,
                x.Endpoint.PausedAtUtc,
                latest?.Status.ToString(),
                latest?.LastAttemptAtUtc ?? latest?.CreatedAtUtc);
        }).ToArray();

        return new PagedResult<AdminWebhookEndpointSummaryDto>(dtos, pageSize, nextCursor, hasMore);
    }

    public async Task<AdminWebhookEndpointDetailsDto> GetEndpointDetailsAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default)
    {
        var row = await (
            from e in _dbContext.MerchantWebhookEndpoints.AsNoTracking()
            join m in _dbContext.Merchants.AsNoTracking() on e.MerchantId equals m.Id
            where e.PublicId == endpointPublicId
            select new { Endpoint = e, Merchant = m })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var recentDeliveries = await _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => d.MerchantWebhookEndpointId == row.Endpoint.Id)
            .OrderByDescending(d => d.CreatedAtUtc)
            .ThenByDescending(d => d.Id)
            .Take(25)
            .ToListAsync(cancellationToken);

        var deliveryDtos = recentDeliveries
            .Select(d => ToAdminDeliveryDto(d, row.Endpoint, row.Merchant))
            .ToArray();

        return new AdminWebhookEndpointDetailsDto(
            row.Endpoint.PublicId,
            row.Merchant.PublicId,
            row.Merchant.Name,
            row.Merchant.Status.ToString(),
            row.Endpoint.Url,
            row.Endpoint.Status.ToString(),
            row.Endpoint.SubscribedEvents.ToArray(),
            row.Endpoint.ConsecutiveFailures,
            row.Endpoint.CreatedAtUtc,
            row.Endpoint.UpdatedAtUtc,
            row.Endpoint.PausedAtUtc,
            deliveryDtos);
    }

    public async Task<MerchantWebhookEndpointDto> ActivateEndpointAsync(
        string endpointPublicId,
        string adminActor,
        CancellationToken cancellationToken = default)
    {
        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var now = _clock.UtcNow;
        endpoint.Activate(now);

        _auditRecorder.Record(AuditEntry.Record(
            actor: string.IsNullOrWhiteSpace(adminActor) ? "admin:unknown" : adminActor.Trim(),
            action: "webhook_endpoint.activated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: endpoint.MerchantId,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToMerchantDto(endpoint);
    }

    public async Task<MerchantWebhookEndpointDto> DeactivateEndpointAsync(
        string endpointPublicId,
        string adminActor,
        CancellationToken cancellationToken = default)
    {
        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var now = _clock.UtcNow;
        endpoint.Disable(now);

        _auditRecorder.Record(AuditEntry.Record(
            actor: string.IsNullOrWhiteSpace(adminActor) ? "admin:unknown" : adminActor.Trim(),
            action: "webhook_endpoint.deactivated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: endpoint.MerchantId,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToMerchantDto(endpoint);
    }

    public async Task<MerchantWebhookEndpointDto> UpdateEndpointAsync(
        string endpointPublicId,
        UpdateWebhookEndpointRequest request,
        string adminActor,
        CancellationToken cancellationToken = default)
    {
        await _updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var requireHttps = _deliveryOptions.CurrentValue.RequireHttps;
        if (!_urlValidator.TryValidateUrl(request.Url, requireHttps, out var failureReason))
        {
            throw new DomainException("invalid_webhook_url", failureReason ?? "Webhook URL failed security validation.");
        }

        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var now = _clock.UtcNow;
        endpoint.UpdateConfiguration(request.Url, request.SubscribedEvents, now);

        _auditRecorder.Record(AuditEntry.Record(
            actor: string.IsNullOrWhiteSpace(adminActor) ? "admin:unknown" : adminActor.Trim(),
            action: "webhook_endpoint.updated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: endpoint.MerchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"Url={endpoint.Url}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToMerchantDto(endpoint);
    }

    public async Task<PagedResult<AdminWebhookDeliverySummaryDto>> ListDeliveriesAsync(
        AdminListWebhookDeliveriesQuery query,
        CancellationToken cancellationToken = default)
    {
        await _deliveriesQueryValidator.ValidateAndThrowAsync(query, cancellationToken);

        var pageSize = Math.Clamp(query.PageSize, 1, PageRequestValidator.MaxPageSize);
        var offset = WebhookManagementHelper.DecodeOffsetCursor(query.Cursor);

        var joined =
            from d in _dbContext.WebhookDeliveries.AsNoTracking()
            join e in _dbContext.MerchantWebhookEndpoints.AsNoTracking() on d.MerchantWebhookEndpointId equals e.Id
            join m in _dbContext.Merchants.AsNoTracking() on e.MerchantId equals m.Id
            select new { Delivery = d, Endpoint = e, Merchant = m };

        if (!string.IsNullOrWhiteSpace(query.MerchantPublicId))
        {
            var merchantId = query.MerchantPublicId.Trim();
            joined = joined.Where(x => x.Merchant.PublicId == merchantId);
        }

        if (!string.IsNullOrWhiteSpace(query.EndpointPublicId))
        {
            var endpointId = query.EndpointPublicId.Trim();
            joined = joined.Where(x => x.Endpoint.PublicId == endpointId);
        }

        if (!string.IsNullOrWhiteSpace(query.Status) &&
            Enum.TryParse<WebhookDeliveryStatus>(query.Status, ignoreCase: true, out var statusFilter))
        {
            joined = joined.Where(x => x.Delivery.Status == statusFilter);
        }

        if (!string.IsNullOrWhiteSpace(query.EventType))
        {
            var evt = query.EventType.Trim();
            joined = joined.Where(x => x.Delivery.EventType == evt);
        }

        if (query.FromUtc.HasValue)
        {
            var from = query.FromUtc.Value;
            joined = joined.Where(x => x.Delivery.CreatedAtUtc >= from);
        }

        if (query.ToUtc.HasValue)
        {
            var to = query.ToUtc.Value;
            joined = joined.Where(x => x.Delivery.CreatedAtUtc <= to);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            var hasGuid = Guid.TryParse(term, out var deliveryGuid);
            joined = joined.Where(x =>
                (hasGuid && x.Delivery.Id == deliveryGuid) ||
                x.Endpoint.PublicId.Contains(term) ||
                x.Endpoint.Url.Contains(term) ||
                x.Delivery.EventType.Contains(term) ||
                x.Merchant.Name.Contains(term) ||
                x.Merchant.PublicId.Contains(term));
        }

        var ascending = string.Equals(query.SortDirection, "asc", StringComparison.OrdinalIgnoreCase);
        joined = ascending
            ? joined.OrderBy(x => x.Delivery.CreatedAtUtc).ThenBy(x => x.Delivery.Id)
            : joined.OrderByDescending(x => x.Delivery.CreatedAtUtc).ThenByDescending(x => x.Delivery.Id);

        var rows = await joined
            .Skip(offset)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var pageItems = hasMore ? rows.Take(pageSize).ToList() : rows;
        var nextCursor = hasMore ? WebhookManagementHelper.EncodeOffsetCursor(offset + pageSize) : null;

        var dtos = pageItems
            .Select(x => ToAdminDeliveryDto(x.Delivery, x.Endpoint, x.Merchant))
            .ToArray();

        return new PagedResult<AdminWebhookDeliverySummaryDto>(dtos, pageSize, nextCursor, hasMore);
    }

    public async Task<AdminWebhookDeliveryDetailsDto> GetDeliveryDetailsAsync(
        Guid deliveryId,
        CancellationToken cancellationToken = default)
    {
        var row = await (
            from d in _dbContext.WebhookDeliveries.AsNoTracking()
            join e in _dbContext.MerchantWebhookEndpoints.AsNoTracking() on d.MerchantWebhookEndpointId equals e.Id
            join m in _dbContext.Merchants.AsNoTracking() on e.MerchantId equals m.Id
            where d.Id == deliveryId
            select new { Delivery = d, Endpoint = e, Merchant = m })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("webhook_delivery_not_found", $"Webhook delivery '{deliveryId}' was not found.");

        var deliveryIdStr = row.Delivery.Id.ToString("D");
        var audits = await _dbContext.AuditEntries
            .AsNoTracking()
            .Where(a => a.ResourceType == "WebhookDelivery" && a.ResourceId == deliveryIdStr)
            .OrderByDescending(a => a.TimestampUtc)
            .Select(a => new AdminPaymentEventDto(
                $"Audit:{a.Actor}",
                a.Action,
                a.Outcome,
                a.TimestampUtc,
                a.CorrelationId))
            .ToListAsync(cancellationToken);

        return new AdminWebhookDeliveryDetailsDto(
            row.Delivery.Id,
            $"evt_{row.Delivery.OutboxMessageId:N}",
            row.Delivery.EventType,
            row.Endpoint.PublicId,
            row.Endpoint.Url,
            row.Endpoint.Status.ToString(),
            row.Merchant.PublicId,
            row.Merchant.Name,
            row.Delivery.Status.ToString(),
            row.Delivery.AttemptCount,
            row.Delivery.MaxAttempts,
            row.Delivery.LastResponseStatusCode,
            row.Delivery.ResponseClass,
            WebhookManagementHelper.SanitizeError(row.Delivery.LastError),
            row.Delivery.CreatedAtUtc,
            row.Delivery.LastAttemptAtUtc,
            row.Delivery.NextAttemptAtUtc,
            row.Delivery.DeliveredAtUtc,
            WebhookManagementHelper.CanRetry(row.Delivery, row.Endpoint),
            audits);
    }

    public async Task<RetryWebhookDeliveryResultDto> RetryDeliveryAsync(
        Guid deliveryId,
        string adminActor,
        CancellationToken cancellationToken = default)
    {
        var actor = string.IsNullOrWhiteSpace(adminActor) ? "admin:unknown" : adminActor.Trim();
        return await WebhookManagementHelper.ExecuteManualRetryAsync(
            _dbContext,
            _deliveryProcessor,
            _auditRecorder,
            _clock,
            _correlationContext,
            deliveryId,
            requiredMerchantId: null,
            actor,
            cancellationToken);
    }

    private static AdminWebhookDeliverySummaryDto ToAdminDeliveryDto(
        WebhookDelivery delivery,
        MerchantWebhookEndpoint endpoint,
        Merchant merchant) =>
        new(
            delivery.Id,
            $"evt_{delivery.OutboxMessageId:N}",
            endpoint.PublicId,
            endpoint.Url,
            merchant.PublicId,
            merchant.Name,
            delivery.EventType,
            delivery.Status.ToString(),
            delivery.AttemptCount,
            delivery.MaxAttempts,
            delivery.LastResponseStatusCode,
            delivery.ResponseClass,
            WebhookManagementHelper.SanitizeError(delivery.LastError),
            delivery.CreatedAtUtc,
            delivery.LastAttemptAtUtc,
            delivery.NextAttemptAtUtc,
            delivery.DeliveredAtUtc,
            WebhookManagementHelper.CanRetry(delivery, endpoint));

    private static MerchantWebhookEndpointDto ToMerchantDto(MerchantWebhookEndpoint endpoint) =>
        new(
            endpoint.PublicId,
            endpoint.Url,
            endpoint.Status.ToString(),
            endpoint.SubscribedEvents.ToArray(),
            endpoint.ConsecutiveFailures,
            endpoint.CreatedAtUtc,
            endpoint.PausedAtUtc,
            endpoint.UpdatedAtUtc);
}
