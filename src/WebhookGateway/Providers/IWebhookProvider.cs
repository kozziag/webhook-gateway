using System.Text.Json;

namespace WebhookGateway.Providers;

public sealed record ValidationOutcome(bool IsValid, int StatusCode, string Reason)
{
    public static ValidationOutcome Valid { get; } = new(true, 200, "valid");

    public static ValidationOutcome InvalidSignature { get; } = new(false, 401, "invalid_signature");

    public static ValidationOutcome StaleTimestamp { get; } = new(false, 403, "stale_timestamp");

    public static ValidationOutcome FutureTimestamp { get; } = new(false, 403, "future_timestamp");
}

public sealed record ExtractedWebhookEvent(string EventType, string IdempotencyKey);

public interface IWebhookProvider
{
    string Name { get; }

    string SignatureHeaderName { get; }

    ValidationOutcome Validate(
        ReadOnlyMemory<byte> rawBody,
        string? signatureHeader,
        string signingKey,
        int timestampToleranceSeconds,
        int futureSkewSeconds,
        DateTimeOffset utcNow);

    bool TryExtract(JsonElement document, out ExtractedWebhookEvent extracted);
}
