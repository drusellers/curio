namespace ACM.Curio;

/// <summary>Read-only on-disk ownership observations, never repair advice or a row/tree integrity certificate.</summary>
public sealed record CurioOwnershipReport(string Directory, bool Complete, CurioAuditBudget Budget,
    int EntriesObserved, int CatalogPagesRead, CurioAuditCatalog TablesCatalog, CurioAuditCatalog IndexesCatalog,
    IReadOnlyList<CurioAuditTable> Tables, IReadOnlyList<CurioAuditIndex> Indexes,
    IReadOnlyList<CurioAuditFile> Files, IReadOnlyList<CurioAuditIssue> Issues, IReadOnlyList<uint> QuarantinedTableIds)
{
    public bool HasFindings => Issues.Count != 0 || QuarantinedTableIds.Count != 0;
    public bool FullIntegrityChecked => false;
}
