using ACM.Curio.Indexes;

namespace ACM.Curio;

/// <summary>A schema-validated, unordered heap of typed records in its own page file.</summary>
public sealed class CurioTable
{
    readonly CurioDirectory _directory;
    readonly Action _ensureOpen;
    readonly CurioIndexCatalog _indexes;

    internal CurioTable(CurioDirectory directory, CurioTableDefinition definition, Action ensureOpen, CurioIndexCatalog indexes)
    {
        _directory = directory;
        Definition = definition;
        var generation = directory.Generation;
        _ensureOpen = () => { ensureOpen(); if (generation != directory.Generation) throw new CurioException("Reopen table handles after transaction publication."); directory.CheckTable(definition.Id); };
        _indexes = indexes;
    }

    public CurioTableDefinition Definition { get; }
    public CurioTableSchema Schema => Definition.Schema;
    internal string DatabaseIdentity => _directory.DirectoryPath;
    internal void EnsureOpen() => _ensureOpen();
    internal IDisposable EnterQueryRead() => _directory.EnterRead();

    /// <summary>Non-writing insert preflight: ownership, schema/size, index health/files/key limits.
    /// Reads metadata, not heap rows; it cannot guarantee that a later write or rebuild succeeds.</summary>
    public void ValidateInsert(CurioRecord record)
    {
        _ensureOpen();
        _directory.CheckMutation();
        Schema.Validate(record);
        _indexes.CheckMutation(this, record);
    }

    public CurioRecordId Insert(CurioRecord record)
    {
        ValidateInsert(record);
        var bytes = CurioRecordCodec.Encode(record);
        using var file = _directory.OpenTableFile(Definition.Id);
        CurioPage? destination = null;
        for (uint number = 0; number < file.PageCount; number++)
        {
            var page = file.Read(number);
            if (page.SlotMeta.FreeSpace >= bytes.Length + CurioSlotEntry.Length) { destination = page; break; }
        }
        _indexes.BeginMutation(Definition.Id);
        destination ??= file.Append();
        var slot = destination.WriteSlot(bytes);
        file.Write(destination);
        file.Flush();
        var id = new CurioRecordId(Definition.Id, destination.PageNumber, slot.Index);
        _indexes.CompleteMutation(Definition.Id, id, null, record);
        return id;
    }

    public CurioRecord Read(CurioRecordId id)
    {
        CheckId(id);
        using var file = _directory.OpenTableFile(Definition.Id);
        return DecodeRow(file.Read(id.Page), id.Slot);
    }

    public IReadOnlyList<CurioTableRow> Scan() => EnumerateRows().ToList().AsReadOnly();

    /// <summary>Pull-based scan; dispose its enumerator to release the read scope.</summary>
    public IEnumerable<CurioTableRow> EnumerateRows()
    {
        _ensureOpen();
        using var scope = _directory.EnterRead();
        using var file = _directory.OpenTableFile(Definition.Id);
        var pageCount = file.PageCount;
        for (uint number = 0; number < pageCount; number++)
        {
            var page = file.Read(number);
            foreach (var entry in page.SlotMeta.Entries)
            {
                if (entry.IsDeleted) continue;
                _ensureOpen();
                yield return new CurioTableRow(new CurioRecordId(Definition.Id, number, entry.Index), DecodeRow(page, entry.Index));
            }
        }
    }

    /// <summary>Validate a captured update batch without publishing pages. Simulates each page's
    /// replacements in supplied order, so combined growth is checked, not just each row in isolation.
    /// Call only after disposing read cursors. Metadata/grouping costs are not a CLR heap budget.</summary>
    public void ValidateUpdates(IReadOnlyList<CurioTableRow> replacements)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        _ensureOpen(); _directory.CheckMutation();
        _indexes.CheckMutation(this, null);
        var ids = new HashSet<CurioRecordId>();
        foreach (var row in replacements)
        {
            ArgumentNullException.ThrowIfNull(row);
            CheckId(row.Id);
            if (!ids.Add(row.Id)) throw new CurioException("Duplicate update target ID.");
            Schema.Validate(row.Record);
            _indexes.CheckMutation(this, row.Record);
        }
        if (replacements.Count == 0) return;
        using var file = _directory.OpenTableFile(Definition.Id);
        foreach (var group in replacements.GroupBy(row => row.Id.Page))
        {
            // Buffered reads are caller-owned snapshots; no Write/MarkDirty/flush is performed.
            var page = file.Read(group.Key);
            foreach (var row in group)
            {
                _ = DecodeRow(page, row.Id.Slot);
                page.UpdateSlot(row.Id.Slot, CurioRecordCodec.Encode(row.Record));
            }
        }
    }

    /// <summary>Updates in place by ID; growth must fit on the original page. No relocation.</summary>
    public void Update(CurioRecordId id, CurioRecord record)
    {
        CheckId(id);
        _directory.CheckMutation();
        Schema.Validate(record);
        var bytes = CurioRecordCodec.Encode(record);
        _indexes.CheckMutation(this, record);
        using var file = _directory.OpenTableFile(Definition.Id);
        var page = file.Read(id.Page);
        var before = DecodeRow(page, id.Slot);
        page.UpdateSlot(id.Slot, bytes);
        _indexes.BeginMutation(Definition.Id);
        file.Write(page);
        file.Flush();
        _indexes.CompleteMutation(Definition.Id, id, before, record);
    }

    /// <summary>Validate a captured delete batch on private page snapshots without publishing.
    /// Checks unique/live/owned IDs, ownership and index restrictions; no rollback guarantee.</summary>
    public void ValidateDeletes(IReadOnlyList<CurioRecordId> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _ensureOpen(); _directory.CheckMutation();
        _indexes.CheckMutation(this, null);
        var ids = new HashSet<CurioRecordId>();
        foreach (var id in targets)
        {
            CheckId(id);
            if (!ids.Add(id)) throw new CurioException("Duplicate delete target ID.");
        }
        if (targets.Count == 0) return;
        using var file = _directory.OpenTableFile(Definition.Id);
        foreach (var group in targets.GroupBy(id => id.Page))
        {
            var page = file.Read(group.Key);
            foreach (var id in group)
            {
                _ = DecodeRow(page, id.Slot);
                page.DeleteSlot(id.Slot);
            }
        }
    }

    public void Delete(CurioRecordId id)
    {
        CheckId(id);
        _directory.CheckMutation();
        _indexes.CheckMutation(this, null);
        using var file = _directory.OpenTableFile(Definition.Id);
        var page = file.Read(id.Page);
        var before = DecodeRow(page, id.Slot);
        page.DeleteSlot(id.Slot);
        _indexes.BeginMutation(Definition.Id);
        file.Write(page);
        file.Flush();
        _indexes.CompleteMutation(Definition.Id, id, before, null);
    }

    /// <summary>Read a page for diagnostics; mutations to it are not written back by this API.</summary>
    public CurioPage ReadPage(uint number)
    {
        _ensureOpen();
        using var file = _directory.OpenTableFile(Definition.Id);
        return file.Read(number);
    }

    void CheckId(CurioRecordId id)
    {
        _ensureOpen();
        if (id.TableId != Definition.Id) throw new CurioException("Record ID belongs to a different table.");
    }

    CurioRecord DecodeRow(CurioPage page, ushort slot)
    {
        var record = CurioRecordCodec.Decode(page.ReadSlot(slot).Span);
        Schema.Validate(record);
        return record;
    }
}
