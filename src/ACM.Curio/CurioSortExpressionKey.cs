namespace ACM.Curio;

/// <summary>A scalar ordering key, bound against the input schema like projection expressions.</summary>
public sealed record CurioSortExpressionKey(CurioScalarExpression Expression,
    CurioSortDirection Direction = CurioSortDirection.Ascending, CurioNullPlacement Nulls = CurioNullPlacement.Last);
