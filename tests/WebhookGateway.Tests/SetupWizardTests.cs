using System.Text.Json;
using WebhookGateway.Providers;
using WebhookGateway.Setup;

namespace WebhookGateway.Tests;

public class SetupWizardTests
{
    [Fact]
    public void HealthMustBeReadyBeforeLaterStepsAreActionable()
    {
        var report = SetupStatusRules.Evaluate(new SetupProbeSnapshot
        {
            FunctionRunning = true,
            KeyVaultReachable = false,
            IdempotencyTableReady = true,
            GatewayKeyPresent = true,
            GatewayKeyLength = 44
        });

        Assert.Equal("not_done", Step(report, "health").State);
        Assert.Equal("done", Step(report, "gatewayKey").State);
        Assert.Equal("blocked", Step(report, "calendlySigningKey").State);
        Assert.Equal("blocked", Step(report, "calendlySubscription").State);
        Assert.Equal("health", report.CurrentStepId);
    }

    [Fact]
    public void GatewayStepReportsLengthWithoutASecretValue()
    {
        var report = SetupStatusRules.Evaluate(ReadyExcept(snapshot =>
        {
            snapshot.GatewayKeyPresent = true;
            snapshot.GatewayKeyLength = 44;
        }));

        var gateway = Step(report, "gatewayKey");
        Assert.Equal("done", gateway.State);
        Assert.Equal(44, gateway.Length);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"length\":44", json, StringComparison.Ordinal);
        Assert.DoesNotContain("unit-secret-value", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"endpointUrl\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void StoredTriggerUrlIsNotDoneUntilTheRunningAppLoadsIt()
    {
        var report = SetupStatusRules.Evaluate(ReadyExcept(snapshot =>
        {
            snapshot.PowerAutomateEndpointStored = true;
            snapshot.PowerAutomateEndpointLoaded = false;
        }));

        var step = Step(report, "powerAutomate");
        Assert.Equal("not_done", step.State);
        Assert.Contains("Key Vault reference", step.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptedTestClosesTheWizard()
    {
        var report = SetupStatusRules.Evaluate(ReadyExcept(snapshot =>
        {
            snapshot.LastTestStatusCode = 200;
            snapshot.LastTestReason = "accepted";
        }));

        Assert.True(report.Complete);
        Assert.Equal("complete", report.CurrentStepId);
    }

    [Theory]
    [InlineData(401, "invalid_signature", "401 signature")]
    [InlineData(403, "stale_timestamp", "403 stale")]
    [InlineData(502, "upstream_failure", "502 flow rejected")]
    [InlineData(200, "accepted", "200 accepted")]
    public void TestInterpretationUsesTheGatewayStatus(int status, string reason, string expected)
    {
        Assert.Contains(expected, WebhookTestInterpretation.Interpret(status, reason), StringComparison.Ordinal);
    }

    [Fact]
    public void SetupKeyCompareDoesNotTreatEmptyAsAMatch()
    {
        Assert.False(SetupKeyComparer.EqualsSecret("", ""));
        Assert.False(SetupKeyComparer.EqualsSecret("expected-setup-key", "other-setup-key"));
        Assert.True(SetupKeyComparer.EqualsSecret("expected-setup-key", "expected-setup-key"));
    }

    [Fact]
    public void GeneratedKeyIs32BytesOfBase64()
    {
        var first = SetupKeyGenerator.Create();
        var second = SetupKeyGenerator.Create();
        Assert.Equal(44, first.Length);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void SecretTextRemovesKnownSecrets()
    {
        const string signingKey = "unit-signing-key-value";
        const string token = "unit-personal-access-token";
        var text = SecretText.Redact($"Calendly said {signingKey} and {token}", signingKey, token);
        Assert.DoesNotContain(signingKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain(token, text, StringComparison.Ordinal);
        Assert.Contains("[redacted]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TriggerUrlRulesRejectUnsafeUrls()
    {
        Assert.False(PublicUrlRules.TryNormalizeHttpsUrl("http://prod-00.logic.azure.com/invoke", out _, out _));
        Assert.False(PublicUrlRules.TryNormalizeHttpsUrl("https://user:secret@logic.azure.com/invoke", out _, out _));
        Assert.False(PublicUrlRules.TryNormalizeHttpsUrl("https://169.254.169.254/metadata", out _, out _));
        Assert.True(PublicUrlRules.TryNormalizeHttpsUrl(
            "https://prod-00.logic.azure.com/workflows/example/triggers/manual/paths/invoke?api-version=2016-06-01&sig=example",
            out var url,
            out var error));
        Assert.Equal("", error);
        Assert.StartsWith("https://prod-00.logic.azure.com/", url, StringComparison.Ordinal);
    }

    [Fact]
    public void SalesforceInstanceMustBeAnHttpsSalesforceHost()
    {
        Assert.False(PublicUrlRules.TryNormalizeSalesforceInstance("https://example.com", out _, out _));
        Assert.False(PublicUrlRules.TryNormalizeSalesforceInstance("http://mydomain.my.salesforce.com", out _, out _));
        Assert.True(PublicUrlRules.TryNormalizeSalesforceInstance("https://mydomain.my.salesforce.com/", out var url, out _));
        Assert.Equal("https://mydomain.my.salesforce.com", url);
    }

    [Fact]
    public void WebhookUrlUsesHttpsOffLocalhost()
    {
        Assert.Equal(
            "https://func-example.azurewebsites.net/api/webhooks/calendly",
            PublicUrlRules.WebhookUrl("http", "func-example.azurewebsites.net", "https"));
        Assert.Equal(
            "http://localhost:7071/api/webhooks/calendly",
            PublicUrlRules.WebhookUrl("http", "localhost:7071", null));
    }

    [Fact]
    public void OwnerNameResolvesTheSiteWithoutAppSettings()
    {
        var resolved = AzureSiteIdentity.TryResolve(
            null,
            null,
            "func-webhooks-dev-example",
            "75c913ea-aaa8-4b24-844a-786fb8cc95c9+rg-webhook-gateway-CentralUSwebspace",
            null,
            out var subscription,
            out var resourceGroup,
            out var site);
        Assert.True(resolved);
        Assert.Equal("75c913ea-aaa8-4b24-844a-786fb8cc95c9", subscription);
        Assert.Equal("rg-webhook-gateway", resourceGroup);
        Assert.Equal("func-webhooks-dev-example", site);
    }

    [Fact]
    public void CalendlySubscriptionBodyTargetsInviteeCreated()
    {
        const string signingKey = "unit-signing-key-value";
        using var document = JsonDocument.Parse(CalendlySubscriptionLogic.OrganizationBody(
            "https://func-example.azurewebsites.net/api/webhooks/calendly",
            "https://api.calendly.com/organizations/ORG",
            signingKey));
        var root = document.RootElement;
        Assert.Equal("organization", root.GetProperty("scope").GetString());
        Assert.Equal(signingKey, root.GetProperty("signing_key").GetString());
        var events = root.GetProperty("events").EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal(new[] { "invitee.created" }, events);
        Assert.Equal("https://api.calendly.com/users/me", CalendlySubscriptionLogic.UsersMe.AbsoluteUri);
    }

    [Fact]
    public void CalendlyErrorDropsTheSigningKeyAndToken()
    {
        const string signingKey = "unit-signing-key-value";
        const string token = "unit-personal-access-token";
        var body = $$"""{"title":"Invalid Argument","message":"bad {{signingKey}}","details":[{"parameter":"signing_key","message":"{{token}}"}]}""";
        var outcome = CalendlySubscriptionLogic.Interpret(400, body, token, signingKey);
        Assert.False(outcome.Ok);
        Assert.DoesNotContain(signingKey, outcome.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(token, outcome.Message, StringComparison.Ordinal);
        Assert.Contains("Calendly returned HTTP 400", outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CalendlyDuplicateIsSuccessWithoutReturningTheBody()
    {
        var outcome = CalendlySubscriptionLogic.Interpret(409, """{"message":"already exists","signing_key":"unit-signing-key-value"}""", "unit-signing-key-value");
        Assert.True(outcome.Ok);
        Assert.True(outcome.AlreadyExisted);
        Assert.DoesNotContain("unit-signing-key-value", outcome.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FlowPatchSetsWebhookGatewayKeyAndDoesNotDescribeTheValue()
    {
        const string gatewayKey = "unit-gateway-key-value";
        var flow = """{"properties":{"definition":{"parameters":{"WebhookGatewayKey":{"type":"SecureString","defaultValue":""}}}}}""";
        var patch = PowerAutomateParameterPatch.TrySetGatewayKey(flow, gatewayKey);
        Assert.True(patch.Ok);
        Assert.True(patch.Changed);
        Assert.DoesNotContain(gatewayKey, patch.Message, StringComparison.Ordinal);
        Assert.Contains(gatewayKey, patch.Payload, StringComparison.Ordinal);
        Assert.False(PowerAutomateParameterPatch.TryBuildFlowUri("../x", "flow", out _, out _));
    }

    [Fact]
    public void SalesforcePlanUsesOnlyTheGatewayFields()
    {
        var names = SalesforceMetadataPlan.Fields.Select(field => field.ApiName).ToArray();
        Assert.Equal(
            ["External_Id__c", "Subject__c", "Invitee_Name__c", "Invitee_Email__c", "Start__c", "End__c", "Source__c", "Correlation_Id__c"],
            names);
        var missing = SalesforceMetadataPlan.Missing(["External_Id__c", "Subject__c"]);
        Assert.DoesNotContain(missing, field => field.ApiName is "External_Id__c" or "Subject__c");
        Assert.Equal(6, missing.Count);
        Assert.Contains("External_Id__c", SalesforceMetadataPlan.FieldBody(SalesforceMetadataPlan.Fields[0]), StringComparison.Ordinal);
        Assert.True(SalesforceMetadataPlan.AlreadyExists(400, """[{"errorCode":"DUPLICATE_DEVELOPER_NAME","message":"already exists"}]"""));
    }

    [Fact]
    public void EmbeddedSampleSignsWithTheCalendlyProvider()
    {
        var body = CalendlySampleSigner.LoadInviteeCreated();
        var json = System.Text.Encoding.UTF8.GetString(body);
        Assert.Contains("\"event\": \"invitee.created\"", json, StringComparison.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var header = CalendlySampleSigner.SignatureHeader(body, "unit-signing-key-value", now.ToUnixTimeSeconds());
        var outcome = new CalendlyWebhookProvider().Validate(body, header, "unit-signing-key-value", 180, 60, now);
        Assert.True(outcome.IsValid);
    }

    private static SetupStepStatus Step(SetupStatusReport report, string id)
    {
        return Assert.Single(report.Steps, step => step.Id == id);
    }

    private static SetupProbeSnapshot ReadyExcept(Action<SetupProbeSnapshot> change)
    {
        var snapshot = new SetupProbeSnapshot
        {
            FunctionRunning = true,
            KeyVaultReachable = true,
            IdempotencyTableReady = true,
            CalendlySigningKeyPresent = true,
            GatewayKeyPresent = true,
            GatewayKeyLength = 44,
            CalendlySubscriptionRecorded = true,
            PowerAutomateEndpointStored = true,
            PowerAutomateEndpointLoaded = true,
            SalesforceObjectRecorded = true
        };
        change(snapshot);
        return snapshot;
    }
}
