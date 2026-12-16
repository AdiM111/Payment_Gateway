using System.Text;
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
/// Tenant-scoped merchant webhook endpoint management and delivery inspection service.
/// </summary>
public sealed class MerchantWebhookService : IMerchantWebhookService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IMerchantContext _merchantContext;
    private readonly IWebhookUrlValidator _urlValidator;
    private readonly IWebhookSecretStore _secretStore;
    private readonly IAuditRecorder _auditRecorder;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IOptionsMonitor<WebhookDeliveryOptions> _deliveryOptions;
    private readonly IWebhookDeliveryProcessor _deliveryProcessor;
    private readonly IValidator<CreateWebhookEndpointRequest> _createValidator;
    private readonly IValidator<UpdateWebhookEndpointRequest> _updateValidator;
    private readonly IValidator<PageRequest> _pageValidator;

    public MerchantWebhookService(
        PaymentGatewayDbContext dbContext,
        IMerchantContext merchantContext,
        IWebhookUrlValidator urlValidator,
        IWebhookSecretStore secretStore,
        IAuditRecorder auditRecorder,
        IClock clock,
        ICorrelationContext correlationContext,
        IOptionsMonitor<WebhookDeliveryOptions> deliveryOptions,
        IWebhookDeliveryProcessor deliveryProcessor,
        IValidator<CreateWebhookEndpointRequest> createValidator,
        IValidator<UpdateWebhookEndpointRequest> updateValidator,
        IValidator<PageRequest> pageValidator)
    {
        _dbContext = dbContext;
        _merchantContext = merchantContext;
        _urlValidator = urlValidator;
        _secretStore = secretStore;
        _auditRecorder = auditRecorder;
        _clock = clock;
        _correlationContext = correlationContext;
        _deliveryOptions = deliveryOptions;
        _deliveryProcessor = deliveryProcessor;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _pageValidator = pageValidator;
    }

    public async Task<CreatedMerchantWebhookEndpointDto> CreateEndpointAsync(
        CreateWebhookEndpointRequest request,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var requireHttps = _deliveryOptions.CurrentValue.RequireHttps;
        if (!_urlValidator.TryValidateUrl(request.Url, requireHttps, out var failureReason))
        {
            throw new DomainException("invalid_webhook_url", failureReason ?? "Webhook URL failed security validation.");
        }

        var (secretReference, plaintextSecret) = await _secretStore.CreateSecretAsync(merchantId, cancellationToken);
        var now = _clock.UtcNow;

        var endpoint = MerchantWebhookEndpoint.Create(
            merchantId,
            request.Url,
            secretReference,
            request.SubscribedEvents,
            now);

        _dbContext.MerchantWebhookEndpoints.Add(endpoint);
        _auditRecorder.Record(AuditEntry.Record(
            actor: $"merchant:{merchantPublicId}",
            action: "webhook_endpoint.created",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"Url={endpoint.Url}"));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreatedMerchantWebhookEndpointDto(ToDto(endpoint), plaintextSecret);
    }

    public async Task<MerchantWebhookEndpointDto> UpdateEndpointAsync(
        string endpointPublicId,
        UpdateWebhookEndpointRequest request,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        await _updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var requireHttps = _deliveryOptions.CurrentValue.RequireHttps;
        if (!_urlValidator.TryValidateUrl(request.Url, requireHttps, out var failureReason))
        {
            throw new DomainException("invalid_webhook_url", failureReason ?? "Webhook URL failed security validation.");
        }

        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId && e.MerchantId == merchantId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var now = _clock.UtcNow;
        endpoint.UpdateConfiguration(request.Url, request.SubscribedEvents, now);

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"merchant:{merchantPublicId}",
            action: "webhook_endpoint.updated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"Url={endpoint.Url}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(endpoint);
    }

    public async Task<IReadOnlyCollection<MerchantWebhookEndpointDto>> ListEndpointsAsync(
        CancellationToken cancellationToken = default)
    {
        var (merchantId, _) = RequireAuthenticatedMerchant();

        var endpoints = await _dbContext.MerchantWebhookEndpoints
            .AsNoTracking()
            .Where(e => e.MerchantId == merchantId)
            .OrderByDescending(e => e.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return endpoints.Select(ToDto).ToArray();
    }

    public async Task<MerchantWebhookEndpointDto> ActivateEndpointAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();

        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId && e.MerchantId == merchantId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var now = _clock.UtcNow;
        endpoint.Activate(now);

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"merchant:{merchantPublicId}",
            action: "webhook_endpoint.activated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchantId,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(endpoint);
    }

    public async Task<MerchantWebhookEndpointDto> DeactivateEndpointAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();

        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId && e.MerchantId == merchantId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var now = _clock.UtcNow;
        endpoint.Disable(now);

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"merchant:{merchantPublicId}",
            action: "webhook_endpoint.deactivated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchantId,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(endpoint);
    }

    public async Task<RotatedWebhookSecretDto> RotateSecretAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();

        var endpoint = await _dbContext.MerchantWebhookEndpoints
            .FirstOrDefaultAsync(e => e.PublicId == endpointPublicId && e.MerchantId == merchantId, cancellationToken)
            ?? throw new NotFoundException("webhook_endpoint_not_found", $"Webhook endpoint '{endpointPublicId}' was not found.");

        var newPlaintextSecret = await _secretStore.RotateSecretAsync(endpoint.SecretReference, cancellationToken);
        var now = _clock.UtcNow;

        _auditRecorder.Record(AuditEntry.Record(
            actor: $"merchant:{merchantPublicId}",
            action: "webhook_endpoint.secret_rotated",
            resourceType: "MerchantWebhookEndpoint",
            resourceId: endpoint.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchantId,
            correlationId: _correlationContext.CorrelationId));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new RotatedWebhookSecretDto(endpoint.PublicId, newPlaintextSecret, now);
    }

    public async Task<PagedResult<WebhookDeliveryDto>> ListDeliveriesAsync(
        PageRequest pageRequest,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, _) = RequireAuthenticatedMerchant();
        await _pageValidator.ValidateAndThrowAsync(pageRequest, cancellationToken);

        var pageSize = Math.Clamp(pageRequest.PageSize, 1, PageRequestValidator.MaxPageSize);

        var endpointMap = await _dbContext.MerchantWebhookEndpoints
            .AsNoTracking()
            .Where(e => e.MerchantId == merchantId)
            .Select(e => new { e.Id, e.PublicId })
            .ToDictionaryAsync(e => e.Id, e => e.PublicId, cancellationToken);

        if (endpointMap.Count == 0)
        {
            return new PagedResult<WebhookDeliveryDto>([], pageSize, null, false);
        }

        var endpointIds = endpointMap.Keys.ToArray();
        var query = _dbContext.WebhookDeliveries
            .AsNoTracking()
            .Where(d => endpointIds.Contains(d.MerchantWebhookEndpointId));

        if (TryDecodeCursor(pageRequest.Cursor, out var cursorCreatedAt, out var cursorId))
        {
            query = query.Where(d =>
                d.CreatedAtUtc < cursorCreatedAt ||
                (d.CreatedAtUtc == cursorCreatedAt && d.Id.CompareTo(cursorId) < 0));
        }

        var items = await query
            .OrderByDescending(d => d.CreatedAtUtc)
            .ThenByDescending(d => d.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = items.Count > pageSize;
        var pageItems = hasMore ? items.Take(pageSize).ToList() : items;
        var nextCursor = hasMore && pageItems.Count > 0
            ? EncodeCursor(pageItems[^1].CreatedAtUtc, pageItems[^1].Id)
            : null;

        var dtos = pageItems.Select(d => new WebhookDeliveryDto(
            d.Id,
            endpointMap[d.MerchantWebhookEndpointId],
            d.EventType,
            d.Status.ToString(),
            d.AttemptCount,
            d.MaxAttempts,
            d.LastResponseStatusCode,
            d.ResponseClass,
            d.LastError,
            d.CreatedAtUtc,
            d.NextAttemptAtUtc,
            d.DeliveredAtUtc)).ToArray();

        return new PagedResult<WebhookDeliveryDto>(dtos, pageSize, nextCursor, hasMore);
    }

    public async Task<RetryWebhookDeliveryResultDto> RetryDeliveryAsync(
        Guid deliveryId,
        CancellationToken cancellationToken = default)
    {
        var (merchantId, merchantPublicId) = RequireAuthenticatedMerchant();
        return await WebhookManagementHelper.ExecuteManualRetryAsync(
            _dbContext,
            _deliveryProcessor,
            _auditRecorder,
            _clock,
            _correlationContext,
            deliveryId,
            merchantId,
            $"merchant:{merchantPublicId}",
            cancellationToken);
    }

    private (Guid MerchantId, string MerchantPublicId) RequireAuthenticatedMerchant()
    {
        if (!_merchantContext.IsAuthenticated ||
            !_merchantContext.MerchantId.HasValue ||
            string.IsNullOrWhiteSpace(_merchantContext.MerchantPublicId))
        {
            throw new ForbiddenException("missing_merchant_context", "Authenticated merchant context is required.");
        }

        return (_merchantContext.MerchantId.Value, _merchantContext.MerchantPublicId);
    }

    private static MerchantWebhookEndpointDto ToDto(MerchantWebhookEndpoint endpoint) =>
        new(
            endpoint.PublicId,
            endpoint.Url,
            endpoint.Status.ToString(),
            endpoint.SubscribedEvents.ToArray(),
            endpoint.ConsecutiveFailures,
            endpoint.CreatedAtUtc,
            endpoint.PausedAtUtc,
            endpoint.UpdatedAtUtc);

    private static string EncodeCursor(DateTimeOffset createdAtUtc, Guid id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{createdAtUtc.UtcTicks}|{id:N}"));

    private static bool TryDecodeCursor(string? cursor, out DateTimeOffset createdAtUtc, out Guid id)
    {
        createdAtUtc = default;
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(cursor)) return false;
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(cursor)).Split('|');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks) || !Guid.TryParseExact(parts[1], "N", out id))
                return false;
            createdAtUtc = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
