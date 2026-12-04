namespace ACM.Curio;

public sealed record CurioHeapReport(CurioOwnershipReport Ownership, CurioTableDefinition? Table, string File, bool Complete,
    CurioHeapBudget Budget, int PagesRead, int SlotsChecked, int DeletedSlots, int ValidRows, long BytesRead,
    IReadOnlyList<CurioHeapIssue> Issues)
{
    public bool HasFindings => Ownership.HasFindings || Issues.Count != 0;
    public bool IndexConsistencyChecked => false;
}
