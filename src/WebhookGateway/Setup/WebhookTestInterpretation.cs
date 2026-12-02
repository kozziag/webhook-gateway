using System.Globalization;
using System.Text.Json;
using WebhookGateway.Providers;

namespace WebhookGateway.Setup;

public static class WebhookTestInterpretation
{
    public static string Interpret(int statusCode, string? reason)
    {
        if (statusCode == 401 || string.Equals(reason, "invalid_signature", StringComparison.Ordinal))
        {
            return "401 signature. The signing key does not match this sample.";
        }

        if (statusCode == 403 || string.Equals(reason, "stale_timestamp", StringComparison.Ordinal) || string.Equals(reason, "future_timestamp", StringComparison.Ordinal))
        {
            return "403 stale. The signature was valid, but the timestamp is outside the allowed window.";
        }

        if (statusCode == 502 || string.Equals(reason, "upstream_failure", StringComparison.Ordinal))
        {
            return "502 flow rejected. The signature was accepted, but Power Automate rejected the call. WebhookGatewayKey must match the gateway key, and the flow must be saved.";
        }

        if (statusCode == 504 || string.Equals(reason, "upstream_timeout", StringComparison.Ordinal))
        {
            return "The signature was accepted, but Power Automate did not answer before the timeout.";
        }

        if (statusCode == 200 && string.Equals(reason, "duplicate", StringComparison.Ordinal))
        {
            return "200 accepted. This sample invitee was already delivered.";
        }

        if (statusCode == 200)
        {
            return "200 accepted. The signature was valid and the flow accepted the event.";
        }

        if (statusCode == 500 && string.Equals(reason, "not_configured", StringComparison.Ordinal))
        {
            return "The signature was accepted, but the Power Automate URL or gateway key is not loaded yet.";
        }

        if (statusCode == 409)
        {
            return "A delivery for this sample invitee is already in progress. Wait a moment and try again.";
        }

        if (statusCode == 400)
        {
            return "The sample body was not usable as an invitee.created event.";
        }

        return $"The gateway returned HTTP {statusCode}.";
    }

    public static bool TryReadOutcome(string body, out string? reason, out string? correlationId)
    {
        reason = null;
        correlationId = null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("reason", out var reasonProperty) && reasonProperty.ValueKind == JsonValueKind.String)
            {
                reason = reasonProperty.GetString();
            }

            if (root.TryGetProperty("correlationId", out var correlationProperty) && correlationProperty.ValueKind == JsonValueKind.String)
            {
                correlationId = correlationProperty.GetString();
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public static class CalendlySampleSigner
{
    public static byte[] LoadInviteeCreated()
    {
        var stream = typeof(CalendlySampleSigner).Assembly.GetManifestResourceStream("WebhookGateway.Samples.calendly-invitee.created.json");
        if (stream is null)
        {
            throw new InvalidOperationException("The Calendly sample payload is not in the build.");
        }

        using (stream)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var bytes = buffer.ToArray();
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                bytes = bytes[3..];
            }

            return bytes;
        }
    }

    public static string SignatureHeader(byte[] body, string signingKey, long unixSeconds)
    {
        var hash = CalendlyWebhookProvider.ComputeHash(signingKey, unixSeconds.ToString(CultureInfo.InvariantCulture), body);
        return $"t={unixSeconds.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexString(hash).ToLowerInvariant()}";
    }
}
