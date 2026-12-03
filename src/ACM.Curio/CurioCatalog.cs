using ACM.Curio.Indexes;

namespace ACM.Curio;

/// <summary>
/// Persistent schema catalog. Owns no long-lived handles; the connection's primary
/// file lock serializes database ownership. See TABLES.md for bootstrap and limits.
/// </summary>
public sealed class CurioCatalog
{
    public const int FormatVersion = CurioCatalogCodec.Version;
    readonly CurioDirectory _directory;
    readonly Action _ensureOpen;
    readonly CurioIndexCatalog _indexes;

    internal CurioCatalog(CurioDirectory directory, Action ensureOpen, CurioIndexCatalog indexes)
    {
        _directory = directory;
        _ensureOpen = ensureOpen;
        _indexes = indexes;
    }

    public IReadOnlyList<CurioTableDefinition> ListTables()
    {
        _ensureOpen();
        if (!_directory.CatalogExists)
        {
            if (_directory.HasTableFiles) throw new CurioException("Catalog is missing but table files exist; refusing to recreate it.");
            return Array.Empty<CurioTableDefinition>();
        }
        using var catalog = _directory.OpenCatalogFile();
        if (catalog.PageCount == 0) throw new CurioException("Catalog has no bootstrap record.");
        var definitions = new List<CurioTableDefinition>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<uint>();
        for (uint number = 0; number < catalog.PageCount; number++)
        {
            var page = catalog.Read(number);
            var metadata = page.SlotMeta;
            if (number == 0 && metadata.SlotCount == 0) throw new CurioException("Catalog has no bootstrap record.");
            foreach (var entry in metadata.Entries)
            {
                if (entry.IsDeleted) throw new CurioException("Catalog tombstones are not supported.");
                var bytes = page.ReadSlot(entry.Index);
                if (number == 0 && entry.Index == 0)
                {
                    if (!CurioRecordCodec.Decode(bytes.Span).Values.SequenceEqual(CurioCatalogCodec.Root.Values))
                        throw new CurioException("Invalid catalog bootstrap record or version.");
                    continue;
                }
                var definition = CurioCatalogCodec.Decode(bytes.Span);
                if (!names.Add(definition.Schema.Name) || !ids.Add(definition.Id))
                    throw new CurioException("Duplicate catalog table name or ID.");
                definitions.Add(definition);
            }
        }
        return Array.AsReadOnly(definitions.OrderBy(definition => definition.Id).ToArray());
    }

    public CurioTable OpenTable(string name)
    {
        _ensureOpen();
        CurioTableSchema.ValidateName(name);
        var definition = ListTables().FirstOrDefault(table => string.Equals(table.Schema.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new CurioException($"Unknown table: {name}.");
        // Open/validate without recreating missing files, even for describe-only callers.
        using (_directory.OpenTableFile(definition.Id)) { }
        return new CurioTable(_directory, definition, _ensureOpen, _indexes);
    }

    public CurioTable CreateTable(CurioTableSchema schema)
    {
        _ensureOpen();
        _directory.CheckMutation();
        ArgumentNullException.ThrowIfNull(schema);
        var tables = ListTables();
        if (tables.Any(table => string.Equals(table.Schema.Name, schema.Name, StringComparison.OrdinalIgnoreCase)))
            throw new CurioException($"Table already exists: {schema.Name}.");
        var nextId = tables.Count == 0 ? 1L : (long)tables.Max(table => table.Id) + 1;
        if (nextId > uint.MaxValue) throw new CurioException("Table ID limit reached.");
        var definition = new CurioTableDefinition((uint)nextId, schema);
        var encoded = CurioCatalogCodec.Encode(definition); // Size/encoding checks before filesystem mutation.
        if (!_directory.CatalogExists)
        {
            using var fresh = _directory.OpenCatalogFile(create: true);
            var root = fresh.Append();
            root.WriteSlot(CurioRecordCodec.Encode(CurioCatalogCodec.Root));
            fresh.Write(root);
            fresh.Flush();
        }
        using (_directory.CreateTableFile(definition.Id)) { }
        using var catalog = _directory.OpenCatalogFile();
        CurioPage? destination = null;
        for (uint number = 0; number < catalog.PageCount; number++)
        {
            var page = catalog.Read(number);
            if (page.SlotMeta.FreeSpace >= encoded.Length + CurioSlotEntry.Length) { destination = page; break; }
        }
        destination ??= catalog.Append();
        destination.WriteSlot(encoded);
        catalog.Write(destination);
        catalog.Flush();
        return new CurioTable(_directory, definition, _ensureOpen, _indexes);
    }
}
