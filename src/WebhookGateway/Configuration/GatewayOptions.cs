namespace WebhookGateway.Configuration;

public sealed class WebhookOptions
{
    public int InFlightWindowSeconds { get; set; } = 30;

    public int MaxBodyBytes { get; set; } = 262144;

    public Dictionary<string, ProviderOptions> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ProviderOptions
{
    public string SigningSecretName { get; set; } = "";

    /// <summary>
    /// Local development only. Ignored when KeyVaultUri is set.
    /// </summary>
    public string? SigningKey { get; set; }

    public int TimestampToleranceSeconds { get; set; } = 180;

    public int FutureSkewSeconds { get; set; } = 60;
}

public sealed class PowerAutomateOptions
{
    public string? EndpointUrl { get; set; }

    public string GatewayKeySecretName { get; set; } = "webhooks--power-automate--gateway-key";

    /// <summary>
    /// Local development only. Ignored when KeyVaultUri is set.
    /// </summary>
    public string? GatewayKey { get; set; }

    public int TimeoutSeconds { get; set; } = 12;
}

public sealed class IdempotencyOptions
{
    public string TableName { get; set; } = "WebhookIdempotency";

    public string? TableEndpoint { get; set; }

    /// <summary>
    /// Local development connection string. Leave empty in Azure so the function uses managed identity.
    /// </summary>
    public string? ConnectionString { get; set; }
}

public sealed class KeyVaultOptions
{
    public string? KeyVaultUri { get; set; }
}
