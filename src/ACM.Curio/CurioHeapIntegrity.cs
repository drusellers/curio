namespace ACM.Curio;

/// <summary>Bounded, read-only heap/page/record/schema validation. Never repairs or reads index nodes. See HEAP-CHECK.md.</summary>
public static class CurioHeapIntegrity
{
    public static CurioHeapReport Inspect(string directory, string table, CurioHeapBudget? budget = null, CurioAuditBudget? metadataBudget = null)
    {
        ValidateArguments(table, budget ??= new());
        return CurioOwnershipAudit.InspectWith(directory, metadataBudget, report => InspectOwned(report, table, budget));
    }

    static void ValidateArguments(string table, CurioHeapBudget budget)
    {
        CurioTableSchema.ValidateName(table);
        if (budget.MaxPages <= 0 || budget.MaxSlots <= 0 || budget.MaxBytes <= 0 || budget.MaxIssues <= 0)
            throw new ArgumentOutOfRangeException(nameof(budget), "Heap limits must be positive.");
    }

    internal static CurioHeapReport InspectOwned(CurioOwnershipReport ownership, string name, CurioHeapBudget? budget = null)
    {
        ValidateArguments(name, budget ??= new());
        var issues = new List<CurioHeapIssue>(); var pages = 0; var slots = 0; var deleted = 0; var valid = 0; long bytes = 0;
        var complete = true;
        var table = ownership.TablesCatalog.Status == "complete" ?
            ownership.Tables.SingleOrDefault(row => !row.Retired && string.Equals(row.Definition.Schema.Name, name, StringComparison.OrdinalIgnoreCase))?.Definition : null;
        var file = table is null ? "" : $"table-{table.Id:x8}.dat";
        CurioHeapReport Finish() => new(ownership, table, file, complete, budget, pages, slots, deleted, valid, bytes, issues.AsReadOnly());
        bool Add(string code, uint? page, ushort? slot, string message)
        {
            if (issues.Count == budget.MaxIssues) { complete = false; return false; }
            issues.Add(new(code, file, page, slot, message)); return true;
        }
        if (table is null)
        { complete = false; Add("untrusted-target", null, null, "A complete present catalog and a live target schema are required; no schema is inferred."); return Finish(); }
        var entry = ownership.Files.SingleOrDefault(entry => entry.Name == file);
        if (entry?.PathKind != "regular" || entry.Ownership != "live")
        { complete = false; Add("unsafe-target", null, null, "Target file must be present, trusted, regular and non-symlink."); return Finish(); }
        try
        {
            var path = Path.Combine(ownership.Directory, file); var info = new FileInfo(path);
            if (info.LinkTarget is not null || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new CurioException("Target path changed to a non-regular entry.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            if (length % CurioPage.PageSize != 0 || length / CurioPage.PageSize > uint.MaxValue)
            { complete = false; Add("file-length", null, null, "Heap length is misaligned or outside page-number range."); return Finish(); }
            var buffer = new byte[CurioPage.PageSize];
            for (uint number = 0; number < length / CurioPage.PageSize; number++)
            {
                if (pages == budget.MaxPages || CurioPage.PageSize > budget.MaxBytes - bytes)
                { complete = false; Add("work-limit", number, null, "Heap page/byte limit reached; remaining pages were not inspected."); return Finish(); }
                pages++;
                stream.ReadExactly(buffer); bytes += CurioPage.PageSize;
                CurioPage page;
                try { page = new CurioPage(number, buffer); }
                catch (CurioException ex) { if (!Add("page", number, null, ex.Message)) return Finish(); continue; }
                foreach (var slot in page.SlotMeta.Entries)
                {
                    if (slots == budget.MaxSlots)
                    { complete = false; Add("work-limit", number, slot.Index, "Slot limit reached; remaining slots were not inspected."); return Finish(); }
                    slots++;
                    if (slot.IsDeleted) { deleted++; continue; }
                    try { table.Schema.Validate(CurioRecordCodec.Decode(page.ReadSlot(slot.Index).Span)); valid++; }
                    catch (CurioException ex) { if (!Add("record", number, slot.Index, ex.Message)) return Finish(); }
                }
            }
        }
        catch (Exception ex) when (ex is CurioException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { complete = false; Add("read", pages == 0 ? null : (uint)(pages - 1), null, ex.Message); }
        return Finish();
    }
}
