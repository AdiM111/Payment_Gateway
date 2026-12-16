namespace PaymentGateway.Infrastructure.Providers;

public sealed class MockProviderOptions
{
    public const string SectionName = "Providers:Mock";

    public string DefaultOutcome { get; set; } = "Authorized";

    public string DefaultRefundOutcome { get; set; } = "Succeeded";

    public int SimulatedLatencyMs { get; set; }

    public bool SupportsPartialCapture { get; set; } = true;

    public bool SupportsMultiplePartialRefunds { get; set; } = true;

    public string HostedActionBaseUrl { get; set; } = "https://sandbox-checkout.local/mock-action";
}
