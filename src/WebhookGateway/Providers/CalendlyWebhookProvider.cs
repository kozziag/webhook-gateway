using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WebhookGateway.Security;

namespace WebhookGateway.Providers;

/// <summary>
/// Calendly signs <c>t.{raw body}</c> with HMAC-SHA256 and sends
/// <c>Calendly-Webhook-Signature: t=&lt;unix&gt;,v1=&lt;hex&gt;</c>.
/// See https://developer.calendly.com/api-docs/overview/webhooks/webhook-signatures
/// </summary>
public sealed class CalendlyWebhookProvider : IWebhookProvider
{
    public const string ProviderName = "calendly";

    public string Name => ProviderName;

    public string SignatureHeaderName => "Calendly-Webhook-Signature";

    public ValidationOutcome Validate(
        ReadOnlyMemory<byte> rawBody,
        string? signatureHeader,
        string signingKey,
        int timestampToleranceSeconds,
        int futureSkewSeconds,
        DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || !TryParseSignature(signatureHeader, out var timestamp, out var signature))
        {
            return ValidationOutcome.InvalidSignature;
        }

        if (!long.TryParse(timestamp, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var unixSeconds))
        {
            return ValidationOutcome.InvalidSignature;
        }

        DateTimeOffset signedAt;
        try
        {
            signedAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return ValidationOutcome.InvalidSignature;
        }

        var expected = ComputeHash(signingKey, timestamp, rawBody.Span);
        if (!SignatureComparer.EqualsHex(expected, signature))
        {
            return ValidationOutcome.InvalidSignature;
        }

        var tolerance = TimeSpan.FromSeconds(Math.Max(0, timestampToleranceSeconds));
        var skew = TimeSpan.FromSeconds(Math.Max(0, futureSkewSeconds));
        if (signedAt < utcNow - tolerance)
        {
            return ValidationOutcome.StaleTimestamp;
        }

        if (signedAt > utcNow + skew)
        {
            return ValidationOutcome.FutureTimestamp;
        }

        return ValidationOutcome.Valid;
    }

    public bool TryExtract(JsonElement document, out ExtractedWebhookEvent extracted)
    {
        extracted = new ExtractedWebhookEvent("", "");
        if (document.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!document.TryGetProperty("event", out var eventProperty) || eventProperty.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var eventType = eventProperty.GetString();
        if (string.IsNullOrWhiteSpace(eventType))
        {
            return false;
        }

        if (!document.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!payload.TryGetProperty("uri", out var uriProperty) || uriProperty.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var uri = uriProperty.GetString();
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        extracted = new ExtractedWebhookEvent(eventType, $"calendly:{eventType}:{uri}");
        return true;
    }

    public static byte[] ComputeHash(string signingKey, string timestamp, ReadOnlySpan<byte> rawBody)
    {
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var signed = new byte[prefix.Length + rawBody.Length];
        prefix.CopyTo(signed, 0);
        rawBody.CopyTo(signed.AsSpan(prefix.Length));

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingKey));
        return hmac.ComputeHash(signed);
    }

    public static bool TryParseSignature(string header, out string timestamp, out string signature)
    {
        timestamp = "";
        signature = "";
        foreach (var part in header.Split(','))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = part[..separator].Trim();
            var value = part[(separator + 1)..].Trim();
            if (key.Equals("t", StringComparison.Ordinal))
            {
                timestamp = value;
            }
            else if (key.Equals("v1", StringComparison.Ordinal))
            {
                signature = value;
            }
        }

        return timestamp.Length > 0 && signature.Length > 0;
    }
}
