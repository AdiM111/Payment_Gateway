using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;

namespace PaymentGateway.Infrastructure.Providers;

/// <summary>
/// Deterministic local Mock Payment Provider for development and testing.
/// Never represents real money movement.
/// </summary>
public sealed class MockPaymentProvider : IPaymentProvider
{
    private readonly IOptionsMonitor<MockProviderOptions> _options;

    public MockPaymentProvider(IOptionsMonitor<MockProviderOptions> options)
    {
        _options = options;
    }

    public string ProviderName => "mock";

    public bool SupportsPartialCapture => _options.CurrentValue.SupportsPartialCapture;

    public bool SupportsMultiplePartialRefunds => _options.CurrentValue.SupportsMultiplePartialRefunds;

    public async Task<ProviderOperationResult> CreatePaymentAsync(
        ProviderCreatePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        await SimulateLatencyAsync(cancellationToken);

        var scenario = ResolveScenario(
            request.MerchantReference,
            request.Description,
            request.Metadata,
            _options.CurrentValue.DefaultOutcome);

        var providerRef = $"mock_pay_{request.PaymentPublicId}";

        return scenario switch
        {
            "captured" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Captured,
                providerRef,
                "mock_captured",
                null,
                request.AmountMinorUnits,
                null,
                null,
                IsSimulated: true),

            "requires_action" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.RequiresAction,
                providerRef,
                "mock_requires_action",
                $"{_options.CurrentValue.HostedActionBaseUrl.TrimEnd('/')}/{request.PaymentPublicId}",
                null,
                null,
                null,
                IsSimulated: true),

            "pending" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Pending,
                providerRef,
                "mock_pending",
                null,
                null,
                null,
                null,
                IsSimulated: true),

            "failed" or "declined" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                providerRef,
                "mock_declined",
                null,
                null,
                "card_declined",
                "Simulated mock provider declined the payment.",
                IsSimulated: true),

            "timeout" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Timeout,
                null,
                "mock_timeout",
                null,
                null,
                "provider_timeout",
                "Simulated mock provider request timed out.",
                IsSimulated: true),

            "unknown" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                null,
                "mock_unknown",
                null,
                null,
                "unknown_outcome",
                "Simulated mock provider returned an indeterminate response.",
                IsSimulated: true),

            _ when request.CaptureImmediately => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Captured,
                providerRef,
                "mock_captured",
                null,
                request.AmountMinorUnits,
                null,
                null,
                IsSimulated: true),

            _ => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Authorized,
                providerRef,
                "mock_authorized",
                null,
                null,
                null,
                null,
                IsSimulated: true)
        };
    }

    public async Task<ProviderOperationResult> AuthorizePaymentAsync(
        ProviderAuthorizePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        await SimulateLatencyAsync(cancellationToken);

        var scenario = ResolveScenario(
            request.MerchantReference,
            null,
            null,
            _options.CurrentValue.DefaultOutcome);

        var providerRef = request.ExistingProviderReference ?? $"mock_auth_{request.PaymentPublicId}";

        return scenario switch
        {
            "failed" or "declined" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                providerRef,
                "mock_auth_declined",
                null,
                null,
                "authorization_declined",
                "Simulated mock authorization declined.",
                IsSimulated: true),

            "timeout" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Timeout,
                providerRef,
                "mock_timeout",
                null,
                null,
                "provider_timeout",
                "Simulated mock authorization timed out.",
                IsSimulated: true),

            "unknown" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                providerRef,
                "mock_unknown",
                null,
                null,
                "unknown_outcome",
                "Simulated mock authorization returned unknown outcome.",
                IsSimulated: true),

            "pending" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Pending,
                providerRef,
                "mock_pending",
                null,
                null,
                null,
                null,
                IsSimulated: true),

            _ => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Authorized,
                providerRef,
                "mock_authorized",
                null,
                null,
                null,
                null,
                IsSimulated: true)
        };
    }

    public async Task<ProviderOperationResult> VerifyPaymentAsync(
        ProviderVerifyPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        await SimulateLatencyAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.ExpectedOrderId) &&
            !string.Equals(request.ExpectedOrderId, request.ProvidedOrderId, StringComparison.Ordinal))
        {
            return new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                request.ExpectedOrderId,
                "mock_verify_failed",
                null,
                null,
                "order_mismatch",
                "Simulated verification order mismatch.",
                IsSimulated: true);
        }

        return new ProviderOperationResult(
            ProviderName,
            ProviderOutcomeKind.Authorized,
            request.ProvidedPaymentId,
            "mock_verified",
            null,
            null,
            null,
            null,
            IsSimulated: true,
            ProviderOrderId: request.ProvidedOrderId);
    }

    public async Task<ProviderOperationResult> CapturePaymentAsync(
        ProviderCapturePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        await SimulateLatencyAsync(cancellationToken);

        var scenario = NormalizeOutcome(_options.CurrentValue.DefaultOutcome);
        var providerRef = request.ProviderReference ?? $"mock_cap_{request.PaymentPublicId}";

        return scenario switch
        {
            "failed" or "declined" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                providerRef,
                "mock_capture_failed",
                null,
                null,
                "capture_rejected",
                "Simulated mock capture was rejected.",
                IsSimulated: true),

            "timeout" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Timeout,
                providerRef,
                "mock_timeout",
                null,
                null,
                "provider_timeout",
                "Simulated mock capture timed out.",
                IsSimulated: true),

            "unknown" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                providerRef,
                "mock_unknown",
                null,
                null,
                "unknown_outcome",
                "Simulated mock capture returned unknown outcome.",
                IsSimulated: true),

            _ => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Captured,
                providerRef,
                "mock_captured",
                null,
                request.CaptureMinorUnits,
                null,
                null,
                IsSimulated: true)
        };
    }

    public async Task<ProviderOperationResult> CancelPaymentAsync(
        ProviderCancelPaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        await SimulateLatencyAsync(cancellationToken);

        var scenario = NormalizeOutcome(_options.CurrentValue.DefaultOutcome);
        var providerRef = request.ProviderReference ?? $"mock_can_{request.PaymentPublicId}";

        return scenario switch
        {
            "timeout" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Timeout,
                providerRef,
                "mock_timeout",
                null,
                null,
                "provider_timeout",
                "Simulated mock cancellation timed out.",
                IsSimulated: true),

            "unknown" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Unknown,
                providerRef,
                "mock_unknown",
                null,
                null,
                "unknown_outcome",
                "Simulated mock cancellation returned unknown outcome.",
                IsSimulated: true),

            "failed" or "declined" => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Failed,
                providerRef,
                "mock_cancel_failed",
                null,
                null,
                "cancel_rejected",
                "Simulated mock cancellation was rejected.",
                IsSimulated: true),

            _ => new ProviderOperationResult(
                ProviderName,
                ProviderOutcomeKind.Authorized, // Normalized via Cancel operation to Cancelled
                providerRef,
                "mock_cancelled",
                null,
                null,
                null,
                null,
                IsSimulated: true)
        };
    }

    public Task<ProviderOperationResult> GetPaymentStatusAsync(
        ProviderStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var providerRef = request.ProviderReference ?? $"mock_pay_{request.PaymentPublicId}";
        var scenario = NormalizeOutcome(_options.CurrentValue.DefaultOutcome);

        var outcome = scenario switch
        {
            "captured" => ProviderOutcomeKind.Captured,
            "requires_action" => ProviderOutcomeKind.RequiresAction,
            "pending" => ProviderOutcomeKind.Pending,
            "failed" or "declined" => ProviderOutcomeKind.Failed,
            "timeout" => ProviderOutcomeKind.Timeout,
            "unknown" => ProviderOutcomeKind.Unknown,
            _ => ProviderOutcomeKind.Authorized
        };

        return Task.FromResult(new ProviderOperationResult(
            ProviderName,
            outcome,
            providerRef,
            $"mock_{outcome.ToString().ToLowerInvariant()}",
            null,
            null,
            null,
            null,
            IsSimulated: true));
    }

    public async Task<ProviderRefundResult> CreateRefundAsync(
        ProviderCreateRefundRequest request,
        CancellationToken cancellationToken = default)
    {
        await SimulateLatencyAsync(cancellationToken);

        var scenario = ResolveRefundScenario(
            request.MerchantReference,
            request.Reason,
            request.Metadata,
            _options.CurrentValue.DefaultRefundOutcome);

        var providerRef = $"mock_ref_{request.RefundPublicId}";

        return scenario switch
        {
            "pending" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Pending,
                providerRef,
                "mock_refund_pending",
                null,
                null,
                IsSimulated: true),

            "processing" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Processing,
                providerRef,
                "mock_refund_processing",
                null,
                null,
                IsSimulated: true),

            "failed" or "declined" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Failed,
                providerRef,
                "mock_refund_failed",
                "refund_rejected",
                "Simulated mock provider rejected the refund.",
                IsSimulated: true),

            "timeout" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Timeout,
                null,
                "mock_refund_timeout",
                "provider_timeout",
                "Simulated mock refund request timed out.",
                IsSimulated: true),

            "unknown" => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Unknown,
                null,
                "mock_refund_unknown",
                "unknown_outcome",
                "Simulated mock refund returned an indeterminate response.",
                IsSimulated: true),

            _ => new ProviderRefundResult(
                ProviderName,
                ProviderRefundOutcomeKind.Succeeded,
                providerRef,
                "mock_refund_succeeded",
                null,
                null,
                IsSimulated: true)
        };
    }

    public Task<ProviderRefundResult> GetRefundStatusAsync(
        ProviderRefundStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var providerRef = request.ProviderReference ?? $"mock_ref_{request.RefundPublicId}";
        var scenario = NormalizeRefundOutcome(_options.CurrentValue.DefaultRefundOutcome);

        var outcome = scenario switch
        {
            "pending" => ProviderRefundOutcomeKind.Pending,
            "processing" => ProviderRefundOutcomeKind.Processing,
            "failed" or "declined" => ProviderRefundOutcomeKind.Failed,
            "timeout" => ProviderRefundOutcomeKind.Timeout,
            "unknown" => ProviderRefundOutcomeKind.Unknown,
            _ => ProviderRefundOutcomeKind.Succeeded
        };

        return Task.FromResult(new ProviderRefundResult(
            ProviderName,
            outcome,
            providerRef,
            $"mock_refund_{outcome.ToString().ToLowerInvariant()}",
            null,
            null,
            IsSimulated: true));
    }

    private async Task SimulateLatencyAsync(CancellationToken cancellationToken)
    {
        var delayMs = _options.CurrentValue.SimulatedLatencyMs;
        if (delayMs > 0)
        {
            await Task.Delay(Math.Min(delayMs, 10_000), cancellationToken);
        }
    }

    private static string ResolveScenario(
        string? merchantReference,
        string? description,
        IReadOnlyDictionary<string, string>? metadata,
        string defaultOutcome)
    {
        if (metadata is not null &&
            metadata.TryGetValue("mockOutcome", out var metaOutcome) &&
            !string.IsNullOrWhiteSpace(metaOutcome))
        {
            return NormalizeOutcome(metaOutcome);
        }

        var combined = $"{merchantReference} {description}";
        if (combined.Contains("mock_timeout", StringComparison.OrdinalIgnoreCase)) return "timeout";
        if (combined.Contains("mock_unknown", StringComparison.OrdinalIgnoreCase)) return "unknown";
        if (combined.Contains("mock_action", StringComparison.OrdinalIgnoreCase)) return "requires_action";
        if (combined.Contains("mock_pending", StringComparison.OrdinalIgnoreCase)) return "pending";
        if (combined.Contains("mock_decline", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("mock_fail", StringComparison.OrdinalIgnoreCase)) return "failed";
        if (combined.Contains("mock_capture", StringComparison.OrdinalIgnoreCase)) return "captured";

        return NormalizeOutcome(defaultOutcome);
    }

    private static string NormalizeOutcome(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "authorized";
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "succeeded" or "success" or "authorized" => "authorized",
            "captured" => "captured",
            "requiresaction" or "requires_action" => "requires_action",
            "pending" or "processing" => "pending",
            "failed" or "declined" => "failed",
            "timeout" => "timeout",
            "unknown" => "unknown",
            var other => other
        };
    }

    private static string ResolveRefundScenario(
        string? merchantReference,
        string? reason,
        IReadOnlyDictionary<string, string>? metadata,
        string defaultOutcome)
    {
        if (metadata is not null &&
            metadata.TryGetValue("mockOutcome", out var metaOutcome) &&
            !string.IsNullOrWhiteSpace(metaOutcome))
        {
            return NormalizeRefundOutcome(metaOutcome);
        }

        var combined = $"{merchantReference} {reason}";
        if (combined.Contains("mock_refund_timeout", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("mock_timeout", StringComparison.OrdinalIgnoreCase)) return "timeout";
        if (combined.Contains("mock_refund_unknown", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("mock_unknown", StringComparison.OrdinalIgnoreCase)) return "unknown";
        if (combined.Contains("mock_refund_pending", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("mock_pending", StringComparison.OrdinalIgnoreCase)) return "pending";
        if (combined.Contains("mock_refund_processing", StringComparison.OrdinalIgnoreCase)) return "processing";
        if (combined.Contains("mock_refund_fail", StringComparison.OrdinalIgnoreCase) ||
            combined.Contains("mock_decline", StringComparison.OrdinalIgnoreCase)) return "failed";

        return NormalizeRefundOutcome(defaultOutcome);
    }

    private static string NormalizeRefundOutcome(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "succeeded";
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "succeeded" or "success" => "succeeded",
            "pending" => "pending",
            "processing" => "processing",
            "failed" or "declined" => "failed",
            "timeout" => "timeout",
            "unknown" => "unknown",
            var other => other
        };
    }
}
