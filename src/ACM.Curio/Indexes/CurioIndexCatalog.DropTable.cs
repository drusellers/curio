namespace ACM.Curio.Indexes;

public sealed partial class CurioIndexCatalog
{
    internal void RetireTableIndexes(IReadOnlyList<CurioIndexDefinition> definitions)
    {
        if (definitions.Count == 0) return;
        using var file = _directory.OpenOwnedFile(CatalogName, false);
        CurioCatalogRetirement.Retire(file, "curio.indexes", definitions.Select(index => index.Id).ToHashSet());
    }
}
