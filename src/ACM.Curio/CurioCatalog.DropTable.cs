namespace ACM.Curio;

public sealed partial class CurioCatalog
{
    /// <summary>No heap/tree scan, writes, invalidation or reservation. Strict owned-file and clean-cache preflight.</summary>
    public CurioDropTablePlan? ValidateDropTable(string name, bool ifExists = false)
    {
        _ensureOpen(); CurioTableSchema.ValidateName(name); _directory.CheckDropOwnership();
        _directory.CheckRegularOwned("catalog.dat", required: false);
        var table = ListTables().SingleOrDefault(table => string.Equals(table.Schema.Name, name, StringComparison.OrdinalIgnoreCase));
        if (table is null)
        {
            if (ifExists) return null;
            throw new CurioException($"Unknown table: {name}.");
        }
        _directory.CheckTable(table.Id);
        _directory.CheckRegularOwned("indexes.dat", required: false);
        var indexes = _indexes.List().Where(index => index.TableId == table.Id).OrderBy(index => index.Id).ToArray();
        var files = indexes.Select(index => $"index-{index.Id:x8}.dat").ToList();
        files.Add($"table-{table.Id:x8}.dat");
        var marker = $"table-{table.Id:x8}.index-dirty";
        _directory.CheckRegularOwned(marker, required: false);
        if (_directory.OwnedExists(marker)) files.Add(marker);
        foreach (var file in files) _directory.CheckRegularOwned(file);
        return new(table, Array.AsReadOnly(indexes), files.AsReadOnly());
    }

    public CurioDropTableResult DropTable(string name, bool ifExists = false)
    {
        var plan = ValidateDropTable(name, ifExists);
        if (plan is null) return new(false, null, Array.Empty<string>());
        var phase = "index-metadata"; string? failedFile = "indexes.dat";
        var deleted = new List<string>();
        // Quarantine even an uncertain metadata attempt; no stale handle can write afterward.
        _directory.RetireTable(plan.Table.Id);
        try
        {
            _indexes.RetireTableIndexes(plan.Indexes);
            phase = "table-metadata"; failedFile = "catalog.dat";
            using (var file = _directory.OpenCatalogFile())
                CurioCatalogRetirement.Retire(file, "curio.catalog", new HashSet<uint> { plan.Table.Id });
            phase = "unlink";
            foreach (var file in plan.Files)
            {
                failedFile = file;
                _directory.CheckRegularOwned(file); // Never follow a path replaced by a directory/symlink.
                _directory.InvalidateOwned(file); // Clean frames only; never resurrect deleted files on Flush.
                File.Delete(_directory.OwnedPath(file));
                deleted.Add(file);
            }
            return new(true, plan.Table, deleted.AsReadOnly());
        }
        catch (Exception ex) when (ex is CurioException or IOException or UnauthorizedAccessException or ObjectDisposedException or ArgumentException or NotSupportedException)
        { throw new CurioDropTableException(ex, phase, plan.Table.Id, deleted, failedFile); }
    }
}
