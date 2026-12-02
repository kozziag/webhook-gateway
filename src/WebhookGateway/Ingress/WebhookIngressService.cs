using System.Text.Json;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;
using WebhookGateway.Forwarding;
using WebhookGateway.Http;
using WebhookGateway.Idempotency;
using WebhookGateway.Providers;
using WebhookGateway.Security;
using WebhookGateway.Time;

namespace WebhookGateway.Ingress;

public sealed class WebhookIngressService
{
    private readonly WebhookProviderRegistry _registry;
    private readonly ISecretProvider _secrets;
    private readonly IOptions<WebhookOptions> _webhookOptions;
    private readonly IOptions<PowerAutomateOptions> _powerAutomateOptions;
    private readonly IIdempotencyStore _idempotency;
    private readonly IPowerAutomateForwarder _forwarder;
    private readonly IClock _clock;
    private readonly ILogger<WebhookIngressService> _logger;

    public WebhookIngressService(
        WebhookProviderRegistry registry,
        ISecretProvider secrets,
        IOptions<WebhookOptions> webhookOptions,
        IOptions<PowerAutomateOptions> powerAutomateOptions,
        IIdempotencyStore idempotency,
        IPowerAutomateForwarder forwarder,
        IClock clock,
        ILogger<WebhookIngressService> logger)
    {
        _registry = registry;
        _secrets = secrets;
        _webhookOptions = webhookOptions;
        _powerAutomateOptions = powerAutomateOptions;
        _idempotency = idempotency;
        _forwarder = forwarder;
        _clock = clock;
        _logger = logger;
    }

    public async Task<WebhookHttpResult> HandleAsync(
        string providerName,
        ReadOnlyMemory<byte> rawBody,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        var correlationId = Guid.NewGuid().ToString("D");
        var receivedAt = _clock.UtcNow;

        if (!_registry.TryGet(providerName, out var provider))
        {
            return LogAndReturn(correlationId, providerName, 401, "rejected", "unknown_provider");
        }

        var options = _webhookOptions.Value;
        if (rawBody.Length > Math.Max(1, options.MaxBodyBytes))
        {
            return LogAndReturn(correlationId, provider.Name, 413, "rejected", "payload_too_large");
        }

        options.Providers.TryGetValue(provider.Name, out var providerOptions);
        var secretName = string.IsNullOrWhiteSpace(providerOptions?.SigningSecretName)
            ? $"webhooks--{provider.Name}--signing-key"
            : providerOptions!.SigningSecretName;

        string signingKey;
        try
        {
            signingKey = await _secrets.GetAsync(
                new SecretRequest(SecretKind.ProviderSigningKey, secretName, providerOptions?.SigningKey),
                cancellationToken).ConfigureAwait(false);
        }
        catch (SecretUnavailableException)
        {
            return LogAndReturn(correlationId, provider.Name, 500, "failed", "not_configured");
        }

        var header = GetHeader(headers, provider.SignatureHeaderName);
        var validation = provider.Validate(
            rawBody,
            header,
            signingKey,
            providerOptions?.TimestampToleranceSeconds ?? 180,
            providerOptions?.FutureSkewSeconds ?? 60,
            receivedAt);

        if (!validation.IsValid)
        {
            return LogAndReturn(correlationId, provider.Name, validation.StatusCode, "rejected", validation.Reason);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            return LogAndReturn(correlationId, provider.Name, 400, "rejected", "malformed_payload");
        }

        using (document)
        {
            if (!provider.TryExtract(document.RootElement, out var extracted))
            {
                return LogAndReturn(correlationId, provider.Name, 400, "rejected", "malformed_payload");
            }

            var powerAutomate = _powerAutomateOptions.Value;
            if (string.IsNullOrWhiteSpace(powerAutomate.EndpointUrl))
            {
                return LogAndReturn(correlationId, provider.Name, 500, "failed", "not_configured");
            }

            try
            {
                await _secrets.GetAsync(
                    new SecretRequest(SecretKind.GatewayKey, powerAutomate.GatewayKeySecretName, powerAutomate.GatewayKey),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (SecretUnavailableException)
            {
                return LogAndReturn(correlationId, provider.Name, 500, "failed", "not_configured");
            }

            var window = TimeSpan.FromSeconds(Math.Max(1, options.InFlightWindowSeconds));
            var claim = await _idempotency.TryClaimAsync(
                provider.Name,
                extracted.IdempotencyKey,
                correlationId,
                window,
                cancellationToken).ConfigureAwait(false);

            if (claim == IdempotencyClaimOutcome.AlreadySucceeded)
            {
                return LogAndReturn(correlationId, provider.Name, 200, "duplicate", "duplicate");
            }

            if (claim == IdempotencyClaimOutcome.InProgress)
            {
                return LogAndReturn(correlationId, provider.Name, 409, "in_progress", "in_progress");
            }

            var envelope = EnvelopeWriter.Write(
                provider.Name,
                extracted.EventType,
                correlationId,
                receivedAt,
                extracted.IdempotencyKey,
                document.RootElement);

            try
            {
                var forwarded = await _forwarder.ForwardAsync(envelope, correlationId, cancellationToken).ConfigureAwait(false);
                if (forwarded.Succeeded)
                {
                    await _idempotency.CompleteAsync(provider.Name, extracted.IdempotencyKey, IdempotencyStatus.Succeeded, cancellationToken).ConfigureAwait(false);
                    return LogAndReturn(correlationId, provider.Name, 200, "accepted", "accepted");
                }

                await _idempotency.CompleteAsync(provider.Name, extracted.IdempotencyKey, IdempotencyStatus.Failed, cancellationToken).ConfigureAwait(false);
                if (forwarded.TimedOut)
                {
                    return LogAndReturn(correlationId, provider.Name, 504, "failed", "upstream_timeout", null);
                }

                return LogAndReturn(correlationId, provider.Name, 502, "failed", "upstream_failure", forwarded.StatusCode);
            }
            catch (SecretUnavailableException)
            {
                await _idempotency.CompleteAsync(provider.Name, extracted.IdempotencyKey, IdempotencyStatus.Failed, cancellationToken).ConfigureAwait(false);
                return LogAndReturn(correlationId, provider.Name, 500, "failed", "not_configured");
            }
            catch (HttpRequestException)
            {
                await _idempotency.CompleteAsync(provider.Name, extracted.IdempotencyKey, IdempotencyStatus.Failed, cancellationToken).ConfigureAwait(false);
                return LogAndReturn(correlationId, provider.Name, 502, "failed", "upstream_failure");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || cancellationToken.IsCancellationRequested)
            {
                _logger.LogError("Webhook forwarding failed. ExceptionType={ExceptionType} CorrelationId={CorrelationId}", ex.GetType().Name, correlationId);
                await _idempotency.CompleteAsync(provider.Name, extracted.IdempotencyKey, IdempotencyStatus.Failed, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                return LogAndReturn(correlationId, provider.Name, 500, "failed", "internal_error");
            }
        }
    }

    private WebhookHttpResult LogAndReturn(
        string correlationId,
        string provider,
        int statusCode,
        string status,
        string reason,
        int? upstreamStatus = null)
    {
        _logger.LogInformation(
            "Webhook outcome. Provider={Provider} CorrelationId={CorrelationId} StatusCode={StatusCode} Reason={Reason}",
            provider,
            correlationId,
            statusCode,
            reason);

        return new WebhookHttpResult(statusCode, ResponseJson.Create(correlationId, status, reason, upstreamStatus));
    }

    private static string? GetHeader(IReadOnlyDictionary<string, string> headers, string name)
    {
        foreach (var header in headers)
        {
            if (header.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value;
            }
        }

        return null;
    }
}
