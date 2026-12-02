using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;

namespace WebhookGateway.Setup;

public sealed class SetupFunction
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SetupWizardService _wizard;
    private readonly ILogger<SetupFunction> _logger;

    public SetupFunction(SetupWizardService wizard, ILogger<SetupFunction> logger)
    {
        _wizard = wizard;
        _logger = logger;
    }

    [Function("SetupPage")]
    public async Task<HttpResponseData> Page(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "setup")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        var response = request.CreateResponse(HttpStatusCode.OK);
        response.Headers.Add("Content-Type", "text/html; charset=utf-8");
        response.Headers.Add("Cache-Control", "no-store");
        response.Headers.Add("X-Content-Type-Options", "nosniff");
        await response.WriteStringAsync(SetupPage.Html, cancellationToken).ConfigureAwait(false);
        return response;
    }

    [Function("SetupBootstrap")]
    public Task<HttpResponseData> Bootstrap(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/bootstrap")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAsync(request, "bootstrap", async () =>
        {
            var result = await _wizard.BootstrapAsync(cancellationToken).ConfigureAwait(false);
            return (result.StatusCode, new { ok = result.StatusCode == 200, message = result.Message, secretName = SetupSecretNames.SetupKey, created = result.Created });
        }, cancellationToken);
    }

    [Function("SetupStatus")]
    public Task<HttpResponseData> Status(
        [HttpTrigger(AuthorizationLevel.Anonymous, "get", Route = "api/setup/status")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "status", async () =>
        {
            var report = await _wizard.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            return (200, (object)report);
        }, cancellationToken);
    }

    [Function("SetupSigningKey")]
    public Task<HttpResponseData> SigningKey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/calendly-signing-key")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "calendly-signing-key", async () =>
        {
            using var body = await ReadJsonAsync(request, cancellationToken).ConfigureAwait(false);
            var result = await _wizard.SaveSigningKeyAsync(StringValue(body, "signingKey"), cancellationToken).ConfigureAwait(false);
            return (result.StatusCode, new { ok = result.StatusCode == 200, message = result.Message, secretName = SetupSecretNames.CalendlySigningKey });
        }, cancellationToken);
    }

    [Function("SetupGatewayKey")]
    public Task<HttpResponseData> GatewayKey(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/gateway-key")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "gateway-key", async () =>
        {
            using var body = await ReadJsonAsync(request, cancellationToken).ConfigureAwait(false);
            var result = await _wizard.EnsureGatewayKeyAsync(
                StringValue(body, "powerAutomateToken"),
                StringValue(body, "environment"),
                StringValue(body, "flowId"),
                cancellationToken).ConfigureAwait(false);
            return (result.StatusCode, new
            {
                ok = result.StatusCode == 200,
                message = result.Message,
                secretName = SetupSecretNames.GatewayKey,
                length = result.Length,
                flowParameter = "WebhookGatewayKey",
                flowUpdate = result.FlowUpdate
            });
        }, cancellationToken);
    }

    [Function("SetupCalendlySubscription")]
    public Task<HttpResponseData> CalendlySubscription(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/calendly-subscription")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "calendly-subscription", async () =>
        {
            using var body = await ReadJsonAsync(request, cancellationToken).ConfigureAwait(false);
            var webhookUrl = PublicUrlRules.WebhookUrl(
                request.Url.Scheme,
                string.IsNullOrWhiteSpace(request.Url.Authority) ? Header(request, "Host") : request.Url.Authority,
                Header(request, "X-Forwarded-Proto"));
            var result = await _wizard.CreateCalendlySubscriptionAsync(StringValue(body, "personalAccessToken"), webhookUrl, cancellationToken).ConfigureAwait(false);
            return (result.StatusCode, new { ok = result.StatusCode == 200, message = result.Message });
        }, cancellationToken);
    }

    [Function("SetupPowerAutomateEndpoint")]
    public Task<HttpResponseData> Endpoint(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/power-automate-endpoint")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "power-automate-endpoint", async () =>
        {
            using var body = await ReadJsonAsync(request, cancellationToken).ConfigureAwait(false);
            var result = await _wizard.SaveEndpointAsync(StringValue(body, "endpointUrl"), cancellationToken).ConfigureAwait(false);
            return (result.StatusCode, new { ok = result.StatusCode == 200, message = result.Message, secretName = SetupSecretNames.EndpointUrl });
        }, cancellationToken);
    }

    [Function("SetupSalesforce")]
    public Task<HttpResponseData> Salesforce(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/salesforce")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "salesforce", async () =>
        {
            using var body = await ReadJsonAsync(request, cancellationToken).ConfigureAwait(false);
            var result = await _wizard.EnsureSalesforceObjectAsync(StringValue(body, "instanceUrl"), StringValue(body, "accessToken"), cancellationToken).ConfigureAwait(false);
            return (result.StatusCode, new { ok = result.StatusCode == 200, message = result.Message });
        }, cancellationToken);
    }

    [Function("SetupTest")]
    public Task<HttpResponseData> Test(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/setup/test")] HttpRequestData request,
        CancellationToken cancellationToken)
    {
        return RunAuthorizedAsync(request, "test", async () =>
        {
            var result = await _wizard.SendTestAsync(cancellationToken).ConfigureAwait(false);
            if (result.StatusCode != 200)
            {
                return (result.StatusCode, (object)new { ok = false, message = result.Interpretation });
            }

            return (200, new
            {
                ok = true,
                webhookStatus = result.WebhookStatus,
                reason = result.Reason,
                interpretation = result.Interpretation,
                correlationId = result.CorrelationId
            });
        }, cancellationToken);
    }

    private async Task<HttpResponseData> RunAuthorizedAsync(
        HttpRequestData request,
        string action,
        Func<Task<(int StatusCode, object Body)>> work,
        CancellationToken cancellationToken)
    {
        var auth = await _wizard.AuthorizeAsync(Header(request, SetupSecretNames.HeaderName), cancellationToken).ConfigureAwait(false);
        if (auth.StatusCode != 200)
        {
            return await JsonAsync(request, auth.StatusCode, new { ok = false, message = auth.Message }, cancellationToken).ConfigureAwait(false);
        }

        return await RunAsync(request, action, work, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseData> RunAsync(
        HttpRequestData request,
        string action,
        Func<Task<(int StatusCode, object Body)>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await work().ConfigureAwait(false);
            _logger.LogInformation("Setup action completed. Action={Action} StatusCode={StatusCode}", action, result.StatusCode);
            return await JsonAsync(request, result.StatusCode, result.Body, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return await JsonAsync(request, 400, new { ok = false, message = "The form data was not valid JSON." }, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return await JsonAsync(request, 413, new { ok = false, message = "That form was too large." }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError("Setup action failed. Action={Action} ExceptionType={ExceptionType}", action, ex.GetType().Name);
            return await JsonAsync(request, 500, new { ok = false, message = "That step failed before it finished." }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpRequestData request, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(request.Body);
        var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        if (text.Length > 32768)
        {
            throw new InvalidOperationException("body");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return JsonDocument.Parse("{}");
        }

        return JsonDocument.Parse(text);
    }

    private static string? StringValue(JsonDocument? document, string name)
    {
        if (document is null || !document.RootElement.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return property.GetString();
    }

    private static string? Header(HttpRequestData request, string name)
    {
        return request.Headers.TryGetValues(name, out var values) ? string.Join(",", values) : null;
    }

    private static async Task<HttpResponseData> JsonAsync(HttpRequestData request, int statusCode, object body, CancellationToken cancellationToken)
    {
        var response = request.CreateResponse((HttpStatusCode)statusCode);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        response.Headers.Add("Cache-Control", "no-store");
        await response.WriteStringAsync(JsonSerializer.Serialize(body, JsonOptions), cancellationToken).ConfigureAwait(false);
        return response;
    }
}
