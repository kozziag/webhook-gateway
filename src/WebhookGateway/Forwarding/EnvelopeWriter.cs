using System.Text.Json;

namespace WebhookGateway.Forwarding;

public static class EnvelopeWriter
{
    public static byte[] Write(
        string source,
        string eventType,
        string correlationId,
        DateTimeOffset receivedTimestamp,
        string idempotencyKey,
        JsonElement payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("source", source);
            writer.WriteString("eventType", eventType);
            writer.WriteString("correlationId", correlationId);
            writer.WriteString("receivedTimestamp", receivedTimestamp.ToString("O"));
            writer.WriteString("idempotencyKey", idempotencyKey);
            writer.WritePropertyName("payload");
            payload.WriteTo(writer);
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }
}
