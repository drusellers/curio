namespace ACM.Curio.Sql.Execution;

/// <summary>Metadata only; target count and replacement values are determined at execution.</summary>
public sealed record SqlUpdatePlan(string Table, uint TableId, IReadOnlyList<string> Assignments,
    bool Unfiltered, CurioQueryBudget CaptureBudget, CurioQueryPlan Source)
{
    public string Kind => "Update";
    public bool Transactional => false;
    public string FailurePolicy => "Capture and preflight before writes; no rollback. Reconcile completed/uncertain IDs before retrying.";
}
