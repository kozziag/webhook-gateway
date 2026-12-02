using System.Text.Json;
using WebhookGateway.Forwarding;
using WebhookGateway.Idempotency;

namespace WebhookGateway.Tests;

public class IdempotencyEvaluatorTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    [Fact]
    public void EmptyStatus_IsClaimed()
    {
        Assert.Equal(IdempotencyClaimOutcome.Claimed, IdempotencyEvaluator.Evaluate(null, Now, Now, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void Succeeded_IsDuplicate()
    {
        Assert.Equal(IdempotencyClaimOutcome.AlreadySucceeded, IdempotencyEvaluator.Evaluate(IdempotencyStatus.Succeeded, Now, Now, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void Failed_CanBeReclaimed()
    {
        Assert.Equal(IdempotencyClaimOutcome.Claimed, IdempotencyEvaluator.Evaluate(IdempotencyStatus.Failed, Now, Now, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void FreshProcessing_IsInProgress()
    {
        Assert.Equal(IdempotencyClaimOutcome.InProgress, IdempotencyEvaluator.Evaluate(IdempotencyStatus.Processing, Now, Now.AddSeconds(29), TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void ExpiredProcessing_CanBeReclaimed()
    {
        Assert.Equal(IdempotencyClaimOutcome.Claimed, IdempotencyEvaluator.Evaluate(IdempotencyStatus.Processing, Now, Now.AddSeconds(30), TimeSpan.FromSeconds(30)));
    }
}

public class WebhookIngressServiceTests
{
    [Fact]
    public async Task ValidSignature_ForwardsEnvelopeAndMarksSucceeded()
    {
        var secrets = new StaticSecrets();
        var store = new ScriptedStore();
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(secrets, store, forwarder, new FixedClock());

        var result = await service.HandleAsync(
            "calendly",
            CalendlySigner.KnownBody,
            Headers(CalendlySigner.KnownSignature),
            CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        Assert.Contains("\"status\":\"accepted\"", result.Body);
        Assert.Equal(1, forwarder.Calls);
        Assert.Equal(IdempotencyStatus.Succeeded, Assert.Single(store.Completions));
        using var forwarded = JsonDocument.Parse(forwarder.LastBody);
        Assert.Equal("calendly", forwarded.RootElement.GetProperty("source").GetString());
        Assert.Equal("invitee.created", forwarded.RootElement.GetProperty("eventType").GetString());
        Assert.Equal("test@example.com", forwarded.RootElement.GetProperty("payload").GetProperty("payload").GetProperty("email").GetString());
    }

    [Fact]
    public async Task InvalidSignature_DoesNotForward()
    {
        var store = new ScriptedStore();
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(new StaticSecrets(), store, forwarder, new FixedClock());

        var result = await service.HandleAsync("calendly", CalendlySigner.KnownBody, Headers("0000000000000000000000000000000000000000000000000000000000000000"), CancellationToken.None);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal(0, forwarder.Calls);
        Assert.Equal(0, store.ClaimCalls);
    }

    [Fact]
    public async Task UnknownProvider_DoesNotReadSecrets()
    {
        var secrets = new StaticSecrets();
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(secrets, new ScriptedStore(), forwarder, new FixedClock());

        var result = await service.HandleAsync("stripe", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(401, result.StatusCode);
        Assert.Equal(0, secrets.Calls);
        Assert.Equal(0, forwarder.Calls);
    }

    [Fact]
    public async Task StaleTimestamp_Returns403()
    {
        var forwarder = new ScriptedForwarder();
        var clock = new FixedClock { UtcNow = DateTimeOffset.FromUnixTimeSeconds(CalendlySigner.KnownTimestamp + 181) };
        var service = IngressFactory.Create(new StaticSecrets(), new ScriptedStore(), forwarder, clock);

        var result = await service.HandleAsync("Calendly", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(403, result.StatusCode);
        Assert.Contains("stale_timestamp", result.Body);
        Assert.Equal(0, forwarder.Calls);
    }

    [Fact]
    public async Task MalformedJson_Returns400()
    {
        var body = "{not-json"u8.ToArray();
        var signature = CalendlySigner.Sign(CalendlySigner.TestKey, CalendlySigner.KnownTimestamp, body);
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(new StaticSecrets(), new ScriptedStore(), forwarder, new FixedClock());

        var result = await service.HandleAsync("calendly", body, Headers(signature), CancellationToken.None);

        Assert.Equal(400, result.StatusCode);
        Assert.Equal(0, forwarder.Calls);
    }

    [Fact]
    public async Task Duplicate_Returns200WithoutForwarding()
    {
        var store = new ScriptedStore();
        store.Outcomes.Enqueue(IdempotencyClaimOutcome.AlreadySucceeded);
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(new StaticSecrets(), store, forwarder, new FixedClock());

        var result = await service.HandleAsync("calendly", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(200, result.StatusCode);
        Assert.Contains("duplicate", result.Body);
        Assert.Equal(0, forwarder.Calls);
    }

    [Fact]
    public async Task InProgress_Returns409()
    {
        var store = new ScriptedStore();
        store.Outcomes.Enqueue(IdempotencyClaimOutcome.InProgress);
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(new StaticSecrets(), store, forwarder, new FixedClock());

        var result = await service.HandleAsync("calendly", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(409, result.StatusCode);
        Assert.Equal(0, forwarder.Calls);
    }

    [Fact]
    public async Task UpstreamFailure_Returns502AndMarksFailed()
    {
        var store = new ScriptedStore();
        var forwarder = new ScriptedForwarder { Result = new ForwardResult(false, false, 500) };
        var service = IngressFactory.Create(new StaticSecrets(), store, forwarder, new FixedClock());

        var result = await service.HandleAsync("calendly", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(502, result.StatusCode);
        Assert.Contains("\"upstreamStatus\":500", result.Body);
        Assert.Equal(IdempotencyStatus.Failed, Assert.Single(store.Completions));
    }

    [Fact]
    public async Task UpstreamTimeout_Returns504()
    {
        var store = new ScriptedStore();
        var forwarder = new ScriptedForwarder { Result = new ForwardResult(false, true, null) };
        var service = IngressFactory.Create(new StaticSecrets(), store, forwarder, new FixedClock());

        var result = await service.HandleAsync("calendly", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(504, result.StatusCode);
        Assert.Equal(IdempotencyStatus.Failed, Assert.Single(store.Completions));
    }

    [Fact]
    public async Task PayloadTooLarge_DoesNotValidateOrForward()
    {
        var secrets = new StaticSecrets();
        var forwarder = new ScriptedForwarder();
        var service = IngressFactory.Create(secrets, new ScriptedStore(), forwarder, new FixedClock(), maxBodyBytes: 8);

        var result = await service.HandleAsync("calendly", CalendlySigner.KnownBody, Headers(CalendlySigner.KnownSignature), CancellationToken.None);

        Assert.Equal(413, result.StatusCode);
        Assert.Equal(0, secrets.Calls);
        Assert.Equal(0, forwarder.Calls);
    }

    private static Dictionary<string, string> Headers(string signature)
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Calendly-Webhook-Signature"] = $"t={CalendlySigner.KnownTimestamp},v1={signature}"
        };
    }
}
