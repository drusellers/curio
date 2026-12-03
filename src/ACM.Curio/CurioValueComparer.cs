namespace ACM.Curio;

/// <summary>Index ordering: ordinal UTF-16 text; datetimez compares instants, not retained offsets.</summary>
public sealed class CurioValueComparer : IComparer<CurioValue>
{
    public static CurioValueComparer Instance { get; } = new();
    public int Compare(CurioValue? left, CurioValue? right) => (left, right) switch
    {
        (CurioValue.Int64 a, CurioValue.Int64 b) => a.Value.CompareTo(b.Value),
        (CurioValue.Text a, CurioValue.Text b) => string.CompareOrdinal(a.Value, b.Value),
        (CurioValue.DateTimeValue a, CurioValue.DateTimeValue b) => a.Value.Ticks.CompareTo(b.Value.Ticks),
        (CurioValue.DateTimeZ a, CurioValue.DateTimeZ b) => a.UtcTicks.CompareTo(b.UtcTicks),
        (CurioValue.Duration a, CurioValue.Duration b) => a.Value.Ticks.CompareTo(b.Value.Ticks),
        _ => throw new CurioException("Index keys must be non-null values of the same type."),
    };
}

public sealed record CurioIndexDefinition(uint Id, string Name, uint TableId, int Column);
public sealed record CurioIndexInfo(uint RootPage, int Height, long Entries, uint Pages);
