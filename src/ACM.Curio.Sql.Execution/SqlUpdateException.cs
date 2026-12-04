using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Acknowledged prefix and conservative uncertainty, never rollback or exact final effects.</summary>
public sealed class SqlUpdateException : Exception
{
    internal SqlUpdateException(Exception cause, IEnumerable<CurioRecordId> completed, string phase,
        CurioRecordId? failedRecordId, bool attempted, PegSpan span)
        : base($"UPDATE failed during {phase}. {(attempted ? "The attempted row may also have changed." : "No update was attempted.")} No rollback was performed. {cause.Message}", cause)
    {
        CompletedRecordIds = Array.AsReadOnly(completed.ToArray()); Phase = phase;
        FailedRecordId = failedRecordId; AttemptedRowMayHaveChanged = attempted; Span = span;
    }
    public IReadOnlyList<CurioRecordId> CompletedRecordIds { get; }
    public int CompletedRows => CompletedRecordIds.Count;
    public string Phase { get; }
    public CurioRecordId? FailedRecordId { get; }
    public bool AttemptedRowMayHaveChanged { get; }
    public PegSpan Span { get; }
}
