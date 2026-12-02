using System.Collections.Concurrent;
using Azure;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;
using WebhookGateway.Security;

namespace WebhookGateway.Setup;

public sealed class KeyVaultSetupSecretStore : ISetupSecretStore
{
    private readonly KeyVaultOptions _options;
    private readonly ISecretProvider _secrets;
    private readonly ILogger<KeyVaultSetupSecretStore> _logger;
    private SecretClient? _client;

    public KeyVaultSetupSecretStore(
        IOptions<KeyVaultOptions> options,
        ISecretProvider secrets,
        ILogger<KeyVaultSetupSecretStore> logger)
    {
        _options = options.Value;
        _secrets = secrets;
        _logger = logger;
    }

    public async Task<SecretInspection> InspectAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var value = await ReadAsync(name, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(value))
            {
                return new SecretInspection(true, false, 0);
            }

            return new SecretInspection(true, true, value.Length);
        }
        catch (SecretStoreUnavailableException)
        {
            return new SecretInspection(false, false, 0);
        }
    }

    public async Task<string?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var response = await Client().GetSecretAsync(name, cancellationToken: cancellationToken).ConfigureAwait(false);
            var value = response.Value.Value;
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not SecretStoreUnavailableException)
        {
            _logger.LogWarning("Key Vault read failed. SecretName={SecretName} ExceptionType={ExceptionType}", name, ex.GetType().Name);
            throw new SecretStoreUnavailableException();
        }
    }

    public async Task SetAsync(string name, string value, CancellationToken cancellationToken)
    {
        try
        {
            await Client().SetSecretAsync(name, value, cancellationToken).ConfigureAwait(false);
            _secrets.Invalidate(name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Key Vault write failed. SecretName={SecretName} ExceptionType={ExceptionType}", name, ex.GetType().Name);
            throw new SecretStoreUnavailableException();
        }
    }

    private SecretClient Client()
    {
        if (_client is not null)
        {
            return _client;
        }

        if (string.IsNullOrWhiteSpace(_options.KeyVaultUri))
        {
            throw new SecretStoreUnavailableException();
        }

        _client = new SecretClient(new Uri(_options.KeyVaultUri), new DefaultAzureCredential());
        return _client;
    }
}

public sealed class MemorySetupSecretStore : ISetupSecretStore
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly ISecretProvider _secrets;

    public MemorySetupSecretStore(ISecretProvider secrets)
    {
        _secrets = secrets;
    }

    public Task<SecretInspection> InspectAsync(string name, CancellationToken cancellationToken)
    {
        if (!_values.TryGetValue(name, out var value) || value.Length == 0)
        {
            return Task.FromResult(new SecretInspection(true, false, 0));
        }

        return Task.FromResult(new SecretInspection(true, true, value.Length));
    }

    public Task<string?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        return Task.FromResult(_values.TryGetValue(name, out var value) && value.Length > 0 ? value : null);
    }

    public Task SetAsync(string name, string value, CancellationToken cancellationToken)
    {
        _values[name] = value;
        _secrets.Invalidate(name);
        return Task.CompletedTask;
    }
}

public sealed class SecretStoreUnavailableException : Exception;

public sealed class IdempotencyTableProbe
{
    private readonly TableClient? _table;
    private readonly ILogger<IdempotencyTableProbe> _logger;

    public IdempotencyTableProbe(IOptions<IdempotencyOptions> options, ILogger<IdempotencyTableProbe> logger)
    {
        _logger = logger;
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.TableName))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(settings.ConnectionString))
        {
            _table = new TableClient(settings.ConnectionString, settings.TableName);
        }
        else if (!string.IsNullOrWhiteSpace(settings.TableEndpoint))
        {
            _table = new TableClient(new Uri(settings.TableEndpoint.TrimEnd('/')), settings.TableName, new DefaultAzureCredential());
        }
    }

    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        if (_table is null)
        {
            return false;
        }

        try
        {
            await foreach (var page in _table.QueryAsync<TableEntity>(
                "PartitionKey eq 'setup-health'",
                maxPerPage: 1,
                cancellationToken: cancellationToken).AsPages(pageSizeHint: 1).ConfigureAwait(false))
            {
                _ = page;
                break;
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not SecretStoreUnavailableException)
        {
            _logger.LogWarning("Idempotency table probe failed. ExceptionType={ExceptionType}", ex.GetType().Name);
            return false;
        }
    }
}
