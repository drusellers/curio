namespace ACM.Curio;

/// <summary>The primary cause is never replaced by a secondary cleanup failure.</summary>
public sealed class CurioTransactionException(string phase, bool decisionRecorded, Exception cause,
    Exception? cleanupFailure = null, bool? recoveryRequired = null)
    : Exception($"Transaction failed during {phase}; commit decision recorded={decisionRecorded}. {cause.Message}" +
        (cleanupFailure is null ? "" : $" Cleanup also failed: {cleanupFailure.Message}"), cause)
{
    public string? FailedBarrier => (InnerException as CurioDurabilityException)?.Barrier;
    public string? CleanupBarrier => (CleanupFailure as CurioDurabilityException)?.Barrier;
    public string Phase { get; } = phase;
    public bool CommitDecisionRecorded { get; } = decisionRecorded;
    public Exception? CleanupFailure { get; } = cleanupFailure;
    public bool RecoveryRequired { get; } = recoveryRequired ?? (decisionRecorded || cleanupFailure is not null);
}
