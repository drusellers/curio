namespace ACM.Curio.Sql.Execution;

/// <summary>Metadata only; matching IDs/count are captured at execution, not Explain.</summary>
public sealed record SqlDeletePlan(string Table, uint TableId, bool Unfiltered, CurioQueryBudget CaptureBudget, CurioQueryPlan Source)
{
    public string Kind => "Delete";
    public bool Transactional => false;
    public string FailurePolicy => "Capture and preflight before deletes; no rollback. Reconcile completed/uncertain IDs before retrying.";
}
