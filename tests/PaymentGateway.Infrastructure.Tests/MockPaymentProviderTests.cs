using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Providers;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class MockPaymentProviderTests
{
    [Theory]
    [InlineData("Authorized", false, ProviderOutcomeKind.Authorized)]
    [InlineData("Authorized", true, ProviderOutcomeKind.Captured)]
    [InlineData("Captured", false, ProviderOutcomeKind.Captured)]
    [InlineData("RequiresAction", false, ProviderOutcomeKind.RequiresAction)]
    [InlineData("Pending", false, ProviderOutcomeKind.Pending)]
    [InlineData("Failed", false, ProviderOutcomeKind.Failed)]
    [InlineData("Timeout", false, ProviderOutcomeKind.Timeout)]
    [InlineData("Unknown", false, ProviderOutcomeKind.Unknown)]
    public async Task CreatePaymentAsync_ShouldReturnConfiguredOutcomeAndSimulatedFlag(
        string defaultOutcome,
        bool captureImmediately,
        ProviderOutcomeKind expectedOutcome)
    {
        var provider = CreateProvider(defaultOutcome);

        var result = await provider.CreatePaymentAsync(new ProviderCreatePaymentRequest(
            "pay_test_1234567890",
            1500,
            "USD",
            "pay_test_1234567890:create:1",
            "ORDER-1",
            "Sample order",
            "https://merchant.example.com/return",
            captureImmediately,
            null));

        Assert.Equal(expectedOutcome, result.Outcome);
        Assert.True(result.IsSimulated);

        if (expectedOutcome == ProviderOutcomeKind.RequiresAction)
        {
            Assert.False(string.IsNullOrWhiteSpace(result.NextActionUrl));
        }
    }

    [Fact]
    public async Task CaptureAndCancel_ShouldMapConfiguredOutcomes()
    {
        var provider = CreateProvider("Authorized");

        var capture = await provider.CapturePaymentAsync(new ProviderCapturePaymentRequest(
            "pay_1",
            "mock_pay_1",
            1200,
            "USD",
            "pay_1:capture:2"));
        Assert.Equal(ProviderOutcomeKind.Captured, capture.Outcome);
        Assert.Equal(1200, capture.CapturedMinorUnits);

        var cancel = await provider.CancelPaymentAsync(new ProviderCancelPaymentRequest(
            "pay_1",
            "mock_pay_1",
            "pay_1:cancel:3",
            "Customer cancelled"));
        Assert.Equal("mock_cancelled", cancel.ProviderStatus);
    }

    private static MockPaymentProvider CreateProvider(string defaultOutcome)
    {
        var monitor = new TestOptionsMonitor<MockProviderOptions>(new MockProviderOptions
        {
            DefaultOutcome = defaultOutcome,
            SimulatedLatencyMs = 0,
            SupportsPartialCapture = true,
            HostedActionBaseUrl = "https://sandbox-checkout.local/mock-action"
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
