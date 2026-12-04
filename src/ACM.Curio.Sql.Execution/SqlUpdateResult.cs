namespace ACM.Curio.Sql.Execution;

public sealed class SqlUpdateResult
{
    internal SqlUpdateResult(IEnumerable<CurioRecordId> recordIds) => RecordIds = Array.AsReadOnly(recordIds.ToArray());
    public IReadOnlyList<CurioRecordId> RecordIds { get; }
    public int AffectedRows => RecordIds.Count;
}
