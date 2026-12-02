using System.Collections.Concurrent;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;

namespace WebhookGateway.Security;

public sealed class KeyVaultOrConfigurationSecretProvider : ISecretProvider
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
    private readonly KeyVaultOptions _keyVault;
    private readonly ILogger<KeyVaultOrConfigurationSecretProvider> _logger;
    private readonly ConcurrentDictionary<string, CachedSecret> _cache = new(StringComparer.Ordinal);
    private SecretClient? _client;

    public KeyVaultOrConfigurationSecretProvider(
        IOptions<KeyVaultOptions> keyVault,
        ILogger<KeyVaultOrConfigurationSecretProvider> logger)
    {
        _keyVault = keyVault.Value;
        _logger = logger;
    }

    public async Task<string> GetAsync(SecretRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_keyVault.KeyVaultUri))
        {
            return await ReadKeyVaultSecretAsync(request.SecretName, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(request.LocalConfigurationValue))
        {
            _logger.LogWarning("Secret is not configured for local development. Kind={SecretKind}", request.Kind);
            throw new SecretUnavailableException();
        }

        return request.LocalConfigurationValue;
    }

    public void Invalidate(string secretName)
    {
        if (!string.IsNullOrWhiteSpace(secretName))
        {
            _cache.TryRemove(secretName, out _);
        }
    }

    private async Task<string> ReadKeyVaultSecretAsync(string secretName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(secretName))
        {
            throw new SecretUnavailableException();
        }

        if (_cache.TryGetValue(secretName, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
        {
            return cached.Value;
        }

        try
        {
            var response = await Client.GetSecretAsync(secretName, cancellationToken: cancellationToken).ConfigureAwait(false);
            var value = response.Value.Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new SecretUnavailableException();
            }

            _cache[secretName] = new CachedSecret(value, DateTimeOffset.UtcNow.Add(CacheTtl));
            return value;
        }
        catch (SecretUnavailableException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Key Vault secret request failed. ExceptionType={ExceptionType}", ex.GetType().Name);
            throw new SecretUnavailableException();
        }
    }

    private SecretClient Client
    {
        get
        {
            if (_client is not null)
            {
                return _client;
            }

            _client = new SecretClient(new Uri(_keyVault.KeyVaultUri!), new DefaultAzureCredential());
            return _client;
        }
    }

    private readonly record struct CachedSecret(string Value, DateTimeOffset Expires);
}
