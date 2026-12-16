using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Providers;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class MockRefundProviderTests
{
    [Theory]
    [InlineData("Succeeded", ProviderRefundOutcomeKind.Succeeded)]
    [InlineData("Pending", ProviderRefundOutcomeKind.Pending)]
    [InlineData("Processing", ProviderRefundOutcomeKind.Processing)]
    [InlineData("Failed", ProviderRefundOutcomeKind.Failed)]
    [InlineData("Timeout", ProviderRefundOutcomeKind.Timeout)]
    [InlineData("Unknown", ProviderRefundOutcomeKind.Unknown)]
    public async Task CreateRefundAsync_ShouldReturnConfiguredOutcomeAndSimulatedFlag(
        string defaultRefundOutcome,
        ProviderRefundOutcomeKind expectedOutcome)
    {
        var provider = CreateProvider(defaultRefundOutcome);

        var result = await provider.CreateRefundAsync(new ProviderCreateRefundRequest(
            "ref_test_1234567890",
            "pay_test_1234567890",
            "mock_pay_123",
            1000,
            "USD",
            "ref_test_1234567890:refund:1",
            "Return",
            "REF-1",
            null));

        Assert.Equal(expectedOutcome, result.Outcome);
        Assert.True(result.IsSimulated);

        var statusResult = await provider.GetRefundStatusAsync(new ProviderRefundStatusRequest(
            "ref_test_1234567890",
            result.ProviderReference,
            "ref_test_1234567890:refund:1"));
        Assert.Equal(expectedOutcome, statusResult.Outcome);
        Assert.True(statusResult.IsSimulated);
    }

    private static MockPaymentProvider CreateProvider(string defaultRefundOutcome)
    {
        var monitor = new TestOptionsMonitor<MockProviderOptions>(new MockProviderOptions
        {
            DefaultRefundOutcome = defaultRefundOutcome,
            SimulatedLatencyMs = 0,
            SupportsPartialCapture = true,
            SupportsMultiplePartialRefunds = true
        });

        return new MockPaymentProvider(monitor);
    }

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
