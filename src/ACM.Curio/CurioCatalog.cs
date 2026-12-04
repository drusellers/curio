using ACM.Curio.Indexes;

namespace ACM.Curio;

/// <summary>
/// Persistent schema catalog. Owns no long-lived handles; the connection's primary
/// file lock serializes database ownership. See TABLES.md for bootstrap and limits.
/// </summary>
public sealed partial class CurioCatalog
{
    public const int FormatVersion = CurioCatalogCodec.Version;
    public const int MaxFormatVersion = 2;
    /// <summary>Actual persisted root version, or null before bootstrap. FormatVersion remains the creation default.</summary>
    public int? StoredFormatVersion
    {
        get
        {
            _ensureOpen();
            if (!_directory.CatalogExists) return null;
            using var file = _directory.OpenCatalogFile();
            if (file.PageCount == 0) throw new CurioException("Catalog has no bootstrap record.");
            return CurioCatalogRetirement.ReadVersion(CurioRecordCodec.Decode(file.Read(0).ReadSlot(0).Span), "curio.catalog");
        }
    }
    uint _maxTableId;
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
        _maxTableId = 0;
        if (!_directory.CatalogExists)
        {
            if (_directory.HasTableFiles) throw new CurioException("Catalog is missing but table files exist; refusing to recreate it.");
            return Array.Empty<CurioTableDefinition>();
        }
        using var catalog = _directory.OpenCatalogFile();
        if (catalog.PageCount == 0) throw new CurioException("Catalog has no bootstrap record.");
        var version = 1;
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
                    version = CurioCatalogRetirement.ReadVersion(CurioRecordCodec.Decode(bytes.Span), "curio.catalog");
                    continue;
                }
                var fields = CurioRecordCodec.Decode(bytes.Span).Values;
                if (fields.Count == 0) throw new CurioException("Empty catalog definition.");
                var retired = fields[0] is ACM.Curio.Types.CurioValue.Int64 value && value.Value < 0;
                if (retired && version != 2) throw new CurioException("Retired definitions require catalog version 2.");
                var definition = CurioCatalogCodec.Decode(bytes.Span);
                if (!ids.Add(definition.Id)) throw new CurioException("Duplicate catalog table ID.");
                _maxTableId = Math.Max(_maxTableId, definition.Id);
                if (retired) continue;
                if (!names.Add(definition.Schema.Name)) throw new CurioException("Duplicate catalog table name.");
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
        _directory.CheckTable(definition.Id);
        // Open/validate without recreating missing files, even for describe-only callers.
        using (_directory.OpenTableFile(definition.Id)) { }
        return new CurioTable(_directory, definition, _ensureOpen, _indexes);
    }

    /// <summary>Validate schema storage, ownership, existence and candidate ID/path without creating anything.
    /// IF NOT EXISTS validates the requested schema first, then returns the existing definition after checking its heap opens.
    /// No ID is reserved; callers must recheck at execution. Does not certify heap/index integrity or future I/O.</summary>
    public CurioTableDefinition ValidateCreateTable(CurioTableSchema schema, bool ifNotExists = false)
    {
        _ensureOpen();
        _directory.CheckMutation();
        ArgumentNullException.ThrowIfNull(schema);
        _ = CurioCatalogCodec.Encode(new CurioTableDefinition(1, schema));
        var tables = ListTables();
        var existing = tables.FirstOrDefault(table => string.Equals(table.Schema.Name, schema.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (!ifNotExists) throw new CurioException($"Table already exists: {schema.Name}.");
            _directory.CheckTable(existing.Id);
            using (_directory.OpenTableFile(existing.Id)) { }
            return existing;
        }
        var nextId = (long)_maxTableId + 1;
        if (nextId > uint.MaxValue) throw new CurioException("Table ID limit reached.");
        var definition = new CurioTableDefinition((uint)nextId, schema);
        if (_directory.OwnedExists($"table-{definition.Id:x8}.dat"))
            throw new IOException($"Candidate table file already exists: table-{definition.Id:x8}.dat.");
        return definition;
    }

    public CurioTable CreateTable(CurioTableSchema schema)
    {
        var definition = ValidateCreateTable(schema);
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
