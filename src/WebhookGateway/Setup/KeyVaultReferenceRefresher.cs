using System.Net.Http.Headers;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Configuration;

namespace WebhookGateway.Setup;

public enum ReferenceRefreshResult
{
    Refreshed,
    Restarted,
    Failed,
    Unresolved
}

public sealed class KeyVaultReferenceRefresher
{
    private readonly IConfiguration _configuration;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<KeyVaultReferenceRefresher> _logger;
    private readonly TokenCredential _credential;

    public KeyVaultReferenceRefresher(
        IConfiguration configuration,
        IHttpClientFactory httpClientFactory,
        ILogger<KeyVaultReferenceRefresher> logger)
    {
        _configuration = configuration;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _credential = new DefaultAzureCredential();
    }

    public async Task<ReferenceRefreshResult> RefreshAsync(CancellationToken cancellationToken)
    {
        if (!AzureSiteIdentity.TryResolve(
                _configuration["Setup:SubscriptionId"],
                _configuration["Setup:ResourceGroup"],
                _configuration["WEBSITE_SITE_NAME"],
                _configuration["WEBSITE_OWNER_NAME"],
                _configuration["WEBSITE_RESOURCE_GROUP"],
                out var subscriptionId,
                out var resourceGroup,
                out var siteName))
        {
            return ReferenceRefreshResult.Unresolved;
        }

        try
        {
            var token = await _credential.GetTokenAsync(
                new TokenRequestContext(["https://management.azure.com/.default"]),
                cancellationToken).ConfigureAwait(false);
            var root = $"https://management.azure.com/subscriptions/{subscriptionId}/resourceGroups/{Uri.EscapeDataString(resourceGroup)}/providers/Microsoft.Web/sites/{Uri.EscapeDataString(siteName)}";
            var refresh = await PostAsync($"{root}/config/configreferences/appsettings/refresh?api-version=2024-04-01", token.Token, cancellationToken).ConfigureAwait(false);
            if (refresh is 200 or 202 or 204)
            {
                return ReferenceRefreshResult.Refreshed;
            }

            _logger.LogWarning("Key Vault reference refresh was not accepted. RefreshStatus={RefreshStatus}", refresh);
            return ReferenceRefreshResult.Failed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Key Vault reference refresh failed. ExceptionType={ExceptionType}", ex.GetType().Name);
            return ReferenceRefreshResult.Failed;
        }
    }

    public async Task<bool> RestartAsync(CancellationToken cancellationToken)
    {
        if (!AzureSiteIdentity.TryResolve(
                _configuration["Setup:SubscriptionId"],
                _configuration["Setup:ResourceGroup"],
                _configuration["WEBSITE_SITE_NAME"],
                _configuration["WEBSITE_OWNER_NAME"],
                _configuration["WEBSITE_RESOURCE_GROUP"],
                out var subscriptionId,
                out var resourceGroup,
                out var siteName))
        {
            return false;
        }

        try
        {
            var token = await _credential.GetTokenAsync(
                new TokenRequestContext(["https://management.azure.com/.default"]),
                cancellationToken).ConfigureAwait(false);
            var url = $"https://management.azure.com/subscriptions/{subscriptionId}/resourceGroups/{Uri.EscapeDataString(resourceGroup)}/providers/Microsoft.Web/sites/{Uri.EscapeDataString(siteName)}/restart?api-version=2024-04-01";
            var status = await PostAsync(url, token.Token, cancellationToken).ConfigureAwait(false);
            if (status is 200 or 202 or 204)
            {
                return true;
            }

            _logger.LogWarning("Function app restart was not accepted. RestartStatus={RestartStatus}", status);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Function app restart failed. ExceptionType={ExceptionType}", ex.GetType().Name);
            return false;
        }
    }

    private async Task<int> PostAsync(string url, string token, CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("setup-outbound");
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return (int)response.StatusCode;
    }
}
