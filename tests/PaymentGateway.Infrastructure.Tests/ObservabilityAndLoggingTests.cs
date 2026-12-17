using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Infrastructure.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class ObservabilityAndLoggingTests
{
    [Fact]
    public void SensitiveDataDestructuringPolicy_And_DiagnosticSanitizer_ShouldRedactAllForbiddenSecrets()
    {
        var sensitivePayload = new
        {
            MerchantId = "mrc_123",
            Password = "SuperPassword!99",
            PasswordHash = "pbkdf2$hash",
            ResetToken = "rst_secret_123",
            AccessToken = "eyJhbGciOiJIUzI1NiJ9.payload123.sig456",
            RefreshToken = "rf_secret_abc",
            PlaintextApiKey = "pg_live_abc123.verysecret99",
            RazorpayKeySecret = "rzp_secret_987",
            SendGridApiKey = "SG.abcdef123456.xyz",
            WebhookSecret = "whsec_live_secret_value",
            MfaEncryptionKey = "base64mfaencryptionkey==",
            TotpCode = "123456",
            RecoveryCodes = "rec_code_1,rec_code_2",
            Cvv = "742",
            CardNumber = "4111111111111111"
        };

        var sink = new CaptureSink();
        using var logger = new LoggerConfiguration()
            .Destructure.With<SensitiveDataDestructuringPolicy>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        logger.Information("Processing sensitive DTO {@Payload}", sensitivePayload);
        var logEvent = sink.Events.Last();
        var rendered = logEvent.RenderMessage();
        var propsString = string.Join("|", logEvent.Properties.Select(p => $"{p.Key}:{p.Value}"));

        Assert.DoesNotContain("SuperPassword!99", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("pbkdf2$hash", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("rst_secret_123", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("payload123", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("rf_secret_abc", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("verysecret99", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("rzp_secret_987", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("SG.abcdef123456.xyz", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("whsec_live_secret_value", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("base64mfaencryptionkey==", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("742", propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("4111111111111111", propsString, StringComparison.Ordinal);
        Assert.Contains("mrc_123", propsString, StringComparison.Ordinal);
        Assert.Contains(SensitiveDataDestructuringPolicy.RedactedValue, propsString, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperPassword!99", rendered, StringComparison.Ordinal);

        // Text sanitizer checks across all token/key formats + stack trace stripping
        var rawText = "Error Bearer eyJhbGciOiJIUzI1NiJ9.abcdefghij.klmnop pg_test_key1.secretpart123 rzp_test_abc12345 SG.keypart12345.abc whsec_secret123 otpauth://totp/PG?secret=JBSWY3DPEHPK3PXP Server=db;Password=SqlPass!1; 4111-1111-1111-1111\nat MyNamespace.SecretMethod()";
        var sanitized = DiagnosticSanitizer.SanitizeText(rawText, 1000)!;

        Assert.DoesNotContain("abcdefghij", sanitized);
        Assert.DoesNotContain("secretpart123", sanitized);
        Assert.DoesNotContain("rzp_test_abc12345", sanitized);
        Assert.DoesNotContain("SG.keypart12345.abc", sanitized);
        Assert.DoesNotContain("whsec_secret123", sanitized);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", sanitized);
        Assert.DoesNotContain("SqlPass!1", sanitized);
        Assert.DoesNotContain("4111-1111-1111-1111", sanitized);
        Assert.DoesNotContain("MyNamespace.SecretMethod", sanitized);

        var safeQuery = DiagnosticSanitizer.SanitizeQueryString("?pageSize=25&token=abc123&apiKey=secret");
        Assert.Contains("pageSize=25", safeQuery);
        Assert.Contains("token=[REDACTED]", safeQuery);
        Assert.Contains("apiKey=[REDACTED]", safeQuery);
        Assert.DoesNotContain("abc123", safeQuery);
    }

    [Fact]
    public void ApiMetricsTracker_And_DatabaseDiagnosticsTracker_ShouldAggregateLowCardinalityMetrics()
    {
        var opts = Options.Create(new ObservabilityOptions
        {
            SlowRequestThresholdMs = 200,
            SlowQueryThresholdMs = 100
        });

        using var apiMetrics = new ApiMetricsTracker(opts);
        apiMetrics.RecordRequest("GET", "api/v{version:apiVersion}/payments", 200, 25.0, false);
        apiMetrics.RecordRequest("GET", "api/v{version:apiVersion}/payments", 200, 250.0, false);
        apiMetrics.RecordRequest("POST", "api/v{version:apiVersion}/payments", 500, 310.0, true);
        apiMetrics.RecordRequest("GET", "api/v{version:apiVersion}/unknown", 404, 15.0, false);

        // Enforce route cardinality cap (256 buckets max)
        for (var i = 0; i < 300; i++)
        {
            apiMetrics.RecordRequest("GET", $"api/route/{i}", 200, 5.0, false);
        }

        var snapshot = apiMetrics.GetSnapshot();
        Assert.Equal(304, snapshot.TotalRequests);
        Assert.Equal(1, snapshot.ErrorCount);
        Assert.Equal(2, snapshot.SlowRequestCount);
        Assert.Equal(302, snapshot.StatusDistribution.Status2xx);
        Assert.Equal(1, snapshot.StatusDistribution.Status4xx);
        Assert.Equal(1, snapshot.StatusDistribution.Status5xx);
        Assert.True(snapshot.MaxDurationMs >= 310.0);

        var dbTracker = new DatabaseDiagnosticsTracker();
        dbTracker.RecordCommand(12.5, succeeded: true, isSlow: false);
        dbTracker.RecordCommand(150.0, succeeded: true, isSlow: true);
        dbTracker.RecordCommand(40.0, succeeded: false, isSlow: false);

        var dbSnap = dbTracker.GetSnapshot();
        Assert.Equal(3, dbSnap.TotalQueriesRecorded);
        Assert.Equal(1, dbSnap.SlowQueriesCount);
        Assert.Equal(1, dbSnap.FailedQueriesCount);
        Assert.Equal(150.0, dbSnap.MaxQueryDurationMs);
    }

    [Fact]
    public void ApplicationLogStore_ShouldBoundEntries_Filter_AndPaginate()
    {
        var store = new ApplicationLogStore(Options.Create(new ObservabilityOptions
        {
            MaxBufferedLogEntries = 100,
            EnableFileLogging = false
        }));

        var baseTime = new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < 120; i++)
        {
            store.Add(new AdminApplicationLogEntryDto(
                $"log_{i}",
                baseTime.AddSeconds(i),
                i % 3 == 0 ? "Error" : i % 2 == 0 ? "Warning" : "Information",
                "PaymentGateway.API",
                "Testing",
                i % 5 == 0 ? "corr-target-77" : $"corr-other-{i}",
                "Controller",
                $"Log entry #{i}",
                i % 3 == 0 ? "InvalidOperationException: Safe error" : null));
        }

        // Bounded at 100 entries (log_0..log_19 evicted)
        var allFirstPage = store.Query(new AdminListApplicationLogsQuery(PageSize: 100));
        Assert.Equal(100, allFirstPage.Items.Count);
        Assert.False(allFirstPage.HasMore);

        // Filter by Level=Error + CorrelationId + pagination
        var page1 = store.Query(new AdminListApplicationLogsQuery(
            PageSize: 3,
            Level: "Error",
            CorrelationId: "corr-target-77"));
        Assert.Equal(3, page1.Items.Count);
        Assert.True(page1.HasMore);
        Assert.All(page1.Items, item =>
        {
            Assert.Equal("Error", item.Level);
            Assert.Equal("corr-target-77", item.CorrelationId);
        });

        var page2 = store.Query(new AdminListApplicationLogsQuery(
            PageSize: 3,
            Cursor: page1.NextCursor,
            Level: "Error",
            CorrelationId: "corr-target-77"));
        Assert.NotEmpty(page2.Items);
        Assert.Empty(page1.Items.Select(x => x.Id).Intersect(page2.Items.Select(x => x.Id)));

        var (errCount, warnCount) = store.CountRecentSeverities(baseTime);
        Assert.True(errCount > 0);
        Assert.True(warnCount > 0);
    }

    private sealed class CaptureSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
