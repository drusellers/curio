using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

/// <summary>Persistent single-column index definitions and fail-closed rebuild coordination.</summary>
public sealed partial class CurioIndexCatalog
{
    const string CatalogName = "indexes.dat";
    uint _maxIndexId;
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
        _maxIndexId = 0;
        if (!_directory.OwnedExists(CatalogName))
        {
            if (Directory.EnumerateFiles(_directory.DirectoryPath, "index-*.dat").Any())
                throw new CurioException("Index catalog is missing but index files exist.");
            return Array.Empty<CurioIndexDefinition>();
        }
        using var file = _directory.OpenOwnedFile(CatalogName, false);
        if (file.PageCount == 0) throw new CurioException("Index catalog has no bootstrap record.");
        var version = 1;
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
                    version = CurioCatalogRetirement.ReadVersion(new CurioRecord(values.ToArray()), "curio.indexes");
                    continue;
                }
                var definition = CurioIndexDefinitionCodec.Decode(new CurioRecord(values.ToArray()));
                var retired = ((CurioValue.Int64)values[0]).Value < 0;
                if (retired && version != 2) throw new CurioException("Retired definitions require index catalog version 2.");
                if (!ids.Add(definition.Id)) throw new CurioException("Duplicate index ID.");
                _maxIndexId = Math.Max(_maxIndexId, definition.Id);
                if (retired) continue;
                if (!names.Add(definition.Name)) throw new CurioException("Duplicate index name.");
                if (definition.Column >= _table(definition.TableId).Schema.Columns.Count) throw new CurioException("Index column is missing.");
                result.Add(definition);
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
        var next = (long)_maxIndexId + 1;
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
    internal void CompleteMutation(uint tableId, CurioRecordId id, CurioRecord? before, CurioRecord? after)
    {
        if (!IsDirty(tableId)) return;
        var table = _table(tableId);
        foreach (var index in List().Where(index => index.TableId == tableId))
        {
            var oldKey = before?.Values[index.Column]; var newKey = after?.Values[index.Column];
            var oldPresent = oldKey is not null and not CurioValue.NullValue;
            var newPresent = newKey is not null and not CurioValue.NullValue;
            if ((oldPresent && newPresent && CurioValueComparer.Instance.Compare(oldKey!, newKey!) == 0) || (!oldPresent && !newPresent))
            {
                using var unchanged = _directory.OpenOwnedFile(FileName(index.Id), false);
                _ = CurioBPlusTree.ReadHeader(unchanged, index); // No rewrite, but never acknowledge an unreadable registered descriptor.
                continue;
            }
            _directory.InvalidateOwned(FileName(index.Id));
            using var file = _directory.OpenOwnedFile(FileName(index.Id), false);
            if (oldPresent) CurioBPlusTree.Change(file, index, table.Schema.Columns[index.Column], oldKey!, id, false);
            if (newPresent) CurioBPlusTree.Change(file, index, table.Schema.Columns[index.Column], newKey!, id, true);
        }
        File.Delete(_directory.OwnedPath(Marker(tableId)));
    }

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
        _ensureOpen(); _table(definition.TableId).EnsureOpen(); RequireHealthy(definition.TableId);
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
        table.EnsureOpen();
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
