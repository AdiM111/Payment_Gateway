using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentGateway.Application.Interfaces;
using PaymentGateway.Domain.Entities;
using PaymentGateway.Domain.Enums;
using PaymentGateway.Infrastructure.Persistence.Context;

namespace PaymentGateway.Infrastructure.Persistence;

public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    public int RetentionHours { get; set; } = 24;
}

/// <summary>
/// Provides atomic database-backed request deduplication scoped to merchant and operation.
/// </summary>
public sealed class IdempotencyService : IIdempotencyService
{
    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly PaymentGatewayDbContext _dbContext;
    private readonly IClock _clock;
    private readonly IOptionsMonitor<IdempotencyOptions> _options;

    public IdempotencyService(
        PaymentGatewayDbContext dbContext,
        IClock clock,
        IOptionsMonitor<IdempotencyOptions> options)
    {
        _dbContext = dbContext;
        _clock = clock;
        _options = options;
    }

    public string ComputeScopedKeyHash(Guid merchantId, string operation, string rawIdempotencyKey)
    {
        var input = $"{merchantId:N}:{operation.Trim()}:{rawIdempotencyKey.Trim()}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    public string ComputeRequestHash(string operation, object canonicalPayload)
    {
        var json = JsonSerializer.Serialize(canonicalPayload, CanonicalJsonOptions);
        var input = $"{operation.Trim()}:{json}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    public async Task<IdempotencyClaimResult> ClaimAsync(
        Guid merchantId,
        string operation,
        string rawIdempotencyKey,
        string requestHash,
        CancellationToken cancellationToken = default)
    {
        var now = _clock.UtcNow;
        var retentionHours = Math.Clamp(_options.CurrentValue.RetentionHours, 1, 24 * 30);
        var keyHash = ComputeScopedKeyHash(merchantId, operation, rawIdempotencyKey);

        var record = IdempotencyRecord.Create(
            merchantId,
            operation,
            keyHash,
            requestHash,
            now,
            now.AddHours(retentionHours));

        _dbContext.IdempotencyRecords.Add(record);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return new IdempotencyClaimResult(
                IdempotencyClaimOutcome.Claimed,
                record.Id,
                null,
                null,
                null);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            _dbContext.Entry(record).State = EntityState.Detached;

            var existing = await _dbContext.IdempotencyRecords
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    r => r.MerchantId == merchantId && r.KeyHash == keyHash,
                    cancellationToken);

            if (existing is null)
            {
                throw;
            }

            if (!existing.MatchesRequestHash(requestHash))
            {
                return new IdempotencyClaimResult(
                    IdempotencyClaimOutcome.PayloadMismatch,
                    existing.Id,
                    409,
                    null,
                    existing.ResponseResourceId);
            }

            return existing.Status switch
            {
                IdempotencyStatus.Completed => new IdempotencyClaimResult(
                    IdempotencyClaimOutcome.ReplayCompleted,
                    existing.Id,
                    existing.ResponseStatusCode,
                    existing.ResponseBody,
                    existing.ResponseResourceId),

                IdempotencyStatus.InProgress => new IdempotencyClaimResult(
                    IdempotencyClaimOutcome.InProgress,
                    existing.Id,
                    409,
                    null,
                    existing.ResponseResourceId),

                IdempotencyStatus.Failed => new IdempotencyClaimResult(
                    IdempotencyClaimOutcome.FailedPreviously,
                    existing.Id,
                    existing.ResponseStatusCode,
                    existing.ResponseBody,
                    existing.ResponseResourceId),

                _ => new IdempotencyClaimResult(
                    IdempotencyClaimOutcome.InProgress,
                    existing.Id,
                    409,
                    null,
                    existing.ResponseResourceId)
            };
        }
    }

    public async Task CompleteAsync(
        Guid recordId,
        int statusCode,
        string? resourceId,
        string responseBody,
        CancellationToken cancellationToken = default)
    {
        await StageCompletionAsync(recordId, statusCode, resourceId, responseBody, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task StageCompletionAsync(
        Guid recordId,
        int statusCode,
        string? resourceId,
        string responseBody,
        CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.IdempotencyRecords
            .FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);

        record?.MarkCompleted(statusCode, resourceId, responseBody, _clock.UtcNow);
    }

    public async Task FailAsync(
        Guid recordId,
        int statusCode,
        string responseBody,
        CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.IdempotencyRecords
            .FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);

        if (record is null)
        {
            return;
        }

        record.MarkFailed(statusCode, responseBody, _clock.UtcNow);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> PruneExpiredAsync(
        int batchSize = 500,
        CancellationToken cancellationToken = default)
    {
        var boundedBatch = Math.Clamp(batchSize, 1, 2000);
        var now = _clock.UtcNow;

        return await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE TOP ({boundedBatch}) FROM IdempotencyRecords WHERE ExpiresAtUtc < {now}",
            cancellationToken);
    }

    internal static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627))
            {
                return true;
            }
        }

        return false;
    }
}
