using System.Text.Json;
using System.Text.Json.Nodes;

namespace WebhookGateway.Setup;

public static class CalendlySubscriptionLogic
{
    public static readonly Uri UsersMe = new("https://api.calendly.com/users/me");

    public static readonly Uri WebhookSubscriptions = new("https://api.calendly.com/webhook_subscriptions");

    public static bool TryReadIdentity(string body, out string organization, out string user, out string error)
    {
        organization = "";
        user = "";
        error = "";
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("resource", out var resource) || resource.ValueKind != JsonValueKind.Object)
            {
                error = "Calendly did not return the current user.";
                return false;
            }

            organization = ReadString(resource, "current_organization");
            user = ReadString(resource, "uri");
            if (!organization.StartsWith("https://api.calendly.com/organizations/", StringComparison.Ordinal)
                || !user.StartsWith("https://api.calendly.com/users/", StringComparison.Ordinal))
            {
                error = "Calendly did not return an organization and user URI.";
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            error = "Calendly returned a response that was not JSON.";
            return false;
        }
    }

    public static string OrganizationBody(string webhookUrl, string organization, string signingKey)
    {
        return JsonSerializer.Serialize(new
        {
            url = webhookUrl,
            events = new[] { "invitee.created" },
            organization,
            scope = "organization",
            signing_key = signingKey
        });
    }

    public static string UserBody(string webhookUrl, string organization, string user, string signingKey)
    {
        return JsonSerializer.Serialize(new
        {
            url = webhookUrl,
            events = new[] { "invitee.created" },
            organization,
            user,
            scope = "user",
            signing_key = signingKey
        });
    }

    public static CalendlyCallOutcome Interpret(int statusCode, string? body, params string?[] secrets)
    {
        if (statusCode is >= 200 and <= 299)
        {
            return new CalendlyCallOutcome(true, false, "Calendly will send invitee.created events to this gateway.");
        }

        var detail = ReadError(body, secrets);
        if (statusCode == 409 || detail.Contains("already", StringComparison.OrdinalIgnoreCase))
        {
            return new CalendlyCallOutcome(true, true, "Calendly already has a subscription for this webhook.");
        }

        if (statusCode == 401)
        {
            return new CalendlyCallOutcome(false, false, "Calendly rejected the personal access token. It was not stored.");
        }

        var message = string.IsNullOrWhiteSpace(detail)
            ? $"Calendly returned HTTP {statusCode}."
            : $"Calendly returned HTTP {statusCode}. {detail}";
        return new CalendlyCallOutcome(false, false, message);
    }

    public static string ReadError(string? body, params string?[] secrets)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var parts = new List<string>();
            AddMessage(parts, root, "title");
            AddMessage(parts, root, "message");
            if (root.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var parameter = ReadString(detail, "parameter");
                    var message = ReadString(detail, "message");
                    if (parameter.Equals("signing_key", StringComparison.Ordinal))
                    {
                        parts.Add(string.IsNullOrWhiteSpace(message)
                            ? "Calendly rejected the signing key."
                            : "Calendly rejected the signing key. " + message);
                    }
                    else if (!string.IsNullOrWhiteSpace(message))
                    {
                        parts.Add(string.IsNullOrWhiteSpace(parameter) ? message : $"{parameter}: {message}");
                    }
                }
            }

            return SecretText.Redact(string.Join(" ", parts.Where(part => part.Length > 0)), secrets);
        }
        catch (JsonException)
        {
            return SecretText.Redact(body, secrets);
        }
    }

    private static void AddMessage(List<string> parts, JsonElement root, string name)
    {
        var value = ReadString(root, name);
        if (value.Length > 0)
        {
            parts.Add(value);
        }
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return "";
        }

        return property.GetString() ?? "";
    }
}

public readonly record struct CalendlyCallOutcome(bool Ok, bool AlreadyExisted, string Message);

public static class PowerAutomateParameterPatch
{
    public static bool TryBuildFlowUri(string? environment, string? flowId, out Uri? uri, out string error)
    {
        uri = null;
        var env = (environment ?? "").Trim();
        var flow = (flowId ?? "").Trim();
        if (env.Length is 0 or > 100 || flow.Length is 0 or > 100 || !IsId(env) || !IsId(flow))
        {
            error = "Environment id and flow id must be the identifiers from the flow, with no slashes.";
            return false;
        }

        uri = new Uri($"https://api.flow.microsoft.com/providers/Microsoft.ProcessSimple/environments/{env}/flows/{flow}?api-version=2016-11-01");
        error = "";
        return true;
    }

    public static PowerAutomatePatchResult TrySetGatewayKey(string flowJson, string gatewayKey)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(flowJson);
        }
        catch (JsonException)
        {
            return new PowerAutomatePatchResult(false, false, null, "Power Automate did not return a flow definition.");
        }

        var parameter = root?["properties"]?["definition"]?["parameters"]?["WebhookGatewayKey"] as JsonObject;
        if (parameter is null)
        {
            return new PowerAutomatePatchResult(false, false, null, $"This flow has no WebhookGatewayKey parameter. Set that parameter in the designer to Key Vault secret {SetupSecretNames.GatewayKey}.");
        }

        var current = "";
        if (parameter["defaultValue"] is JsonValue currentValue && currentValue.TryGetValue<string>(out var currentText))
        {
            current = currentText ?? "";
        }

        if (current.Length > 0 && SetupKeyComparer.EqualsSecret(current, gatewayKey))
        {
            return new PowerAutomatePatchResult(true, false, null, "The flow parameter WebhookGatewayKey already matches the gateway key.");
        }

        parameter["defaultValue"] = gatewayKey;
        var properties = root?["properties"];
        if (properties is null)
        {
            return new PowerAutomatePatchResult(false, false, null, "Power Automate did not return flow properties to update.");
        }

        var payload = new JsonObject
        {
            ["properties"] = properties.DeepClone()
        };
        return new PowerAutomatePatchResult(true, true, payload.ToJsonString(), "The flow parameter WebhookGatewayKey was updated.");
    }

    public static string DescribeFailure(int statusCode, string? body, params string?[] secrets)
    {
        var detail = CalendlySubscriptionLogic.ReadError(body, secrets);
        return string.IsNullOrWhiteSpace(detail)
            ? $"Power Automate returned HTTP {statusCode}. Set WebhookGatewayKey in the designer from Key Vault secret {SetupSecretNames.GatewayKey}."
            : $"Power Automate returned HTTP {statusCode}. {detail} Set WebhookGatewayKey in the designer from Key Vault secret {SetupSecretNames.GatewayKey}.";
    }

    private static bool IsId(string value)
    {
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '-')
            {
                return false;
            }
        }

        return true;
    }
}

public readonly record struct PowerAutomatePatchResult(bool Ok, bool Changed, string? Payload, string Message);
