namespace WebhookGateway.Forwarding;

public sealed record ForwardResult(bool Succeeded, bool TimedOut, int? StatusCode);

public interface IPowerAutomateForwarder
{
    Task<ForwardResult> ForwardAsync(ReadOnlyMemory<byte> jsonBody, string correlationId, CancellationToken cancellationToken);
}
