using System.Globalization;
using ACM.Curio.Indexes;
using ACM.Curio.Types;

namespace ACM.Curio;

/// <summary>Non-creating read-only ownership audit. Independent of mutation/cache/file-writeback paths. See AUDIT.md.</summary>
public sealed partial class CurioOwnershipAudit
{
    readonly string _path;
    readonly CurioAuditBudget _budget;
    readonly List<CurioAuditFile> _files = new();
    readonly List<CurioAuditIssue> _issues = new();
    readonly List<CurioAuditTable> _tables = new();
    readonly List<CurioAuditIndex> _indexes = new();
    int _pages, _definitions;
    bool _inventoryComplete = true;

    CurioOwnershipAudit(string path, CurioAuditBudget budget) { _path = path; _budget = budget; }

    /// <summary>Acquire the existing primary file read-only/exclusively. Never create a directory or file.</summary>
    public static CurioOwnershipReport Inspect(string directory, CurioAuditBudget? budget = null)
    {
        return InspectWith(directory, budget, report => report);
    }

    internal static T InspectWith<T>(string directory, CurioAuditBudget? budget, Func<CurioOwnershipReport, T> inspect)
    {
        var audit = Create(directory, budget); RequirePrimary(audit._path);
        using var ownership = new FileStream(Path.Combine(audit._path, "primary.dat"), FileMode.Open, FileAccess.Read, FileShare.None);
        return inspect(audit.Run(Array.Empty<uint>()));
    }

    internal static CurioOwnershipReport InspectOwned(string directory, CurioAuditBudget? budget, IReadOnlyList<uint> quarantined)
    {
        var audit = Create(directory, budget); RequirePrimary(audit._path);
        return audit.Run(quarantined);
    }

    static CurioOwnershipAudit Create(string directory, CurioAuditBudget? budget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        budget ??= new();
        if (budget.MaxFiles <= 0 || budget.MaxCatalogPages <= 0 || budget.MaxDefinitions <= 0)
            throw new ArgumentOutOfRangeException(nameof(budget), "Audit work limits must be positive.");
        var path = Path.GetFullPath(directory);
        if (!System.IO.Directory.Exists(path)) throw new DirectoryNotFoundException("Audit requires an existing database directory.");
        // Do not traverse symbolic directory ancestors, even when the final directory itself is regular.
        for (var current = new DirectoryInfo(path); current is not null; current = current.Parent)
            if (current.LinkTarget is not null || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new CurioException("Audit directory and its ancestors must not be symbolic links.");
        return new(path, budget);
    }

    static void RequirePrimary(string path)
    {
        var file = new FileInfo(Path.Combine(path, "primary.dat"));
        if (file.LinkTarget is not null || !file.Exists || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new CurioException("Audit requires an existing regular non-symlink primary.dat; nothing is created.");
    }

    void Issue(string code, string file, string message) => _issues.Add(new(code, file, message));

    CurioOwnershipReport Run(IReadOnlyList<uint> quarantined)
    {
        Inventory();
        var tables = ReadCatalog("catalog.dat", "curio.catalog", false);
        var indexes = ReadCatalog("indexes.dat", "curio.indexes", true);
        var tableMap = _tables.ToDictionary(row => row.Definition.Id);
        var indexMap = _indexes.ToDictionary(row => row.Definition.Id);
        if (tables.Status == "complete")
            foreach (var index in _indexes.Where(row => !row.Retired))
                if (!tableMap.TryGetValue(index.Definition.TableId, out var table) || table.Retired ||
                    index.Definition.Column >= table.Definition.Schema.Columns.Count)
                    Issue("invalid-index-reference", "indexes.dat", $"Live index {index.Definition.Id} has no valid live table/column.");
        if (tables.Status != "complete" && _indexes.Any(row => !row.Retired))
            Issue("unverified-index-references", "indexes.dat", "Table metadata is absent/incomplete; live index references cannot be certified.");
        if (tables.Status == "absent" && _files.Any(file => file.Kind is "table-heap" or "dirty-marker"))
            Issue("missing-catalog", "catalog.dat", "Owned-looking table entries exist without table metadata; ownership/history is unknown.");
        if (indexes.Status == "absent" && _files.Any(file => file.Kind == "index-tree"))
            Issue("missing-catalog", "indexes.dat", "Owned-looking trees exist without index metadata; ownership/history is unknown.");
        for (var i = 0; i < _files.Count; i++)
        {
            var file = _files[i];
            string ownership = file.Ownership;
            if (TryId(file.Name, "table-", ".dat", out var tableId) || TryId(file.Name, "table-", ".index-dirty", out tableId))
                ownership = tables.Status != "complete" ? "unknown" : tableMap.TryGetValue(tableId, out var row) ? row.Retired ? "retired" : "live" : "unregistered";
            else if (TryId(file.Name, "index-", ".dat", out var indexId))
                ownership = indexes.Status != "complete" ? "unknown" : indexMap.TryGetValue(indexId, out var row) ? row.Retired ? "retired" : "live" : "unregistered";
            _files[i] = file with { Ownership = ownership };
            if (ownership == "retired") Issue("retired-file", file.Name, "File remains for a retired definition; not permission to delete it.");
            if (ownership == "unregistered" && file.Kind != "build-temporary")
                Issue("unregistered-file", file.Name, "No definition in the trusted catalog; possible orphan, not a safe-delete certificate.");
        }
        if (_inventoryComplete)
        {
            if (tables.Complete)
                foreach (var table in _tables.Where(row => !row.Retired)) Missing($"table-{table.Definition.Id:x8}.dat", "table-heap");
            if (indexes.Complete)
                foreach (var index in _indexes.Where(row => !row.Retired)) Missing($"index-{index.Definition.Id:x8}.dat", "index-tree");
        }
        foreach (var id in quarantined) Issue("quarantined-table", "catalog.dat", $"Table ID {id} is quarantined on this connection; this audit does not clear it.");
        return new(_path, _inventoryComplete && tables.Complete && indexes.Complete && !_files.Any(file => file.PathKind == "unavailable"),
            _budget, _files.Count(file => file.PathKind != "missing"), _pages, tables, indexes,
            Array.AsReadOnly(_tables.ToArray()), Array.AsReadOnly(_indexes.ToArray()),
            Array.AsReadOnly(_files.OrderBy(file => file.Name, StringComparer.Ordinal).ToArray()), Array.AsReadOnly(_issues.ToArray()),
            Array.AsReadOnly(quarantined.ToArray()));
    }

    void Missing(string name, string kind)
    {
        if (_files.Any(file => file.Name == name)) return;
        _files.Add(new(name, kind, "missing", null, "live"));
        Issue("missing-registered-file", name, "Live definition has no corresponding directory entry.");
    }

    static bool TryId(string name, string prefix, string suffix, out uint id)
    {
        id = 0;
        if (name.Length != prefix.Length + 8 + suffix.Length || !name.StartsWith(prefix, StringComparison.Ordinal) ||
            !name.EndsWith(suffix, StringComparison.Ordinal)) return false;
        var hex = name.AsSpan(prefix.Length, 8);
        return hex.ToString().All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
            uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out id) && id != 0;
    }

    static string Kind(string name)
    {
        if (name is "transaction.redo" or "transaction.prepare" or "transaction.intent" or "transaction.claim") return "transaction-journal";
        if (name.StartsWith("transaction-work-", StringComparison.Ordinal) && name.Length == 49 && Guid.TryParseExact(name.AsSpan(17), "N", out _)) return "transaction-workspace";
        if (name == "wal.checkpoint") return "wal-checkpoint";
        if (name == "wal.checkpoint-next") return "transaction-journal";
        if (name is "catalog.dat" or "indexes.dat") return "catalog";
        if (name == "primary.dat") return "primary";
        if (TryId(name, "table-", ".dat", out _)) return "table-heap";
        if (TryId(name, "table-", ".index-dirty", out _)) return "dirty-marker";
        if (TryId(name, "index-", ".dat", out _)) return "index-tree";
        if (name.StartsWith("index-build-", StringComparison.Ordinal) && name.EndsWith(".tmp", StringComparison.Ordinal) &&
            name.Length == 48 && Guid.TryParseExact(name.AsSpan(12, 32), "N", out _)) return "build-temporary";
        return "unrecognized";
    }

    void Inventory()
    {
        try
        {
            foreach (var path in System.IO.Directory.EnumerateFileSystemEntries(_path))
            {
                if (_files.Count == _budget.MaxFiles)
                { _inventoryComplete = false; Issue("file-limit", "", "Directory entry limit exceeded; missing-file conclusions are suppressed."); break; }
                var name = Path.GetFileName(path); var kind = Kind(name);
                if (kind == "unrecognized")
                {
                    _files.Add(new(name, kind, "not-inspected", null, "unclassified"));
                    if (name.StartsWith("table-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("index-", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("catalog.dat", StringComparison.OrdinalIgnoreCase) || name.Equals("indexes.dat", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("primary.dat", StringComparison.OrdinalIgnoreCase))
                        Issue("noncanonical-owned-name", name, "Owned-looking name is noncanonical; entry contents/attributes were not inspected.");
                    continue;
                }
                try
                {
                    var info = new FileInfo(path);
                    var attributes = info.Attributes;
                    var pathKind = info.LinkTarget is not null || (attributes & FileAttributes.ReparsePoint) != 0 ? "symlink" :
                        (attributes & FileAttributes.Directory) != 0 ? "directory" : "regular";
                    long? length = pathKind == "regular" ? info.Length : null;
                    _files.Add(new(name, kind, pathKind, length, kind is "primary" or "catalog" or "wal-checkpoint" ? "metadata" : kind == "build-temporary" ? "unregistered" : "unknown"));
                    if (pathKind != "regular") Issue("unsafe-owned-path", name, "Owned-looking entry is not a regular non-symlink file; never followed.");
                    if (length is not null && (kind is "primary" or "catalog" or "table-heap" or "index-tree") && length % CurioPage.PageSize != 0)
                        Issue("invalid-file-length", name, "Page-file length is not a multiple of 4096; contents are not repaired.");
                    if (kind is "transaction-journal" or "transaction-workspace") Issue("transaction-state", name, "Transaction recovery/workspace entry exists; contents were not opened and no recovery was performed.");
                    if (kind == "wal-checkpoint" && pathKind == "regular")
                    {
                        try { CurioTransaction.ValidateCheckpoint(_path); }
                        catch (Exception ex) when (IsReadFailure(ex)) { Issue("invalid-wal-checkpoint", name, ex.Message); }
                    }
                    if (kind == "dirty-marker") Issue("dirty-marker", name, "Dirty-marker entry exists; contents were not opened.");
                    if (kind == "build-temporary") Issue("build-temporary", name, "Temporary build entry remains; abandonment/cleanup safety is not inferred.");
                }
                catch (Exception ex) when (IsReadFailure(ex))
                { _files.Add(new(name, kind, "unavailable", null, "unknown")); Issue("stat-failure", name, ex.Message); }
            }
        }
        catch (Exception ex) when (IsReadFailure(ex))
        { _inventoryComplete = false; Issue("inventory-failure", "", ex.Message); }
    }

    static bool IsReadFailure(Exception ex) => ex is CurioException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
