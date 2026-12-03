using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

public sealed class CurioIndex
{
    readonly CurioIndexCatalog _catalog;
    internal CurioIndex(CurioIndexCatalog catalog, CurioIndexDefinition definition) { _catalog = catalog; Definition = definition; }
    public CurioIndexDefinition Definition { get; }
    internal string DatabaseIdentity => _catalog.DatabaseIdentity;
    internal void ValidateBounds(CurioValue? lower, CurioValue? upper) => _catalog.ValidateBounds(Definition, lower, upper);
    public int LastNodeVisits { get; private set; }
    public CurioIndexInfo Info() => _catalog.Info(Definition);
    public IReadOnlyList<CurioTableRow> Find(CurioValue key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key is CurioValue.NullValue) { _ = Info(); LastNodeVisits = 0; return Array.Empty<CurioTableRow>(); }
        return Range(key, key);
    }
    public IReadOnlyList<CurioTableRow> Range(CurioValue? lower = null, CurioValue? upper = null) =>
        EnumerateRange(lower, upper).ToList().AsReadOnly();
    public IEnumerable<CurioTableRow> EnumerateRange(CurioValue? lower = null, CurioValue? upper = null)
    {
        LastNodeVisits = 0;
        foreach (var row in _catalog.EnumerateQuery(Definition, lower, upper, () => LastNodeVisits++)) yield return row;
    }
}
