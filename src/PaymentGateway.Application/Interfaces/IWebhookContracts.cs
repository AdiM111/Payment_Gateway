using System.Net;
using PaymentGateway.Application.DTOs;

namespace PaymentGateway.Application.Interfaces;

public enum NormalizedWebhookEventType
{
    Unknown = 0,
    PaymentAuthorized = 1,
    PaymentCaptured = 2,
    PaymentFailed = 3,
    PaymentCancelled = 4,
    RefundSucceeded = 5,
    RefundFailed = 6,
    RefundProcessing = 7
}

public sealed record NormalizedProviderEvent(
    string Provider,
    string ProviderEventId,
    string RawEventType,
    NormalizedWebhookEventType NormalizedType,
    string? ProviderReference,
    string? PaymentProviderReference,
    long? CapturedMinorUnits,
    string? FailureCode,
    string? FailureReason,
    DateTimeOffset OccurredAtUtc,
    bool IsSimulated,
    string? ProviderOrderId = null);

public sealed record WebhookVerificationResult(
    bool Succeeded,
    NormalizedProviderEvent? Event,
    string? FailureReason)
{
    public static WebhookVerificationResult Fail(string reason) => new(false, null, reason);

    public static WebhookVerificationResult Success(NormalizedProviderEvent normalizedEvent) =>
        new(true, normalizedEvent, null);
}

public interface IProviderWebhookHandler
{
    string ProviderName { get; }

    WebhookVerificationResult VerifyAndParse(
        ReadOnlyMemory<byte> rawBody,
        IReadOnlyDictionary<string, string> headers,
        DateTimeOffset utcNow);
}

public interface IInboundWebhookService
{
    Task<InboundWebhookAckDto> ProcessAsync(
        string provider,
        ReadOnlyMemory<byte> rawBody,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken = default);
}

public interface IWebhookSecretStore
{
    Task<(string SecretReference, string PlaintextSecret)> CreateSecretAsync(
        Guid merchantId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<string>> GetActiveSigningSecretsAsync(
        string secretReference,
        CancellationToken cancellationToken = default);

    Task<string> RotateSecretAsync(
        string secretReference,
        CancellationToken cancellationToken = default);
}

public sealed record WebhookSignatureHeaders(
    string EventId,
    long TimestampUnix,
    string SignatureHeader);

public interface IWebhookSigner
{
    WebhookSignatureHeaders Sign(
        string eventId,
        long timestampUnix,
        ReadOnlySpan<byte> bodyBytes,
        IReadOnlyCollection<string> activeSecrets);
}

public interface IWebhookUrlValidator
{
    bool TryValidateUrl(string url, bool requireHttps, out string? failureReason);

    bool IsBlockedIpAddress(IPAddress address);
}

public sealed record WebhookSendResult(
    bool Succeeded,
    bool IsTransientFailure,
    int? StatusCode,
    string? ErrorSummary);

public interface IWebhookHttpSender
{
    Task<WebhookSendResult> SendAsync(
        string destinationUrl,
        byte[] bodyBytes,
        WebhookSignatureHeaders signatureHeaders,
        CancellationToken cancellationToken = default);
}

public interface IMerchantWebhookService
{
    Task<CreatedMerchantWebhookEndpointDto> CreateEndpointAsync(
        CreateWebhookEndpointRequest request,
        CancellationToken cancellationToken = default);

    Task<MerchantWebhookEndpointDto> UpdateEndpointAsync(
        string endpointPublicId,
        UpdateWebhookEndpointRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<MerchantWebhookEndpointDto>> ListEndpointsAsync(
        CancellationToken cancellationToken = default);

    Task<MerchantWebhookEndpointDto> ActivateEndpointAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default);

    Task<MerchantWebhookEndpointDto> DeactivateEndpointAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default);

    Task<RotatedWebhookSecretDto> RotateSecretAsync(
        string endpointPublicId,
        CancellationToken cancellationToken = default);

    Task<PagedResult<WebhookDeliveryDto>> ListDeliveriesAsync(
        PageRequest pageRequest,
        CancellationToken cancellationToken = default);

    Task<RetryWebhookDeliveryResultDto> RetryDeliveryAsync(
        Guid deliveryId,
        CancellationToken cancellationToken = default);
}

public interface IOutboxProcessor
{
    Task<int> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken = default);
}

public interface IWebhookDeliveryProcessor
{
    Task<int> ProcessBatchAsync(int batchSize, CancellationToken cancellationToken = default);

    Task<bool> ProcessSingleAsync(Guid deliveryId, CancellationToken cancellationToken = default);
}

public interface IReconciliationProcessor
{
    Task<int> ReconcilePendingAsync(int batchSize, CancellationToken cancellationToken = default);
}

public interface IGatewayMetrics
{
    void RecordWebhookReceived(string provider);

    void RecordInvalidWebhookSignature(string provider);

    void RecordDuplicateWebhook(string provider);

    void RecordEventProcessingFailure(string provider, string reason);

    void RecordWebhookDeliveryOutcome(bool succeeded, string responseClass);

    void RecordWebhookDeliveryRetry(string responseClass);

    void RecordReconciliationFailure(string entityType);

    void UpdateOutboxBacklog(long pendingCount, double oldestPendingAgeSeconds);
}
