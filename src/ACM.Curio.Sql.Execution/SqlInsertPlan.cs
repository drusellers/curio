namespace ACM.Curio.Sql.Execution;

/// <summary>Bound INSERT metadata only; inspecting this plan never executes it.</summary>
public sealed record SqlInsertPlan(string Table, uint TableId, int RowCount, IReadOnlyList<CurioResultColumn> Columns)
{
    public string Kind => "InsertValues";
    public bool Transactional => false;
    public string FailurePolicy => "No rollback; a completed prefix and the failing attempted row may remain. Reconcile before retrying.";
}
