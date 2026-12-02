using System.Text;
using System.Text.Json;

namespace WebhookGateway.Http;

public static class ResponseJson
{
    public static string Create(string correlationId, string status, string? reason = null, int? upstreamStatus = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("correlationId", correlationId);
            writer.WriteString("status", status);
            if (!string.IsNullOrEmpty(reason))
            {
                writer.WriteString("reason", reason);
            }

            if (upstreamStatus is not null)
            {
                writer.WriteNumber("upstreamStatus", upstreamStatus.Value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

public sealed record WebhookHttpResult(int StatusCode, string Body);
