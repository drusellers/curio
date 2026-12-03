namespace ACM.Curio;

public sealed record CurioSortKey(string Column, CurioSortDirection Direction = CurioSortDirection.Ascending,
    CurioNullPlacement Nulls = CurioNullPlacement.Last);
