using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using PaymentGateway.Application.DTOs;
using PaymentGateway.Application.Exceptions;
using PaymentGateway.Application.Features.Merchants;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Domain.Exceptions;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Security;

public sealed class ApiCredentialService : IApiCredentialService
{
    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IApiKeyGenerator _keyGenerator;
    private readonly IApiKeyHasher _keyHasher;
    private readonly IClock _clock;
    private readonly ICorrelationContext _correlationContext;
    private readonly IHostEnvironment _environment;
    private readonly IValidator<CreateApiCredentialRequest> _createValidator;
    private readonly IValidator<RotateApiCredentialRequest> _rotateValidator;

    public ApiCredentialService(
        PaymentGatewayDbContext dbContext,
        IApiKeyGenerator keyGenerator,
        IApiKeyHasher keyHasher,
        IClock clock,
        ICorrelationContext correlationContext,
        IHostEnvironment environment,
        IValidator<CreateApiCredentialRequest> createValidator,
        IValidator<RotateApiCredentialRequest> rotateValidator)
    {
        _dbContext = dbContext;
        _keyGenerator = keyGenerator;
        _keyHasher = keyHasher;
        _clock = clock;
        _correlationContext = correlationContext;
        _environment = environment;
        _createValidator = createValidator;
        _rotateValidator = rotateValidator;
    }

    public async Task<CreatedApiCredentialDto> GenerateAsync(
        string merchantPublicId,
        CreateApiCredentialRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await _createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var merchant = await _dbContext.Merchants
            .FirstOrDefaultAsync(m => m.PublicId == merchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{merchantPublicId}' was not found.");

        var now = _clock.UtcNow;
        var isLive = ResolveIsLive(request.Environment, _environment.IsProduction());
        var generated = _keyGenerator.Generate(isLive);
        var keyHash = _keyHasher.HashSecret(generated.SecretPart);
        var serializedScopes = GatewayScopes.Serialize(request.Scopes);

        var credential = merchant.IssueCredential(
            request.Name,
            generated.KeyPrefix,
            keyHash,
            serializedScopes,
            now,
            request.ExpiresAtUtc);

        _dbContext.ApiCredentials.Add(credential);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "credential.created",
            resourceType: "ApiCredential",
            resourceId: credential.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchant.Id,
            correlationId: _correlationContext.CorrelationId,
            details: $"KeyPrefix={credential.KeyPrefix};Environment={(isLive ? "Live" : "Test")};Scopes={credential.Scopes}"));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreatedApiCredentialDto(
            ToDto(credential, merchant.PublicId, now),
            generated.PlaintextApiKey);
    }

    public async Task<IReadOnlyCollection<ApiCredentialDto>> ListByMerchantAsync(
        string merchantPublicId,
        CancellationToken cancellationToken = default)
    {
        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.PublicId == merchantPublicId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", $"Merchant '{merchantPublicId}' was not found.");

        var now = _clock.UtcNow;
        var credentials = await _dbContext.ApiCredentials
            .AsNoTracking()
            .Where(c => c.MerchantId == merchant.Id)
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        return credentials.Select(c => ToDto(c, merchant.PublicId, now)).ToArray();
    }

    public async Task<ApiCredentialDto> RevokeAsync(
        string credentialPublicId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var credential = await _dbContext.ApiCredentials
            .FirstOrDefaultAsync(c => c.PublicId == credentialPublicId, cancellationToken)
            ?? throw new NotFoundException("credential_not_found", $"Credential '{credentialPublicId}' was not found.");

        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstAsync(m => m.Id == credential.MerchantId, cancellationToken);

        var now = _clock.UtcNow;
        credential.Revoke(now);

        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "credential.revoked",
            resourceType: "ApiCredential",
            resourceId: credential.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: credential.MerchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"KeyPrefix={credential.KeyPrefix}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
        return ToDto(credential, merchant.PublicId, now);
    }

    public async Task<CreatedApiCredentialDto> RotateAsync(
        string credentialPublicId,
        RotateApiCredentialRequest request,
        string actor,
        CancellationToken cancellationToken = default)
    {
        await _rotateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var oldCredential = await _dbContext.ApiCredentials
            .FirstOrDefaultAsync(c => c.PublicId == credentialPublicId, cancellationToken)
            ?? throw new NotFoundException("credential_not_found", $"Credential '{credentialPublicId}' was not found.");

        var merchant = await _dbContext.Merchants
            .FirstOrDefaultAsync(m => m.Id == oldCredential.MerchantId, cancellationToken)
            ?? throw new NotFoundException("merchant_not_found", "Owning merchant was not found.");

        if (merchant.Status != MerchantStatus.Active)
        {
            throw new DomainException("merchant_not_active", "Cannot rotate credentials for an inactive merchant.");
        }

        var now = _clock.UtcNow;
        oldCredential.Revoke(now);

        var defaultIsLive = oldCredential.KeyPrefix.StartsWith("pg_live_", StringComparison.Ordinal);
        var isLive = ResolveIsLive(request.Environment, defaultIsLive);
        var generated = _keyGenerator.Generate(isLive);
        var newHash = _keyHasher.HashSecret(generated.SecretPart);
        var newName = string.IsNullOrWhiteSpace(request.Name) ? oldCredential.Name : request.Name.Trim();
        var newScopes = request.Scopes is not null
            ? GatewayScopes.Serialize(request.Scopes)
            : oldCredential.Scopes;
        var newExpiry = request.ExpiresAtUtc ?? oldCredential.ExpiresAtUtc;
        if (newExpiry.HasValue && newExpiry.Value <= now)
        {
            newExpiry = null;
        }

        var newCredential = merchant.IssueCredential(
            newName,
            generated.KeyPrefix,
            newHash,
            newScopes,
            now,
            newExpiry);

        _dbContext.ApiCredentials.Add(newCredential);
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: actor,
            action: "credential.rotated",
            resourceType: "ApiCredential",
            resourceId: newCredential.PublicId,
            outcome: "success",
            utcNow: now,
            merchantId: merchant.Id,
            correlationId: _correlationContext.CorrelationId,
            details: $"OldCredential={oldCredential.PublicId};NewKeyPrefix={newCredential.KeyPrefix};Environment={(isLive ? "Live" : "Test")}"));

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new CreatedApiCredentialDto(
            ToDto(newCredential, merchant.PublicId, now),
            generated.PlaintextApiKey);
    }

    public async Task<AuthenticatedMerchantResult> AuthenticateAsync(
        string rawApiKey,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;

        if (!_keyGenerator.TryParse(rawApiKey, out var keyPrefix, out var secretPart))
        {
            await RecordAuthFailureAsync(null, "unknown", "malformed_api_key", now, cancellationToken);
            return AuthenticatedMerchantResult.Fail("Invalid API key format.");
        }

        var credential = await _dbContext.ApiCredentials
            .FirstOrDefaultAsync(c => c.KeyPrefix == keyPrefix, cancellationToken);

        if (credential is null || !_keyHasher.VerifySecret(secretPart, credential.KeyHash))
        {
            await RecordAuthFailureAsync(
                credential?.MerchantId,
                keyPrefix,
                "invalid_api_key",
                now,
                cancellationToken);
            return AuthenticatedMerchantResult.Fail("Invalid API key.");
        }

        if (credential.RevokedAtUtc is not null)
        {
            await RecordAuthFailureAsync(
                credential.MerchantId,
                keyPrefix,
                "credential_revoked",
                now,
                cancellationToken);
            return AuthenticatedMerchantResult.Fail("API credential has been revoked.");
        }

        if (credential.ExpiresAtUtc.HasValue && credential.ExpiresAtUtc.Value <= now)
        {
            await RecordAuthFailureAsync(
                credential.MerchantId,
                keyPrefix,
                "credential_expired",
                now,
                cancellationToken);
            return AuthenticatedMerchantResult.Fail("API credential has expired.");
        }

        var merchant = await _dbContext.Merchants
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == credential.MerchantId, cancellationToken);

        if (merchant is null || merchant.Status != MerchantStatus.Active)
        {
            await RecordAuthFailureAsync(
                credential.MerchantId,
                keyPrefix,
                "merchant_inactive",
                now,
                cancellationToken);
            return AuthenticatedMerchantResult.Fail("Merchant account is not active.");
        }

        if (!credential.LastUsedAtUtc.HasValue || (now - credential.LastUsedAtUtc.Value) > TimeSpan.FromMinutes(1))
        {
            credential.MarkUsed(now);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        var scopes = GatewayScopes.Parse(credential.Scopes);
        return AuthenticatedMerchantResult.Success(
            merchant.Id,
            merchant.PublicId,
            credential.PublicId,
            scopes);
    }

    private async Task RecordAuthFailureAsync(
        Guid? merchantId,
        string keyPrefix,
        string reason,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        _dbContext.AuditEntries.Add(AuditEntry.Record(
            actor: $"api_key:{keyPrefix}",
            action: "merchant.authentication_failed",
            resourceType: "ApiCredential",
            resourceId: keyPrefix,
            outcome: "failure",
            utcNow: utcNow,
            merchantId: merchantId,
            correlationId: _correlationContext.CorrelationId,
            details: $"Reason={reason}"));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static bool ResolveIsLive(string? requestedEnvironment, bool defaultIsLive)
    {
        if (string.IsNullOrWhiteSpace(requestedEnvironment))
        {
            return defaultIsLive;
        }

        return requestedEnvironment.Trim().Equals("live", StringComparison.OrdinalIgnoreCase);
    }

    private static ApiCredentialDto ToDto(ApiCredential credential, string merchantPublicId, DateTimeOffset utcNow) =>
        new(
            credential.PublicId,
            merchantPublicId,
            credential.Name,
            credential.KeyPrefix,
            GatewayScopes.Parse(credential.Scopes),
            credential.IsActive(utcNow),
            credential.CreatedAtUtc,
            credential.ExpiresAtUtc,
            credential.RevokedAtUtc,
            credential.LastUsedAtUtc);
}
