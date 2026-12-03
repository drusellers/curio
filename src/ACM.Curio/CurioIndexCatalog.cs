namespace ACM.Curio;

/// <summary>Persistent single-column index definitions and fail-closed rebuild coordination.</summary>
public sealed class CurioIndexCatalog
{
    const string CatalogName = "indexes.dat";
    readonly CurioDirectory _directory;
    readonly Action _ensureOpen;
    readonly Func<uint, CurioTable> _table;
    internal CurioIndexCatalog(CurioDirectory directory, Action ensureOpen, Func<uint, CurioTable> table)
    { _directory = directory; _ensureOpen = ensureOpen; _table = table; }
    static CurioRecord Root => new(new CurioValue.Text("curio.indexes"), new CurioValue.Int64(1));
    static string FileName(uint id) => $"index-{id:x8}.dat";
    static string Marker(uint table) => $"table-{table:x8}.index-dirty";

    public IReadOnlyList<CurioIndexDefinition> List()
    {
        _ensureOpen();
        if (!_directory.OwnedExists(CatalogName))
        {
            if (Directory.EnumerateFiles(_directory.DirectoryPath, "index-*.dat").Any())
                throw new CurioException("Index catalog is missing but index files exist.");
            return Array.Empty<CurioIndexDefinition>();
        }
        using var file = _directory.OpenOwnedFile(CatalogName, false);
        if (file.PageCount == 0) throw new CurioException("Index catalog has no bootstrap record.");
        var result = new List<CurioIndexDefinition>();
        var ids = new HashSet<uint>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint number = 0; number < file.PageCount; number++)
        {
            var page = file.Read(number);
            if (number == 0 && page.SlotMeta.SlotCount == 0) throw new CurioException("Missing index catalog bootstrap.");
            foreach (var entry in page.SlotMeta.Entries)
            {
                if (entry.IsDeleted) throw new CurioException("Index catalog tombstones are unsupported.");
                var values = CurioRecordCodec.Decode(page.ReadSlot(entry.Index).Span).Values;
                if (number == 0 && entry.Index == 0)
                {
                    if (!values.SequenceEqual(Root.Values)) throw new CurioException("Invalid index catalog identity/version.");
                    continue;
                }
                if (values.Count != 4 || values[0] is not CurioValue.Int64 id || id.Value is < 1 or > uint.MaxValue ||
                    values[1] is not CurioValue.Text name || values[2] is not CurioValue.Int64 table || table.Value is < 1 or > uint.MaxValue ||
                    values[3] is not CurioValue.Int64 column || column.Value is < 0 or >= CurioTableSchema.MaxColumns)
                    throw new CurioException("Invalid index definition.");
                CurioTableSchema.ValidateName(name.Value);
                if (!ids.Add((uint)id.Value) || !names.Add(name.Value)) throw new CurioException("Duplicate index ID/name.");
                if (column.Value >= _table((uint)table.Value).Schema.Columns.Count) throw new CurioException("Index column is missing.");
                result.Add(new CurioIndexDefinition((uint)id.Value, name.Value, (uint)table.Value, (int)column.Value));
            }
        }
        return result.AsReadOnly();
    }

    public bool IsDirty(uint tableId) { _ensureOpen(); return _directory.OwnedExists(Marker(tableId)); }
    void RequireHealthy(uint tableId)
    { if (IsDirty(tableId)) throw new CurioException("Table indexes are dirty/incomplete; run index rebuild for this table."); }

    public CurioIndex Open(string name)
    {
        CurioTableSchema.ValidateName(name);
        var definition = List().SingleOrDefault(index => string.Equals(index.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new CurioException($"Unknown index: {name}.");
        return new CurioIndex(this, definition);
    }

    public CurioIndex Create(string name, uint tableId, string columnName)
    {
        _ensureOpen(); _directory.CheckMutation(); CurioTableSchema.ValidateName(name); CurioTableSchema.ValidateName(columnName);
        RequireHealthy(tableId);
        var definitions = List();
        if (definitions.Any(index => string.Equals(index.Name, name, StringComparison.OrdinalIgnoreCase))) throw new CurioException("Index name already exists.");
        var table = _table(tableId);
        var column = table.Schema.Columns.Select((value, index) => (value, index))
            .FirstOrDefault(pair => string.Equals(pair.value.Name, columnName, StringComparison.OrdinalIgnoreCase));
        if (column.value is null) throw new CurioException("Unknown index column.");
        var next = definitions.Count == 0 ? 1L : (long)definitions.Max(index => index.Id) + 1;
        if (next > uint.MaxValue) throw new CurioException("Index ID limit reached.");
        var definition = new CurioIndexDefinition((uint)next, name, tableId, column.index);
        // Build/validate first; publish the definition only after a complete tree exists.
        Build(definition, table, overwrite: false);
        if (!_directory.OwnedExists(CatalogName))
        {
            using var fresh = _directory.OpenOwnedFile(CatalogName, true);
            var page = fresh.Append(); page.WriteSlot(CurioRecordCodec.Encode(Root)); fresh.Write(page); fresh.Flush();
        }
        using var catalog = _directory.OpenOwnedFile(CatalogName, false);
        var bytes = CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Int64(definition.Id), new CurioValue.Text(name),
            new CurioValue.Int64(tableId), new CurioValue.Int64(column.index)));
        CurioPage? destination = null;
        for (uint number = 0; number < catalog.PageCount; number++)
        { var page = catalog.Read(number); if (page.SlotMeta.FreeSpace >= bytes.Length + 4) { destination = page; break; } }
        destination ??= catalog.Append(); destination.WriteSlot(bytes); catalog.Write(destination); catalog.Flush();
        return new CurioIndex(this, definition);
    }

    internal void CheckMutation(CurioTable table, CurioRecord? record)
    {
        _ensureOpen(); RequireHealthy(table.Definition.Id);
        foreach (var index in List().Where(index => index.TableId == table.Definition.Id))
        {
            if (!_directory.OwnedExists(FileName(index.Id))) throw new CurioException("Index file is missing; rebuild indexes before mutation.");
            if (record is not null && record.Values[index.Column] is not CurioValue.NullValue)
                CurioBPlusTree.CheckKey(record.Values[index.Column], table.Schema.Columns[index.Column]);
        }
    }
    internal void BeginMutation(uint tableId)
    {
        if (List().Any(index => index.TableId == tableId))
            File.WriteAllText(_directory.OwnedPath(Marker(tableId)), "Indexes require rebuild until this marker is removed by a successful rebuild.\n");
    }
    internal void CompleteMutation(uint tableId)
    { if (IsDirty(tableId)) RebuildTable(tableId); }

    public void RebuildTable(uint tableId)
    {
        _ensureOpen();
        _directory.CheckMutation();
        var table = _table(tableId);
        var indexes = List().Where(index => index.TableId == tableId).ToArray();
        if (indexes.Length == 0) throw new CurioException("Table has no registered indexes to rebuild.");
        File.WriteAllText(_directory.OwnedPath(Marker(tableId)), "Index rebuild in progress.\n");
        foreach (var index in indexes) Build(index, table, overwrite: true);
        File.Delete(_directory.OwnedPath(Marker(tableId)));
    }
    void Build(CurioIndexDefinition definition, CurioTable table, bool overwrite)
    {
        var name = FileName(definition.Id);
        if (!overwrite && _directory.OwnedExists(name)) throw new CurioException("Orphan/colliding index file exists; refusing to overwrite it.");
        var temp = _directory.OwnedPath($"index-build-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) { created = true; }
            CurioBPlusTree.Build(temp, definition, table);
            _directory.InvalidateOwned(name);
            File.Move(temp, _directory.OwnedPath(name), overwrite);
        }
        finally { if (created && File.Exists(temp)) File.Delete(temp); }
    }

    internal CurioIndexInfo Info(CurioIndexDefinition definition)
    {
        _ensureOpen(); RequireHealthy(definition.TableId);
        using var file = _directory.OpenOwnedFile(FileName(definition.Id), false);
        var header = CurioBPlusTree.ReadHeader(file, definition);
        return new CurioIndexInfo(header.RootPage, header.Height, header.Entries, file.PageCount);
    }
    internal string DatabaseIdentity => _directory.DirectoryPath;

    internal void ValidateBounds(CurioIndexDefinition definition, CurioValue? lower, CurioValue? upper) =>
        _ = ValidateQuery(definition, lower, upper);

    CurioTable ValidateQuery(CurioIndexDefinition definition, CurioValue? lower, CurioValue? upper)
    {
        _ensureOpen(); RequireHealthy(definition.TableId);
        var table = _table(definition.TableId);
        var column = table.Schema.Columns[definition.Column];
        if (lower is not null) CurioBPlusTree.CheckKey(lower, column);
        if (upper is not null) CurioBPlusTree.CheckKey(upper, column);
        if (lower is not null && upper is not null && CurioValueComparer.Instance.Compare(lower, upper) > 0)
            throw new CurioException("Index lower bound is greater than its upper bound.");
        if (!_directory.OwnedExists(FileName(definition.Id))) throw new CurioException("Index file is missing; rebuild it before querying.");
        return table;
    }

    internal IEnumerable<CurioTableRow> EnumerateQuery(CurioIndexDefinition definition, CurioValue? lower, CurioValue? upper, Action visited)
    {
        using var scope = _directory.EnterRead();
        var table = ValidateQuery(definition, lower, upper);
        using var file = _directory.OpenOwnedFile(FileName(definition.Id), false);
        foreach (var row in CurioBPlusTree.Enumerate(file, definition, table, lower, upper, visited))
        { _ensureOpen(); yield return row; }
    }
}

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
