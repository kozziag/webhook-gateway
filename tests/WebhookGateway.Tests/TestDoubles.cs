using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WebhookGateway.Configuration;
using WebhookGateway.Forwarding;
using WebhookGateway.Idempotency;
using WebhookGateway.Ingress;
using WebhookGateway.Providers;
using WebhookGateway.Security;
using WebhookGateway.Time;

namespace WebhookGateway.Tests;

internal static class CalendlySigner
{
    public const string TestKey = "test-signing-key";

    public static readonly byte[] KnownBody = Encoding.UTF8.GetBytes(
        """{"event":"invitee.created","payload":{"uri":"https://api.calendly.com/scheduled_events/EVENT/invitees/INVITEE","email":"test@example.com"}}""");

    public const long KnownTimestamp = 1700000000;

    public const string KnownSignature = "f70956ddfb2e9b47e03eced85402fd58ccd5e226d2dba0131c5816c45dca48d9";

    public static string Sign(string key, long timestamp, byte[] body)
    {
        var hash = CalendlyWebhookProvider.ComputeHash(key, timestamp.ToString(), body);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Header(string key, long timestamp, byte[] body)
    {
        return $"t={timestamp},v1={Sign(key, timestamp, body)}";
    }
}

internal sealed class FixedClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.FromUnixTimeSeconds(CalendlySigner.KnownTimestamp);
}

internal sealed class StaticSecrets : ISecretProvider
{
    public string? SigningKey { get; set; } = CalendlySigner.TestKey;

    public string? GatewayKey { get; set; } = "gateway-key";

    public int Calls { get; private set; }

    public Task<string> GetAsync(SecretRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        var value = request.Kind == SecretKind.GatewayKey ? GatewayKey : SigningKey;
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new SecretUnavailableException();
        }

        return Task.FromResult(value);
    }

    public void Invalidate(string secretName)
    {
    }
}

internal sealed class ScriptedStore : IIdempotencyStore
{
    public Queue<IdempotencyClaimOutcome> Outcomes { get; } = new();

    public List<string> Completions { get; } = new();

    public int ClaimCalls { get; private set; }

    public Task<IdempotencyClaimOutcome> TryClaimAsync(
        string source,
        string idempotencyKey,
        string correlationId,
        TimeSpan inFlightWindow,
        CancellationToken cancellationToken)
    {
        ClaimCalls++;
        return Task.FromResult(Outcomes.Count == 0 ? IdempotencyClaimOutcome.Claimed : Outcomes.Dequeue());
    }

    public Task CompleteAsync(string source, string idempotencyKey, string status, CancellationToken cancellationToken)
    {
        Completions.Add(status);
        return Task.CompletedTask;
    }
}

internal sealed class ScriptedForwarder : IPowerAutomateForwarder
{
    public int Calls { get; private set; }

    public byte[]? LastBody { get; private set; }

    public ForwardResult Result { get; set; } = new(true, false, 200);

    public Exception? Exception { get; set; }

    public Task<ForwardResult> ForwardAsync(ReadOnlyMemory<byte> jsonBody, string correlationId, CancellationToken cancellationToken)
    {
        Calls++;
        LastBody = jsonBody.ToArray();
        if (Exception is not null)
        {
            throw Exception;
        }

        return Task.FromResult(Result);
    }
}

internal static class IngressFactory
{
    public static WebhookIngressService Create(
        StaticSecrets secrets,
        ScriptedStore store,
        ScriptedForwarder forwarder,
        FixedClock clock,
        int maxBodyBytes = 262144)
    {
        var webhook = Options.Create(new WebhookOptions
        {
            MaxBodyBytes = maxBodyBytes,
            InFlightWindowSeconds = 30,
            Providers = new Dictionary<string, ProviderOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["calendly"] = new()
                {
                    SigningSecretName = "webhooks--calendly--signing-key",
                    SigningKey = CalendlySigner.TestKey,
                    TimestampToleranceSeconds = 180,
                    FutureSkewSeconds = 60
                }
            }
        });
        var powerAutomate = Options.Create(new PowerAutomateOptions
        {
            EndpointUrl = "https://example.test/flows",
            GatewayKey = "gateway-key",
            TimeoutSeconds = 12
        });

        return new WebhookIngressService(
            new WebhookProviderRegistry([new CalendlyWebhookProvider()]),
            secrets,
            webhook,
            powerAutomate,
            store,
            forwarder,
            clock,
            NullLogger<WebhookIngressService>.Instance);
    }
}
