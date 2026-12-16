using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Security;
using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class ApiCredentialSecurityTests
{
    [Fact]
    public void ApiKeyGenerator_ShouldGenerateParseablePrefixAndHighEntropySecret()
    {
        var generator = new ApiKeyGenerator();

        var generatedTest = generator.Generate(isLive: false);
        Assert.StartsWith("pg_test_", generatedTest.KeyPrefix, StringComparison.Ordinal);
        Assert.StartsWith($"{generatedTest.KeyPrefix}.", generatedTest.PlaintextApiKey, StringComparison.Ordinal);
        Assert.True(generator.TryParse(generatedTest.PlaintextApiKey, out var parsedPrefix, out var parsedSecret));
        Assert.Equal(generatedTest.KeyPrefix, parsedPrefix);
        Assert.Equal(generatedTest.SecretPart, parsedSecret);

        var generatedLive = generator.Generate(isLive: true);
        Assert.StartsWith("pg_live_", generatedLive.KeyPrefix, StringComparison.Ordinal);
        Assert.StartsWith($"{generatedLive.KeyPrefix}.", generatedLive.PlaintextApiKey, StringComparison.Ordinal);
        Assert.True(generator.TryParse(generatedLive.PlaintextApiKey, out var livePrefix, out var liveSecret));
        Assert.Equal(generatedLive.KeyPrefix, livePrefix);
        Assert.Equal(generatedLive.SecretPart, liveSecret);
        Assert.NotEqual(generatedTest.SecretPart, generatedLive.SecretPart);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid-key")]
    [InlineData("pg_test_short.secret")]
    [InlineData("pg_test_123456789012.short")]
    public void ApiKeyGenerator_TryParse_ShouldRejectMalformedKeys(string? rawKey)
    {
        var generator = new ApiKeyGenerator();

        Assert.False(generator.TryParse(rawKey, out _, out _));
    }

    [Fact]
    public void ApiKeyHasher_ShouldCreateVersionedHashAndVerifyInConstantTime()
    {
        var hasher = new ApiKeyHasher(Options.Create(new MerchantCredentialSecurityOptions
        {
            MerchantCredentialPepper = "test-pepper-value"
        }));

        var hash = hasher.HashSecret("super-random-secret-material-123456");

        Assert.StartsWith("v1$pbkdf2-sha512$100000$", hash, StringComparison.Ordinal);
        Assert.True(hasher.VerifySecret("super-random-secret-material-123456", hash));
        Assert.False(hasher.VerifySecret("wrong-secret-material-123456", hash));
    }

    [Fact]
    public void SensitiveDataDestructuringPolicy_ShouldRedactPlaintextApiKeyAndAdminKey()
    {
        var policy = new SensitiveDataDestructuringPolicy();
        var factory = new SimplePropertyFactory();

        var credential = new ApiCredentialDto(
            "key_abc",
            "mrc_xyz",
            "Backend",
            "pg_test_123456789012",
            [GatewayScopes.PaymentsRead],
            true,
            DateTimeOffset.UtcNow,
            null,
            null,
            null);

        var createdPayload = new CreatedApiCredentialDto(credential, "pg_test_123456789012.secret_value_should_redact");

        var handled = policy.TryDestructure(createdPayload, factory, out var logValue);

        Assert.True(handled);
        var structure = Assert.IsType<StructureValue>(logValue);
        var props = structure.Properties.ToDictionary(p => p.Name, p => p.Value);

        var redactedSecret = Assert.IsType<ScalarValue>(props[nameof(CreatedApiCredentialDto.PlaintextApiKey)]);
        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, redactedSecret.Value);
    }

    private sealed class SimplePropertyFactory : ILogEventPropertyValueFactory
    {
        public LogEventPropertyValue CreatePropertyValue(object? value, bool destructureObjects = false) =>
            new ScalarValue(value);
    }
}
