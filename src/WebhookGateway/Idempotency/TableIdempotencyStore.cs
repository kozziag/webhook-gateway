using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Data.Tables;
using Azure.Identity;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;
using WebhookGateway.Time;

namespace WebhookGateway.Idempotency;

public sealed class TableIdempotencyStore : IIdempotencyStore
{
    private readonly TableClient _table;
    private readonly IClock _clock;
    private readonly ILogger<TableIdempotencyStore> _logger;
    private bool _ensured;

    public TableIdempotencyStore(
        IOptions<IdempotencyOptions> options,
        IClock clock,
        ILogger<TableIdempotencyStore> logger)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.TableName))
        {
            throw new InvalidOperationException("Idempotency table name is not configured.");
        }

        if (!string.IsNullOrWhiteSpace(settings.ConnectionString))
        {
            _table = new TableClient(settings.ConnectionString, settings.TableName);
        }
        else if (!string.IsNullOrWhiteSpace(settings.TableEndpoint))
        {
            _table = new TableClient(new Uri(settings.TableEndpoint.TrimEnd('/')), settings.TableName, new DefaultAzureCredential());
        }
        else
        {
            throw new InvalidOperationException("Idempotency storage is not configured.");
        }

        _clock = clock;
        _logger = logger;
    }

    public async Task<IdempotencyClaimOutcome> TryClaimAsync(
        string source,
        string idempotencyKey,
        string correlationId,
        TimeSpan inFlightWindow,
        CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.UtcNow;
        var rowKey = HashKey(idempotencyKey);
        var entity = new TableEntity(source, rowKey)
        {
            ["Status"] = IdempotencyStatus.Processing,
            ["ClaimedAt"] = now,
            ["IdempotencyKey"] = idempotencyKey,
            ["CorrelationId"] = correlationId
        };

        try
        {
            await _table.AddEntityAsync(entity, cancellationToken).ConfigureAwait(false);
            return IdempotencyClaimOutcome.Claimed;
        }
        catch (RequestFailedException ex) when (ex.Status == 409)
        {
            var existing = await _table.GetEntityAsync<TableEntity>(source, rowKey, cancellationToken: cancellationToken).ConfigureAwait(false);
            var status = existing.Value.GetString("Status");
            var claimedAt = existing.Value.GetDateTimeOffset("ClaimedAt") ?? now;
            var decision = IdempotencyEvaluator.Evaluate(status, claimedAt, now, inFlightWindow);
            if (decision != IdempotencyClaimOutcome.Claimed)
            {
                return decision;
            }

            existing.Value["Status"] = IdempotencyStatus.Processing;
            existing.Value["ClaimedAt"] = now;
            existing.Value["CorrelationId"] = correlationId;
            try
            {
                await _table.UpdateEntityAsync(existing.Value, existing.Value.ETag, TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
                return IdempotencyClaimOutcome.Claimed;
            }
            catch (RequestFailedException updateEx) when (updateEx.Status == 412)
            {
                return IdempotencyClaimOutcome.InProgress;
            }
        }
    }

    public async Task CompleteAsync(
        string source,
        string idempotencyKey,
        string status,
        CancellationToken cancellationToken)
    {
        await EnsureTableAsync(cancellationToken).ConfigureAwait(false);
        var rowKey = HashKey(idempotencyKey);
        try
        {
            var existing = await _table.GetEntityAsync<TableEntity>(source, rowKey, cancellationToken: cancellationToken).ConfigureAwait(false);
            existing.Value["Status"] = status;
            await _table.UpdateEntityAsync(existing.Value, existing.Value.ETag, TableUpdateMode.Replace, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Idempotency completion update failed. ExceptionType={ExceptionType} Status={Status}", ex.GetType().Name, status);
        }
    }

    public static string HashKey(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task EnsureTableAsync(CancellationToken cancellationToken)
    {
        if (_ensured)
        {
            return;
        }

        await _table.CreateIfNotExistsAsync(cancellationToken).ConfigureAwait(false);
        _ensured = true;
    }
}
