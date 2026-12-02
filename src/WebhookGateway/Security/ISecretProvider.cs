namespace WebhookGateway.Security;

public sealed class SecretUnavailableException : Exception
{
    public SecretUnavailableException()
        : base("A required secret is not available.")
    {
    }
}

public enum SecretKind
{
    ProviderSigningKey,
    GatewayKey
}

public sealed record SecretRequest(SecretKind Kind, string SecretName, string? LocalConfigurationValue);

public interface ISecretProvider
{
    Task<string> GetAsync(SecretRequest request, CancellationToken cancellationToken);

    void Invalidate(string secretName);
}
