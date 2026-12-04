using ACM.Curio.Indexes;
using ACM.Curio.Types;

namespace ACM.Curio;

public sealed partial class CurioOwnershipAudit
{
    CurioAuditCatalog ReadCatalog(string name, string identity, bool indexCatalog)
    {
        var observed = 0; int? version = null; uint highWater = 0;
        var entry = _files.SingleOrDefault(file => file.Name == name);
        if (entry is null)
            return new(name, _inventoryComplete ? "absent" : "unavailable", null, null, 0);
        if (entry.PathKind != "regular")
            return new(name, "unavailable", null, null, 0);
        var ids = new HashSet<uint>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (entry.Length == 0 || entry.Length % CurioPage.PageSize != 0) throw new CurioException("Catalog is empty or misaligned.");
            // Read-only BCL handles: no CurioFile.Open, buffered file, cache eviction, Flush or bootstrap.
            var info = new FileInfo(Path.Combine(_path, name));
            if (info.LinkTarget is not null || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new CurioException("Catalog path changed to a non-regular entry.");
            using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length == 0 || stream.Length % CurioPage.PageSize != 0) throw new CurioException("Catalog is empty or misaligned.");
            var buffer = new byte[CurioPage.PageSize];
            for (long number = 0; number < stream.Length / CurioPage.PageSize; number++)
            {
                if (_pages == _budget.MaxCatalogPages)
                { Issue("page-limit", name, "Total catalog page limit reached; metadata observations are partial."); return new(name, "limit", version, null, observed); }
                stream.ReadExactly(buffer); _pages++;
                var page = new CurioPage((uint)number, buffer);
                if (number == 0 && page.SlotMeta.SlotCount == 0) throw new CurioException("Missing catalog bootstrap.");
                foreach (var slot in page.SlotMeta.Entries)
                {
                    if (slot.IsDeleted) throw new CurioException("Catalog slot tombstones are unsupported.");
                    if (number == 0 && slot.Index == 0)
                    { version = CurioCatalogRetirement.ReadVersion(CurioRecordCodec.Decode(page.ReadSlot(0).Span), identity); continue; }
                    if (_definitions == _budget.MaxDefinitions)
                    { Issue("definition-limit", name, "Total definition limit reached; metadata observations are partial."); return new(name, "limit", version, null, observed); }
                    _definitions++;
                    var bytes = page.ReadSlot(slot.Index); var record = CurioRecordCodec.Decode(bytes.Span);
                    if (record.Values.Count == 0 || record.Values[0] is not CurioValue.Int64 signedId)
                        throw new CurioException("Invalid catalog definition ID.");
                    var retired = signedId.Value < 0;
                    if (retired && version != 2) throw new CurioException("Negative retired IDs require catalog version 2.");
                    uint id; string objectName;
                    CurioAuditIndex? index = null; CurioAuditTable? table = null;
                    if (indexCatalog)
                    {
                        var definition = CurioIndexDefinitionCodec.Decode(record); id = definition.Id; objectName = definition.Name;
                        index = new(definition, retired);
                    }
                    else
                    {
                        var definition = CurioCatalogCodec.Decode(bytes.Span); id = definition.Id; objectName = definition.Schema.Name;
                        table = new(definition, retired);
                    }
                    if (!ids.Add(id)) throw new CurioException("Duplicate absolute catalog ID.");
                    if (!retired && !names.Add(objectName)) throw new CurioException("Duplicate live catalog name.");
                    highWater = Math.Max(highWater, id);
                    if (index is not null) _indexes.Add(index);
                    if (table is not null) _tables.Add(table);
                    observed++;
                }
            }
            return new(name, "complete", version, highWater, observed);
        }
        catch (Exception ex) when (IsReadFailure(ex))
        { Issue("catalog-unreadable", name, ex.Message); return new(name, "invalid", version, null, observed); }
    }
}
