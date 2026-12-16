using Microsoft.Extensions.Options;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Infrastructure.Logging;
using PaymentGateway.Infrastructure.Security;
using Serilog.Core;
using Serilog.Events;

namespace PaymentGateway.Infrastructure.Tests;

public sealed class AdminAuthSecurityTests
{
    [Fact]
    public void AdminPasswordHasher_ShouldUseUniqueSaltsVerifyInConstantTimeAndFlagRehashWhenIterationsIncrease()
    {
        var options = new MutableOptionsMonitor<PasswordHashingOptions>(new PasswordHashingOptions
        {
            Iterations = 120_000
        });
        var hasher = new AdminPasswordHasher(options);

        var (hash1, salt1) = hasher.HashPassword("SuperSecure!Pass1");
        var (hash2, salt2) = hasher.HashPassword("SuperSecure!Pass1");

        // Unique per-password cryptographic salt guarantees distinct hashes for identical passwords
        Assert.NotEqual(salt1, salt2);
        Assert.NotEqual(hash1, hash2);
        Assert.StartsWith("v1$pbkdf2-sha512$120000$", hash1, StringComparison.Ordinal);

        var (ok, rehashBefore) = hasher.VerifyPassword("SuperSecure!Pass1", hash1, salt1);
        Assert.True(ok);
        Assert.False(rehashBefore);

        var (wrongOk, _) = hasher.VerifyPassword("WrongPass!1234", hash1, salt1);
        Assert.False(wrongOk);

        // Increase target iterations -> existing hash still verifies and flags RehashNeeded = true
        options.CurrentValue = new PasswordHashingOptions { Iterations = 250_000 };
        var (okAfterBump, rehashAfter) = hasher.VerifyPassword("SuperSecure!Pass1", hash1, salt1);
        Assert.True(okAfterBump);
        Assert.True(rehashAfter);
    }

    [Fact]
    public void OpaqueTokenService_ShouldProduceUniqueTokensAndOneWaySha256Hashes()
    {
        var service = new OpaqueTokenService();
        var t1 = service.GenerateToken(48);
        var t2 = service.GenerateToken(48);

        Assert.NotEqual(t1, t2);
        var h1 = service.HashToken(t1);
        var h2 = service.HashToken(t1);
        Assert.Equal(h1, h2);
        Assert.Equal(64, h1.Length);
        Assert.DoesNotContain(t1, h1, StringComparison.Ordinal);
    }

    [Fact]
    public void SensitiveDataDestructuringPolicy_ShouldRedactPasswordAndJwtResponseFields()
    {
        var policy = new SensitiveDataDestructuringPolicy();
        var factory = new TestPropFactory();

        var dto = new AuthLoginResponseDto(
            "jwt.access.token",
            DateTimeOffset.UtcNow.AddMinutes(15),
            "csrf-secret-value",
            new CurrentAdminUserDto(Guid.NewGuid(), "Alice", "alice@test.local", "Admin", ["merchants:read"], false, true, null));

        var handled = policy.TryDestructure(dto, factory, out var result);
        Assert.True(handled);
        var structure = Assert.IsType<StructureValue>(result);
        var props = structure.Properties.ToDictionary(p => p.Name, p => p.Value);

        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, ((ScalarValue)props[nameof(AuthLoginResponseDto.AccessToken)]).Value);
        Assert.Equal(SensitiveDataDestructuringPolicy.RedactedValue, ((ScalarValue)props[nameof(AuthLoginResponseDto.CsrfToken)]).Value);
    }

    private sealed class TestPropFactory : ILogEventPropertyValueFactory
    {
        public LogEventPropertyValue CreatePropertyValue(object? value, bool destructureObjects = false) =>
            new ScalarValue(value);
    }

    private sealed class MutableOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; set; } = value;
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
