using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Persistence.Context;
using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class InfrastructureFoundationTests
{
    [Fact]
    public void SensitiveDataDestructuringPolicy_ShouldRedactSecretProperties()
    {
        var policy = new SensitiveDataDestructuringPolicy();
        var factory = new TestPropertyValueFactory();
        var payload = new
        {
            MerchantId = "mrc_123",
            ApiKey = "secret-key-value",
            Cvv = "999",
            Status = "Active"
        };

        var handled = policy.TryDestructure(payload, factory, out var result);

        Assert.True(handled);
        var structure = Assert.IsType<StructureValue>(result);
        var map = structure.Properties.ToDictionary(p => p.Name, p => ((ScalarValue)p.Value).Value?.ToString());

        Assert.Equal("mrc_123", map["MerchantId"]);
        Assert.Equal("Active", map["Status"]);
        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, map["ApiKey"]);
        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, map["Cvv"]);
    }

    [Fact]
    public void RedactConnectionStringSecrets_ShouldMaskPasswordField()
    {
        const string input = "Server=localhost;Database=PaymentGatewayDb;User Id=sa;Password=MySuperSecret;Encrypt=True;";

        var redacted = SensitiveDataDestructuringPolicy.RedactConnectionStringSecrets(input);

        Assert.DoesNotContain("MySuperSecret", redacted, StringComparison.Ordinal);
        Assert.Contains($"Password={SensitiveDataDestructuringPolicy.RedactedValue}", redacted, StringComparison.Ordinal);
        Assert.Contains("Server=localhost", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void AddInfrastructure_WithoutConnectionString_ShouldThrowInvalidOperationException()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();

        Assert.Throws<InvalidOperationException>(() => services.AddInfrastructure(config));
    }

    [Fact]
    public void AddInfrastructure_WithConnectionString_ShouldRegisterCorePortsAndDbContext()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Payments"] = "Server=localhost;Database=PaymentGatewayDb_Test;Integrated Security=True;TrustServerCertificate=True;"
            })
            .Build();

        services.AddInfrastructure(config);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<IClock>());
        Assert.NotNull(scope.ServiceProvider.GetService<ICorrelationContext>());
        Assert.NotNull(scope.ServiceProvider.GetService<IUnitOfWork>());
        Assert.NotNull(scope.ServiceProvider.GetService<PaymentGatewayDbContext>());
    }

    private sealed class TestPropertyValueFactory : ILogEventPropertyValueFactory
    {
        public LogEventPropertyValue CreatePropertyValue(object? value, bool destructureObjects = false) =>
            new ScalarValue(value);
    }
}
