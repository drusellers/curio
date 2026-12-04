using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Execution;

/// <summary>Known completed prefix, not an exact effect count or a rollback guarantee.</summary>
public sealed class SqlInsertException : Exception
{
    internal SqlInsertException(Exception cause, IEnumerable<CurioRecordId> completed, int failedRowIndex, bool attempted, PegSpan span)
        : base($"INSERT failed at row {failedRowIndex + 1} ({(attempted ? "insertion attempted; that row may also have changed" : "preflight; no insert attempted")}). No rollback was performed. {cause.Message}", cause)
    {
        CompletedRecordIds = Array.AsReadOnly(completed.ToArray()); FailedRowIndex = failedRowIndex;
        AttemptedRowMayHaveChanged = attempted; Span = span;
    }
    public IReadOnlyList<CurioRecordId> CompletedRecordIds { get; }
    public int CompletedRows => CompletedRecordIds.Count;
    public int FailedRowIndex { get; }
    public bool AttemptedRowMayHaveChanged { get; }
    public PegSpan Span { get; }
}
