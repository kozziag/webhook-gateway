namespace WebhookGateway.Idempotency;

public static class IdempotencyStatus
{
    public const string Processing = "Processing";

    public const string Succeeded = "Succeeded";

    public const string Failed = "Failed";
}

public enum IdempotencyClaimOutcome
{
    Claimed,
    AlreadySucceeded,
    InProgress
}

public static class IdempotencyEvaluator
{
    public static IdempotencyClaimOutcome Evaluate(
        string? status,
        DateTimeOffset claimedAt,
        DateTimeOffset now,
        TimeSpan inFlightWindow)
    {
        if (string.IsNullOrEmpty(status))
        {
            return IdempotencyClaimOutcome.Claimed;
        }

        if (status.Equals(IdempotencyStatus.Succeeded, StringComparison.OrdinalIgnoreCase))
        {
            return IdempotencyClaimOutcome.AlreadySucceeded;
        }

        if (status.Equals(IdempotencyStatus.Failed, StringComparison.OrdinalIgnoreCase))
        {
            return IdempotencyClaimOutcome.Claimed;
        }

        if (status.Equals(IdempotencyStatus.Processing, StringComparison.OrdinalIgnoreCase)
            && now - claimedAt >= inFlightWindow)
        {
            return IdempotencyClaimOutcome.Claimed;
        }

        return IdempotencyClaimOutcome.InProgress;
    }
}

public interface IIdempotencyStore
{
    Task<IdempotencyClaimOutcome> TryClaimAsync(
        string source,
        string idempotencyKey,
        string correlationId,
        TimeSpan inFlightWindow,
        CancellationToken cancellationToken);

    Task CompleteAsync(
        string source,
        string idempotencyKey,
        string status,
        CancellationToken cancellationToken);
}
