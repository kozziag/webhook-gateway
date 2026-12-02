using System.Net;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using WebhookGateway.Http;
using WebhookGateway.Ingress;

namespace WebhookGateway.Functions;

public sealed class WebhookFunction
{
    private readonly WebhookIngressService _ingress;
    private readonly ILogger<WebhookFunction> _logger;

    public WebhookFunction(WebhookIngressService ingress, ILogger<WebhookFunction> logger)
    {
        _ingress = ingress;
        _logger = logger;
    }

    [Function("Webhook")]
    public async Task<HttpResponseData> Run(
        [HttpTrigger(AuthorizationLevel.Anonymous, "post", Route = "api/webhooks/{provider}")] HttpRequestData request,
        string provider,
        CancellationToken cancellationToken)
    {
        try
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in request.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }

            var result = await _ingress.HandleAsync(provider, buffer.ToArray(), headers, cancellationToken).ConfigureAwait(false);
            return await WriteAsync(request, result, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            var correlationId = Guid.NewGuid().ToString("D");
            _logger.LogError("Unhandled webhook failure. ExceptionType={ExceptionType} CorrelationId={CorrelationId}", ex.GetType().Name, correlationId);
            return await WriteAsync(
                request,
                new WebhookHttpResult(500, ResponseJson.Create(correlationId, "failed", "internal_error")),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<HttpResponseData> WriteAsync(HttpRequestData request, WebhookHttpResult result, CancellationToken cancellationToken)
    {
        var response = request.CreateResponse((HttpStatusCode)result.StatusCode);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        await response.WriteStringAsync(result.Body, cancellationToken).ConfigureAwait(false);
        return response;
    }
}
