using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.API.IntegrationTests;

public sealed class HealthAndFoundationIntegrationTests : IClassFixture<GatewayWebApplicationFactory>
{
    private readonly GatewayWebApplicationFactory _factory;

    public HealthAndFoundationIntegrationTests(GatewayWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthLive_ShouldReturnOkAndEchoCorrelationId()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-Id", "corr-test-12345");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("X-Correlation-Id", out var values));
        Assert.Equal("corr-test-12345", values.Single());

        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Healthy", payload.GetProperty("status").GetString());
    }

    [Fact]
    public async Task SystemInfo_ShouldReturnPhase1Metadata()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/system/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PaymentGateway.API", payload.GetProperty("service").GetString());
        Assert.Equal("Phase 1 - Foundation", payload.GetProperty("phase").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task SwaggerDocument_ShouldBeExposedInDevelopment()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var swaggerJson = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/v1/system/info", swaggerJson, StringComparison.Ordinal);
        Assert.Contains("Payment Gateway API", swaggerJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CorsHeaders_ShouldAllowConfiguredFrontendOrigin()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("Origin", "http://localhost:5173");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Access-Control-Allow-Origin", out var origins));
        Assert.Equal("http://localhost:5173", origins.Single());
    }

    [Fact]
    public async Task HealthReady_WhenSqlServerUnreachable_ShouldReturnServiceUnavailable()
    {
        using var unreachableFactory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<PaymentGatewayDbContext>>();
                services.AddDbContext<PaymentGatewayDbContext>(options =>
                    options.UseSqlServer(
                        "Server=127.0.0.1,14339;Database=NonExistentDb;User Id=sa;Password=InvalidPlaceholder;Encrypt=False;Connect Timeout=1;"));
            });
        });

        using var client = unreachableFactory.CreateClient();

        using var response = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Unhealthy", payload.GetProperty("status").GetString());
    }
}
