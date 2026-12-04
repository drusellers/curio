namespace ACM.Curio.Cli;

internal sealed class SqlTransactionFailure(Exception cause, bool decision, bool recoveryRequired, Exception? cleanupFailure = null)
    : Exception(cause.Message + (cleanupFailure is null ? "" : $" Cleanup also failed: {cleanupFailure.Message}"), cause)
{
    internal string Phase => InnerException is CurioTransactionException failure ? failure.Phase : "execution";
    internal string PrimaryCause => InnerException is CurioTransactionException failure ? failure.InnerException?.Message ?? failure.Message : InnerException!.Message;
    internal string? FailedBarrier => (InnerException as CurioTransactionException)?.FailedBarrier;
    internal string? CleanupBarrier => (cleanupFailure as CurioTransactionException)?.FailedBarrier ?? (cleanupFailure as CurioDurabilityException)?.Barrier;
    internal bool CommitDecisionRecorded => decision;
    internal bool RecoveryRequired => recoveryRequired;
    internal Exception? CleanupFailure => cleanupFailure;
}
