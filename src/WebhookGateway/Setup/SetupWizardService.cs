using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;
using WebhookGateway.Ingress;
using WebhookGateway.Time;

namespace WebhookGateway.Setup;

public sealed class SetupTestMemory
{
    private readonly object _gate = new();
    private int? _status;
    private string? _reason;

    public void Record(int statusCode, string? reason)
    {
        lock (_gate)
        {
            _status = statusCode;
            _reason = reason;
        }
    }

    public (int? StatusCode, string? Reason) Read()
    {
        lock (_gate)
        {
            return (_status, _reason);
        }
    }
}

public sealed class SetupWizardService
{
    private readonly ISetupSecretStore _store;
    private readonly IdempotencyTableProbe _table;
    private readonly IOptions<WebhookOptions> _webhookOptions;
    private readonly IOptions<PowerAutomateOptions> _powerAutomateOptions;
    private readonly WebhookIngressService _ingress;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly KeyVaultReferenceRefresher _refresher;
    private readonly SetupTestMemory _tests;
    private readonly IClock _clock;
    private readonly ILogger<SetupWizardService> _logger;

    public SetupWizardService(
        ISetupSecretStore store,
        IdempotencyTableProbe table,
        IOptions<WebhookOptions> webhookOptions,
        IOptions<PowerAutomateOptions> powerAutomateOptions,
        WebhookIngressService ingress,
        IHttpClientFactory httpClientFactory,
        KeyVaultReferenceRefresher refresher,
        SetupTestMemory tests,
        IClock clock,
        ILogger<SetupWizardService> logger)
    {
        _store = store;
        _table = table;
        _webhookOptions = webhookOptions;
        _powerAutomateOptions = powerAutomateOptions;
        _ingress = ingress;
        _httpClientFactory = httpClientFactory;
        _refresher = refresher;
        _tests = tests;
        _clock = clock;
        _logger = logger;
    }

    public async Task<SetupStatusReport> GetStatusAsync(CancellationToken cancellationToken)
    {
        var vault = await _store.InspectAsync(SetupSecretNames.SetupKey, cancellationToken).ConfigureAwait(false);
        var signing = await _store.InspectAsync(SigningSecretName(), cancellationToken).ConfigureAwait(false);
        var gateway = await _store.InspectAsync(GatewaySecretName(), cancellationToken).ConfigureAwait(false);
        var endpoint = await _store.InspectAsync(SetupSecretNames.EndpointUrl, cancellationToken).ConfigureAwait(false);
        var subscription = await _store.InspectAsync(SetupSecretNames.CalendlySubscriptionRecorded, cancellationToken).ConfigureAwait(false);
        var salesforce = await _store.InspectAsync(SetupSecretNames.SalesforceObjectRecorded, cancellationToken).ConfigureAwait(false);
        var tableReady = await _table.IsReadyAsync(cancellationToken).ConfigureAwait(false);
        var last = _tests.Read();
        return SetupStatusRules.Evaluate(new SetupProbeSnapshot
        {
            FunctionRunning = true,
            KeyVaultReachable = vault.Reachable || signing.Reachable || gateway.Reachable,
            IdempotencyTableReady = tableReady,
            CalendlySigningKeyPresent = signing.Exists,
            GatewayKeyPresent = gateway.Exists,
            GatewayKeyLength = gateway.Exists ? gateway.Length : 0,
            CalendlySubscriptionRecorded = subscription.Exists,
            PowerAutomateEndpointStored = endpoint.Exists,
            PowerAutomateEndpointLoaded = !string.IsNullOrWhiteSpace(_powerAutomateOptions.Value.EndpointUrl),
            SalesforceObjectRecorded = salesforce.Exists,
            LastTestStatusCode = last.StatusCode,
            LastTestReason = last.Reason
        });
    }

    public async Task<(int StatusCode, string Message, bool Created)> BootstrapAsync(CancellationToken cancellationToken)
    {
        var existing = await _store.InspectAsync(SetupSecretNames.SetupKey, cancellationToken).ConfigureAwait(false);
        if (!existing.Reachable)
        {
            return (503, "Key Vault is not reachable, so the setup key could not be created. Confirm this app's identity can write secrets, then try again.", false);
        }

        if (existing.Exists)
        {
            return (200, $"The setup key already exists. In Key Vault, open the secret named {SetupSecretNames.SetupKey} and paste it into this page. This page does not show the value.", false);
        }

        try
        {
            await _store.SetAsync(SetupSecretNames.SetupKey, SetupKeyGenerator.Create(), cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreUnavailableException)
        {
            return (503, "Key Vault did not accept the setup key. Confirm this app's identity can write secrets, then try again.", false);
        }

        return (200, $"A setup key was created. In Key Vault, open the secret named {SetupSecretNames.SetupKey} and paste it into this page. This page does not show the value.", true);
    }

    public async Task<(int StatusCode, string Message)> AuthorizeAsync(string? presentedKey, CancellationToken cancellationToken)
    {
        var existing = await _store.InspectAsync(SetupSecretNames.SetupKey, cancellationToken).ConfigureAwait(false);
        if (!existing.Reachable)
        {
            return (503, "Key Vault is not reachable, so the setup key could not be checked.");
        }

        if (!existing.Exists)
        {
            return (401, $"Create the setup key first, then paste Key Vault secret {SetupSecretNames.SetupKey}.");
        }

        string? expected;
        try
        {
            expected = await _store.ReadAsync(SetupSecretNames.SetupKey, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreUnavailableException)
        {
            return (503, "Key Vault is not reachable, so the setup key could not be checked.");
        }

        if (!SetupKeyComparer.EqualsSecret(expected, presentedKey))
        {
            return (401, $"The setup key was rejected. Paste Key Vault secret {SetupSecretNames.SetupKey}. It is not shown on this page.");
        }

        return (200, "");
    }

    public async Task<(int StatusCode, string Message)> SaveSigningKeyAsync(string? signingKey, CancellationToken cancellationToken)
    {
        var value = (signingKey ?? "").Trim();
        if (value.Length is < 8 or > 512)
        {
            return (400, "Enter the Calendly signing key. It was not stored.");
        }

        try
        {
            await _store.SetAsync(SigningSecretName(), value, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreUnavailableException)
        {
            return (503, "Key Vault did not store the Calendly signing key.");
        }

        return (200, $"The Calendly signing key is stored in {SigningSecretName()}. It is not shown again.");
    }

    public async Task<(int StatusCode, string Message, int? Length, string? FlowUpdate)> EnsureGatewayKeyAsync(
        string? powerAutomateToken,
        string? environment,
        string? flowId,
        CancellationToken cancellationToken)
    {
        var name = GatewaySecretName();
        var inspection = await _store.InspectAsync(name, cancellationToken).ConfigureAwait(false);
        if (!inspection.Reachable)
        {
            return (503, "Key Vault is not reachable, so the gateway key could not be saved.", null, null);
        }

        var created = false;
        if (!inspection.Exists)
        {
            try
            {
                await _store.SetAsync(name, SetupKeyGenerator.Create(), cancellationToken).ConfigureAwait(false);
            }
            catch (SecretStoreUnavailableException)
            {
                return (503, "Key Vault did not store the gateway key.", null, null);
            }

            inspection = await _store.InspectAsync(name, cancellationToken).ConfigureAwait(false);
            created = true;
        }

        var flowUpdate = "skipped";
        var flowMessage = $"Set the flow parameter WebhookGatewayKey to Key Vault secret {name}.";
        if (!string.IsNullOrWhiteSpace(powerAutomateToken) || !string.IsNullOrWhiteSpace(environment) || !string.IsNullOrWhiteSpace(flowId))
        {
            var update = await TryUpdateFlowParameterAsync(powerAutomateToken, environment, flowId, cancellationToken).ConfigureAwait(false);
            flowUpdate = update.Ok ? "updated" : "failed";
            flowMessage = update.Message;
        }

        var statusCode = flowUpdate == "failed" ? 400 : 200;
        var message = created
            ? $"A gateway key was created in {name}. Length {inspection.Length}. {flowMessage}"
            : $"A gateway key is already stored in {name}. Length {inspection.Length}. {flowMessage}";
        return (statusCode, message, inspection.Length, flowUpdate);
    }

    public async Task<(int StatusCode, string Message)> CreateCalendlySubscriptionAsync(
        string? personalAccessToken,
        string webhookUrl,
        CancellationToken cancellationToken)
    {
        if (!TryBearer(personalAccessToken, out var token, out var tokenError))
        {
            return (400, tokenError);
        }

        var signingKey = await _store.ReadAsync(SigningSecretName(), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(signingKey))
        {
            return (400, "Save the Calendly signing key before creating the subscription.");
        }

        var (meStatus, meBody) = await SendAsync(HttpMethod.Get, CalendlySubscriptionLogic.UsersMe, null, token, cancellationToken).ConfigureAwait(false);
        if (meStatus == 401)
        {
            return (400, "Calendly rejected the personal access token. It was not stored.");
        }

        var organization = "";
        var user = "";
        var identityError = "";
        var identityOk = meStatus is >= 200 and <= 299
            && CalendlySubscriptionLogic.TryReadIdentity(meBody, out organization, out user, out identityError);
        if (!identityOk)
        {
            var detail = CalendlySubscriptionLogic.ReadError(meBody, token, signingKey);
            var message = string.IsNullOrWhiteSpace(detail) ? identityError : detail;
            if (string.IsNullOrWhiteSpace(message))
            {
                message = $"Calendly returned HTTP {meStatus} for the current user.";
            }

            return (400, message);
        }

        var organizationCall = await CreateSubscriptionAsync(
            CalendlySubscriptionLogic.OrganizationBody(webhookUrl, organization, signingKey),
            token,
            signingKey,
            cancellationToken).ConfigureAwait(false);
        var outcome = organizationCall;
        if (!organizationCall.Outcome.Ok && organizationCall.StatusCode == 403)
        {
            var userCall = await CreateSubscriptionAsync(
                CalendlySubscriptionLogic.UserBody(webhookUrl, organization, user, signingKey),
                token,
                signingKey,
                cancellationToken).ConfigureAwait(false);
            if (!userCall.Outcome.Ok && userCall.Outcome.Message.Length > 0)
            {
                var explained = userCall.Outcome with
                {
                    Message = "Organization scope was denied, and the user-scope subscription also failed. " + userCall.Outcome.Message
                };
                outcome = (explained, userCall.StatusCode);
            }
            else
            {
                outcome = userCall;
            }
        }

        if (!outcome.Outcome.Ok)
        {
            return (400, outcome.Outcome.Message);
        }

        try
        {
            await _store.SetAsync(SetupSecretNames.CalendlySubscriptionRecorded, "yes", cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreUnavailableException)
        {
            return (200, outcome.Outcome.Message + " The subscription exists, but this app could not record that fact in Key Vault.");
        }

        return (200, outcome.Outcome.Message);
    }

    public async Task<(int StatusCode, string Message)> SaveEndpointAsync(string? endpointUrl, CancellationToken cancellationToken)
    {
        if (!PublicUrlRules.TryNormalizeHttpsUrl(endpointUrl, out var url, out var error))
        {
            return (400, error);
        }

        try
        {
            await _store.SetAsync(SetupSecretNames.EndpointUrl, url, cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreUnavailableException)
        {
            return (503, "Key Vault did not store the Power Automate trigger URL.");
        }

        _powerAutomateOptions.Value.EndpointUrl = url;
        var refresh = await _refresher.RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (refresh == ReferenceRefreshResult.Refreshed)
        {
            return (200, "The trigger URL is stored in Key Vault and the app was asked to reload that reference. It is not shown again.");
        }

        var restarted = await _refresher.RestartAsync(CancellationToken.None).ConfigureAwait(false);
        if (restarted)
        {
            return (200, "The trigger URL is stored in Key Vault. The app is restarting so the reference reloads. It is not shown again. Reload this page in a minute.");
        }

        return (200, "The trigger URL is stored in Key Vault and this running app has loaded it. It is not shown again. Restart the Function App if another instance still has the previous URL.");
    }

    public async Task<(int StatusCode, string Message)> EnsureSalesforceObjectAsync(
        string? instanceUrl,
        string? accessToken,
        CancellationToken cancellationToken)
    {
        if (!PublicUrlRules.TryNormalizeSalesforceInstance(instanceUrl, out var instance, out var instanceError))
        {
            return (400, instanceError);
        }

        if (!TryBearer(accessToken, out var token, out var tokenError))
        {
            return (400, "Paste a Salesforce access token. It is used once and is not stored.");
        }

        var (objectStatus, objectBody) = await SendAsync(HttpMethod.Get, SalesforceMetadataPlan.SObject(instance), null, token, cancellationToken).ConfigureAwait(false);
        if (objectStatus is 401 or 403)
        {
            return (400, "Salesforce rejected the access token or it cannot read Integration_Event__c. The token was not stored.");
        }

        var objectCreated = false;
        if (objectStatus == 404)
        {
            var (createStatus, createBody) = await SendAsync(
                HttpMethod.Post,
                SalesforceMetadataPlan.ToolingCustomObject(instance),
                SalesforceMetadataPlan.ObjectBody(),
                token,
                cancellationToken).ConfigureAwait(false);
            if (createStatus is < 200 or > 299 && !SalesforceMetadataPlan.AlreadyExists(createStatus, createBody))
            {
                return (400, SalesforceFailure(createStatus, createBody, token, "Salesforce could not create Integration_Event__c."));
            }

            objectCreated = createStatus is >= 200 and <= 299;
        }
        else if (objectStatus is < 200 or > 299)
        {
            return (400, SalesforceFailure(objectStatus, objectBody, token, "Salesforce could not be checked."));
        }

        var (describeStatus, describeBody) = await SendAsync(HttpMethod.Get, SalesforceMetadataPlan.Describe(instance), null, token, cancellationToken).ConfigureAwait(false);
        var describeError = "";
        IReadOnlyList<string> existing = [];
        var described = describeStatus is >= 200 and <= 299
            && SalesforceMetadataPlan.TryReadFieldNames(describeBody, out existing, out describeError);
        if (!described)
        {
            var fallback = string.IsNullOrWhiteSpace(describeError) ? "Salesforce did not return the fields on Integration_Event__c." : describeError;
            return (400, describeStatus is >= 200 and <= 299 ? fallback : SalesforceFailure(describeStatus, describeBody, token, fallback));
        }

        var created = new List<string>();
        foreach (var field in SalesforceMetadataPlan.Missing(existing))
        {
            var (fieldStatus, fieldBody) = await SendAsync(
                HttpMethod.Post,
                SalesforceMetadataPlan.ToolingCustomField(instance),
                SalesforceMetadataPlan.FieldBody(field),
                token,
                cancellationToken).ConfigureAwait(false);
            if (fieldStatus is >= 200 and <= 299)
            {
                created.Add(field.ApiName);
                continue;
            }

            if (SalesforceMetadataPlan.AlreadyExists(fieldStatus, fieldBody))
            {
                continue;
            }

            return (400, SalesforceFailure(fieldStatus, fieldBody, token, $"Salesforce could not create {field.ApiName}."));
        }

        try
        {
            await _store.SetAsync(SetupSecretNames.SalesforceObjectRecorded, "yes", cancellationToken).ConfigureAwait(false);
        }
        catch (SecretStoreUnavailableException)
        {
            return (200, SalesforceMetadataPlan.ReadyMessage(created, objectCreated) + " The object is ready, but this app could not record that fact in Key Vault.");
        }

        return (200, SalesforceMetadataPlan.ReadyMessage(created, objectCreated) + " The Power Automate Salesforce connection still needs an interactive login. Point Get, Update, and Create at Integration_Event__c fields External_Id__c, Subject__c, Invitee_Name__c, Invitee_Email__c, Start__c, End__c, Source__c, and Correlation_Id__c.");
    }

    public async Task<(int StatusCode, int WebhookStatus, string? Reason, string Interpretation, string? CorrelationId)> SendTestAsync(CancellationToken cancellationToken)
    {
        var signingKey = await _store.ReadAsync(SigningSecretName(), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(signingKey))
        {
            return (400, 0, null, "Save the Calendly signing key before sending a signed sample.", null);
        }

        var body = CalendlySampleSigner.LoadInviteeCreated();
        var timestamp = _clock.UtcNow.ToUnixTimeSeconds();
        var header = CalendlySampleSigner.SignatureHeader(body, signingKey, timestamp);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Calendly-Webhook-Signature"] = header,
            ["Content-Type"] = "application/json"
        };
        var result = await _ingress.HandleAsync("calendly", body, headers, cancellationToken).ConfigureAwait(false);
        WebhookTestInterpretation.TryReadOutcome(result.Body, out var reason, out var correlationId);
        var interpretation = WebhookTestInterpretation.Interpret(result.StatusCode, reason);
        _tests.Record(result.StatusCode, reason);
        _logger.LogInformation("Setup test completed. WebhookStatus={WebhookStatus} Reason={Reason}", result.StatusCode, reason);
        return (200, result.StatusCode, reason, interpretation, correlationId);
    }

    private async Task<(bool Ok, string Message)> TryUpdateFlowParameterAsync(
        string? token,
        string? environment,
        string? flowId,
        CancellationToken cancellationToken)
    {
        if (!TryBearer(token, out var bearer, out var tokenError))
        {
            return (false, string.IsNullOrWhiteSpace(token)
                ? "To set WebhookGatewayKey from here, paste the Power Automate access token, environment id, and flow id. The token is not stored."
                : tokenError);
        }

        if (!PowerAutomateParameterPatch.TryBuildFlowUri(environment, flowId, out var uri, out var uriError) || uri is null)
        {
            return (false, uriError);
        }

        var gatewayKey = await _store.ReadAsync(GatewaySecretName(), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(gatewayKey))
        {
            return (false, "The gateway key is not available to copy into the flow.");
        }

        var (status, body) = await SendAsync(HttpMethod.Get, uri, null, bearer, cancellationToken).ConfigureAwait(false);
        if (status is < 200 or > 299)
        {
            return (false, PowerAutomateParameterPatch.DescribeFailure(status, body, bearer, gatewayKey));
        }

        var patch = PowerAutomateParameterPatch.TrySetGatewayKey(body, gatewayKey);
        if (!patch.Ok || !patch.Changed)
        {
            return (patch.Ok, patch.Message);
        }

        var (updateStatus, updateBody) = await SendAsync(HttpMethod.Put, uri, patch.Payload, bearer, cancellationToken).ConfigureAwait(false);
        if (updateStatus is < 200 or > 299)
        {
            return (false, PowerAutomateParameterPatch.DescribeFailure(updateStatus, updateBody, bearer, gatewayKey));
        }

        return (true, "The flow parameter WebhookGatewayKey was updated from the gateway key. The value was not shown here.");
    }

    private async Task<(CalendlyCallOutcome Outcome, int StatusCode)> CreateSubscriptionAsync(
        string json,
        string token,
        string signingKey,
        CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(HttpMethod.Post, CalendlySubscriptionLogic.WebhookSubscriptions, json, token, cancellationToken).ConfigureAwait(false);
        return (CalendlySubscriptionLogic.Interpret(status, body, token, signingKey), status);
    }

    private async Task<(int Status, string Body)> SendAsync(
        HttpMethod method,
        Uri url,
        string? json,
        string bearer,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("setup-outbound");
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var responseBody = response.Content is null ? "" : await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Setup outbound call finished. Host={Host} StatusCode={StatusCode}", url.Host, (int)response.StatusCode);
        return ((int)response.StatusCode, responseBody);
    }

    private static string SalesforceFailure(int statusCode, string body, string token, string fallback)
    {
        var detail = SalesforceMetadataPlan.SummarizeError(body, token);
        return string.IsNullOrWhiteSpace(detail)
            ? $"{fallback} Salesforce returned HTTP {statusCode}. The token was not stored."
            : $"{fallback} {detail} The token was not stored.";
    }

    private static bool TryBearer(string? token, out string bearer, out string error)
    {
        bearer = (token ?? "").Trim();
        if (bearer.Length == 0)
        {
            error = "Paste a Calendly personal access token. It is used once and is not stored.";
            return false;
        }

        if (bearer.Length > 8000 || bearer.Any(char.IsWhiteSpace))
        {
            error = "That token is not valid. It was not stored.";
            return false;
        }

        error = "";
        return true;
    }

    private string SigningSecretName()
    {
        if (_webhookOptions.Value.Providers.TryGetValue("calendly", out var provider)
            && !string.IsNullOrWhiteSpace(provider.SigningSecretName))
        {
            return provider.SigningSecretName;
        }

        return SetupSecretNames.CalendlySigningKey;
    }

    private string GatewaySecretName()
    {
        return string.IsNullOrWhiteSpace(_powerAutomateOptions.Value.GatewayKeySecretName)
            ? SetupSecretNames.GatewayKey
            : _powerAutomateOptions.Value.GatewayKeySecretName;
    }
}
