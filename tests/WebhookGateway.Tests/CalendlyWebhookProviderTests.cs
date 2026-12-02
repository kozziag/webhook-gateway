using System.Text;
using WebhookGateway.Providers;
using WebhookGateway.Security;

namespace WebhookGateway.Tests;

public class CalendlyWebhookProviderTests
{
    private readonly CalendlyWebhookProvider _provider = new();
    private readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(CalendlySigner.KnownTimestamp);

    [Fact]
    public void KnownVector_MatchesIndependentlyComputedSignature()
    {
        var actual = CalendlySigner.Sign(CalendlySigner.TestKey, CalendlySigner.KnownTimestamp, CalendlySigner.KnownBody);
        Assert.Equal(CalendlySigner.KnownSignature, actual);
    }

    [Fact]
    public void Validate_AcceptsOfficialSignedContent()
    {
        var header = $"t={CalendlySigner.KnownTimestamp},v1={CalendlySigner.KnownSignature}";
        var result = _provider.Validate(CalendlySigner.KnownBody, header, CalendlySigner.TestKey, 180, 60, _now);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_AcceptsUppercaseHex()
    {
        var header = $"t={CalendlySigner.KnownTimestamp},v1={CalendlySigner.KnownSignature.ToUpperInvariant()}";
        var result = _provider.Validate(CalendlySigner.KnownBody, header, CalendlySigner.TestKey, 180, 60, _now);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_RejectsTamperedBody()
    {
        var tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(CalendlySigner.KnownBody).Replace("test@example.com", "other@example.com"));
        var header = $"t={CalendlySigner.KnownTimestamp},v1={CalendlySigner.KnownSignature}";
        var result = _provider.Validate(tampered, header, CalendlySigner.TestKey, 180, 60, _now);
        Assert.Equal(401, result.StatusCode);
        Assert.Equal("invalid_signature", result.Reason);
    }

    [Fact]
    public void Validate_RejectsWrongKey()
    {
        var header = CalendlySigner.Header("other-key", CalendlySigner.KnownTimestamp, CalendlySigner.KnownBody);
        var result = _provider.Validate(CalendlySigner.KnownBody, header, CalendlySigner.TestKey, 180, 60, _now);
        Assert.Equal(401, result.StatusCode);
    }

    [Fact]
    public void Validate_RejectsMissingHeader()
    {
        var result = _provider.Validate(CalendlySigner.KnownBody, null, CalendlySigner.TestKey, 180, 60, _now);
        Assert.Equal(401, result.StatusCode);
    }

    [Fact]
    public void Validate_RejectsTimestampOlderThanTolerance()
    {
        var header = CalendlySigner.Header(CalendlySigner.TestKey, CalendlySigner.KnownTimestamp, CalendlySigner.KnownBody);
        var now = DateTimeOffset.FromUnixTimeSeconds(CalendlySigner.KnownTimestamp + 181);
        var result = _provider.Validate(CalendlySigner.KnownBody, header, CalendlySigner.TestKey, 180, 60, now);
        Assert.Equal(403, result.StatusCode);
        Assert.Equal("stale_timestamp", result.Reason);
    }

    [Fact]
    public void Validate_AcceptsTimestampAtToleranceBoundary()
    {
        var header = CalendlySigner.Header(CalendlySigner.TestKey, CalendlySigner.KnownTimestamp, CalendlySigner.KnownBody);
        var now = DateTimeOffset.FromUnixTimeSeconds(CalendlySigner.KnownTimestamp + 180);
        var result = _provider.Validate(CalendlySigner.KnownBody, header, CalendlySigner.TestKey, 180, 60, now);
        Assert.True(result.IsValid);
    }

    [Fact]
    public void Validate_RejectsFutureTimestampBeyondSkew()
    {
        var signedAt = CalendlySigner.KnownTimestamp + 61;
        var header = CalendlySigner.Header(CalendlySigner.TestKey, signedAt, CalendlySigner.KnownBody);
        var result = _provider.Validate(CalendlySigner.KnownBody, header, CalendlySigner.TestKey, 180, 60, _now);
        Assert.Equal(403, result.StatusCode);
        Assert.Equal("future_timestamp", result.Reason);
    }

    [Fact]
    public void SignatureComparer_RejectsDifferentLengthsWithoutThrowing()
    {
        var hash = CalendlyWebhookProvider.ComputeHash(CalendlySigner.TestKey, "1", CalendlySigner.KnownBody);
        Assert.False(SignatureComparer.EqualsHex(hash, "abcd"));
    }

    [Fact]
    public void TryExtract_RequiresEventAndInviteeUri()
    {
        using var document = System.Text.Json.JsonDocument.Parse(CalendlySigner.KnownBody);
        Assert.True(_provider.TryExtract(document.RootElement, out var extracted));
        Assert.Equal("invitee.created", extracted.EventType);
        Assert.Equal("calendly:invitee.created:https://api.calendly.com/scheduled_events/EVENT/invitees/INVITEE", extracted.IdempotencyKey);
    }
}
