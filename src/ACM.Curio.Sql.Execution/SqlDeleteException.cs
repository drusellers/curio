using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Acknowledged deletes and conservative uncertainty, not rollback or exact final effects.</summary>
public sealed class SqlDeleteException : Exception
{
    internal SqlDeleteException(Exception cause, IEnumerable<CurioRecordId> completed, string phase,
        CurioRecordId? failedRecordId, bool attempted, PegSpan span)
        : base($"DELETE failed during {phase}. {(attempted ? "The attempted row may also have been deleted." : "No delete was attempted.")} No rollback was performed. {cause.Message}", cause)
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
