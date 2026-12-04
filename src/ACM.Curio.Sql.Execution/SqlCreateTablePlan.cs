namespace ACM.Curio.Sql.Execution;

/// <summary>Requested schema and bind-time existence only; no reserved ID or execution certificate.</summary>
public sealed record SqlCreateTablePlan(CurioTableSchema Schema, bool IfNotExists, uint? ExistingTableId)
{
    public string Kind => "CreateTable";
    public bool Transactional => false;
    public string FailurePolicy => "Revalidate before creation; catalog/heap effects may be partial on failure. No rollback or automatic retry.";
}
