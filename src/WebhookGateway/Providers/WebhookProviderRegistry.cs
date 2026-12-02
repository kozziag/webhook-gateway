namespace WebhookGateway.Providers;

public sealed class WebhookProviderRegistry
{
    private readonly Dictionary<string, IWebhookProvider> _providers;

    public WebhookProviderRegistry(IEnumerable<IWebhookProvider> providers)
    {
        _providers = providers.ToDictionary(provider => provider.Name, StringComparer.OrdinalIgnoreCase);
    }

    public bool TryGet(string providerName, out IWebhookProvider provider)
    {
        return _providers.TryGetValue(providerName, out provider!);
    }
}
