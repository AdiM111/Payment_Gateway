using PaymentGateway.Domain.Entities;
using PaymentGateway.Infrastructure.Logging;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class DiagnosticSanitizerTests
{
    [Fact]
    public void SanitizeText_ShouldRedactApiSecretsWebhookSecretsPasswordsTokensAndCards()
    {
        const string dirty =
            "Failure calling endpoint: Authorization=Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.abc " +
            "key=pg_live_123456789012.SUPERSECRETVALUE123 whsec_abcdef123456 Password=SqlPass123! " +
            "card=4111111111111111\n   at MyStack.Method()";

        var sanitized = DiagnosticSanitizer.SanitizeText(dirty);

        Assert.NotNull(sanitized);
        Assert.DoesNotContain("SUPERSECRETVALUE123", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("whsec_abcdef123456", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("SqlPass123!", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("4111111111111111", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("MyStack.Method", sanitized, StringComparison.Ordinal);
        Assert.Contains("pg_live_123456789012.[REDACTED]", sanitized, StringComparison.Ordinal);
        Assert.Contains("whsec_[REDACTED]", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeOutboxPayload_ShouldKeepSafePaymentFieldsAndStripSecrets()
    {
        const string payload = """
            {
              "paymentPublicId": "pay_123",
              "merchantPublicId": "mrc_abc",
              "amountMinorUnits": 2500,
              "currency": "USD",
              "status": "Captured",
              "signingSecret": "whsec_should_be_redacted",
              "unexpectedInternalField": "ignored"
            }
            """;

        var sanitized = DiagnosticSanitizer.SanitizeOutboxPayload(payload);

        Assert.NotNull(sanitized);
        Assert.Contains("pay_123", sanitized, StringComparison.Ordinal);
        Assert.Contains("USD", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("whsec_should_be_redacted", sanitized, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("unexpectedInternalField", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public void WorkerHeartbeat_ShouldTrackCycleSuccessAndFailureHealthTransitions()
    {
        var t0 = DateTimeOffset.UtcNow;
        var hb = WorkerHeartbeat.Initialize("OutboxWorker", 5, t0);
        Assert.Equal("Starting", hb.Status);

        hb.RecordCycleSuccess(5, 4, t0.AddSeconds(5));
        Assert.Equal("Healthy", hb.Status);
        Assert.Equal(4, hb.TotalProcessedCount);
        Assert.Equal(0, hb.ConsecutiveFailures);

        hb.RecordCycleFailure(5, "Transient SQL timeout", t0.AddSeconds(10));
        Assert.Equal("Degraded", hb.Status);
        Assert.Equal(1, hb.ConsecutiveFailures);

        hb.RecordCycleFailure(5, "Transient SQL timeout", t0.AddSeconds(15));
        hb.RecordCycleFailure(5, "Persistent failure", t0.AddSeconds(20));
        Assert.Equal("Unhealthy", hb.Status);
        Assert.Equal(3, hb.ConsecutiveFailures);

        hb.RecordCycleSuccess(5, 1, t0.AddSeconds(25));
        Assert.Equal("Healthy", hb.Status);
        Assert.Null(hb.LastErrorSummary);
    }
}
