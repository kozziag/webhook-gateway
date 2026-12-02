using System.Text.Json.Serialization;

namespace WebhookGateway.Setup;

public static class SetupSecretNames
{
    public const string SetupKey = "webhooks--setup--key";

    public const string CalendlySigningKey = "webhooks--calendly--signing-key";

    public const string GatewayKey = "webhooks--power-automate--gateway-key";

    public const string EndpointUrl = "webhooks--power-automate--endpoint-url";

    public const string CalendlySubscriptionRecorded = "webhooks--calendly--subscription-recorded";

    public const string SalesforceObjectRecorded = "webhooks--salesforce--object-recorded";

    public const string HeaderName = "X-Setup-Key";
}

public sealed class SetupProbeSnapshot
{
    public bool FunctionRunning { get; set; } = true;

    public bool KeyVaultReachable { get; set; }

    public bool IdempotencyTableReady { get; set; }

    public bool CalendlySigningKeyPresent { get; set; }

    public bool GatewayKeyPresent { get; set; }

    public int GatewayKeyLength { get; set; }

    public bool CalendlySubscriptionRecorded { get; set; }

    public bool PowerAutomateEndpointStored { get; set; }

    public bool PowerAutomateEndpointLoaded { get; set; }

    public bool SalesforceObjectRecorded { get; set; }

    public int? LastTestStatusCode { get; set; }

    public string? LastTestReason { get; set; }
}

public sealed record SetupStepStatus(
    string Id,
    string Title,
    string State,
    string Detail,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Length);

public sealed record SetupStatusReport(string CurrentStepId, IReadOnlyList<SetupStepStatus> Steps)
{
    public bool Complete => Steps.Count > 0 && Steps.All(step => step.State == "done");
}

public readonly record struct SecretInspection(bool Reachable, bool Exists, int Length);

public interface ISetupSecretStore
{
    Task<SecretInspection> InspectAsync(string name, CancellationToken cancellationToken);

    Task<string?> ReadAsync(string name, CancellationToken cancellationToken);

    Task SetAsync(string name, string value, CancellationToken cancellationToken);
}
