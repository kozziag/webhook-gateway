using System.Text.Json;

namespace WebhookGateway.Setup;

public sealed record SalesforceFieldSpec(string ApiName, string Label, string Type, int? Length, bool ExternalId, bool Unique);

public static class SalesforceMetadataPlan
{
    public const string ApiVersion = "v62.0";

    public const string ObjectApiName = "Integration_Event__c";

    public static IReadOnlyList<SalesforceFieldSpec> Fields { get; } =
    [
        new("External_Id__c", "External Id", "Text", 255, true, true),
        new("Subject__c", "Subject", "Text", 255, false, false),
        new("Invitee_Name__c", "Invitee Name", "Text", 255, false, false),
        new("Invitee_Email__c", "Invitee Email", "Email", null, false, false),
        new("Start__c", "Start", "DateTime", null, false, false),
        new("End__c", "End", "DateTime", null, false, false),
        new("Source__c", "Source", "Text", 80, false, false),
        new("Correlation_Id__c", "Correlation Id", "Text", 40, false, false)
    ];

    public static Uri SObject(string instanceUrl)
    {
        return new Uri($"{instanceUrl}/services/data/{ApiVersion}/sobjects/{ObjectApiName}");
    }

    public static Uri Describe(string instanceUrl)
    {
        return new Uri($"{instanceUrl}/services/data/{ApiVersion}/sobjects/{ObjectApiName}/describe");
    }

    public static Uri ToolingCustomObject(string instanceUrl)
    {
        return new Uri($"{instanceUrl}/services/data/{ApiVersion}/tooling/sobjects/CustomObject");
    }

    public static Uri ToolingCustomField(string instanceUrl)
    {
        return new Uri($"{instanceUrl}/services/data/{ApiVersion}/tooling/sobjects/CustomField");
    }

    public static string ObjectBody()
    {
        return JsonSerializer.Serialize(new
        {
            FullName = ObjectApiName,
            Metadata = new
            {
                label = "Integration Event",
                pluralLabel = "Integration Events",
                deploymentStatus = "Deployed",
                sharingModel = "ReadWrite",
                description = "Record created by the webhook gateway when an external event, such as a Calendly booking, is accepted.",
                enableActivities = false,
                nameField = new
                {
                    displayFormat = "IE-{00000}",
                    label = "Integration Event Number",
                    type = "AutoNumber"
                }
            }
        });
    }

    public static string FieldBody(SalesforceFieldSpec field)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["label"] = field.Label,
            ["type"] = field.Type,
            ["required"] = false,
            ["externalId"] = field.ExternalId,
            ["unique"] = field.Unique
        };
        if (field.Length is int length)
        {
            metadata["length"] = length;
        }

        if (field.ApiName == "External_Id__c")
        {
            metadata["caseSensitive"] = false;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["FullName"] = $"{ObjectApiName}.{field.ApiName}",
            ["Metadata"] = metadata
        });
    }

    public static IReadOnlyList<SalesforceFieldSpec> Missing(IEnumerable<string> existingNames)
    {
        var existing = new HashSet<string>(existingNames, StringComparer.Ordinal);
        return Fields.Where(field => !existing.Contains(field.ApiName)).ToArray();
    }

    public static bool TryReadFieldNames(string body, out IReadOnlyList<string> names, out string error)
    {
        names = [];
        error = "";
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Array)
            {
                error = "Salesforce did not return a field list for Integration_Event__c.";
                return false;
            }

            var found = new List<string>();
            foreach (var field in fields.EnumerateArray())
            {
                if (field.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                {
                    var value = name.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        found.Add(value);
                    }
                }
            }

            names = found;
            return true;
        }
        catch (JsonException)
        {
            error = "Salesforce returned a response that was not JSON.";
            return false;
        }
    }

    public static bool AlreadyExists(int statusCode, string? body)
    {
        if (statusCode == 409)
        {
            return true;
        }

        if (string.IsNullOrEmpty(body))
        {
            return false;
        }

        return body.Contains("DUPLICATE_DEVELOPER_NAME", StringComparison.OrdinalIgnoreCase)
            || body.Contains("already exists", StringComparison.OrdinalIgnoreCase)
            || body.Contains("\"errorCode\":\"DUPLICATE", StringComparison.OrdinalIgnoreCase);
    }

    public static string SummarizeError(string? body, params string?[] secrets)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var messages = new List<string>();
            Collect(document.RootElement, messages);
            return SecretText.Redact(string.Join(" ", messages), secrets);
        }
        catch (JsonException)
        {
            return SecretText.Redact(body, secrets);
        }
    }

    public static string ReadyMessage(IReadOnlyList<string> created, bool objectCreated)
    {
        if (objectCreated && created.Count == Fields.Count)
        {
            return "Created Integration_Event__c and its gateway fields.";
        }

        if (!objectCreated && created.Count == 0)
        {
            return "Integration_Event__c already has the gateway fields.";
        }

        var createdText = created.Count == 0 ? "none" : string.Join(", ", created);
        return $"Integration_Event__c is ready. Created fields: {createdText}.";
    }

    private static void Collect(JsonElement element, List<string> messages)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Collect(item, messages);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string code = "";
        string message = "";
        if (element.TryGetProperty("errorCode", out var codeProperty) && codeProperty.ValueKind == JsonValueKind.String)
        {
            code = codeProperty.GetString() ?? "";
        }

        if (element.TryGetProperty("message", out var messageProperty) && messageProperty.ValueKind == JsonValueKind.String)
        {
            message = messageProperty.GetString() ?? "";
        }

        if (code.Length > 0 || message.Length > 0)
        {
            messages.Add(string.IsNullOrEmpty(code) ? message : $"{code}: {message}".Trim());
        }
    }
}
