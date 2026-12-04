namespace ACM.Curio.Sql.Execution;

public sealed class SqlInsertResult
{
    internal SqlInsertResult(IEnumerable<CurioRecordId> recordIds) => RecordIds = Array.AsReadOnly(recordIds.ToArray());
    public IReadOnlyList<CurioRecordId> RecordIds { get; }
    public int AffectedRows => RecordIds.Count;
}
