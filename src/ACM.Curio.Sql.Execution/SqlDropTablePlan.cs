namespace ACM.Curio.Sql.Execution;

/// <summary>Bind-time target identity and owned-file metadata, not a reservation or success certificate.</summary>
public sealed record SqlDropTablePlan(string Table, bool IfExists, CurioDropTablePlan? Target)
{
    public string Kind => "DropTable";
    public bool Transactional => false;
    public string FailurePolicy => "Identity-checked retirement before owned-file deletion; failures quarantine the target. No rollback, recovery or automatic retry.";
}
