using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;
using WebhookGateway.Security;

namespace WebhookGateway.Forwarding;

public sealed class PowerAutomateForwarder : IPowerAutomateForwarder
{
    public const string CorrelationHeaderName = "X-Correlation-Id";
    public const string GatewayKeyHeaderName = "X-Webhook-Gateway-Key";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptions<PowerAutomateOptions> _options;
    private readonly ISecretProvider _secrets;
    private readonly ILogger<PowerAutomateForwarder> _logger;

    public PowerAutomateForwarder(
        IHttpClientFactory httpClientFactory,
        IOptions<PowerAutomateOptions> options,
        ISecretProvider secrets,
        ILogger<PowerAutomateForwarder> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _secrets = secrets;
        _logger = logger;
    }

    public async Task<ForwardResult> ForwardAsync(
        ReadOnlyMemory<byte> jsonBody,
        string correlationId,
        CancellationToken cancellationToken)
    {
        var settings = _options.Value;
        if (string.IsNullOrWhiteSpace(settings.EndpointUrl))
        {
            throw new SecretUnavailableException();
        }

        var gatewayKey = await _secrets.GetAsync(
            new SecretRequest(SecretKind.GatewayKey, settings.GatewayKeySecretName, settings.GatewayKey),
            cancellationToken).ConfigureAwait(false);

        var client = _httpClientFactory.CreateClient("power-automate");
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.EndpointUrl);
        request.Headers.TryAddWithoutValidation(CorrelationHeaderName, correlationId);
        request.Headers.TryAddWithoutValidation(GatewayKeyHeaderName, gatewayKey);
        var content = new ByteArrayContent(jsonBody.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Content = content;

        try
        {
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if ((status >= 200 && status <= 299))
            {
                return new ForwardResult(true, false, status);
            }

            _logger.LogWarning("Power Automate returned a non-success status. UpstreamStatus={UpstreamStatus} CorrelationId={CorrelationId}", status, correlationId);
            return new ForwardResult(false, false, status);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Power Automate request timed out. CorrelationId={CorrelationId}", correlationId);
            return new ForwardResult(false, true, null);
        }
    }
}
