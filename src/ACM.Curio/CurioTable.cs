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
        _ensureOpen = ensureOpen;
        _indexes = indexes;
    }

    public CurioTableDefinition Definition { get; }
    public CurioTableSchema Schema => Definition.Schema;
    internal string DatabaseIdentity => _directory.DirectoryPath;
    internal void EnsureOpen() => _ensureOpen();
    internal IDisposable EnterQueryRead() => _directory.EnterRead();

    public CurioRecordId Insert(CurioRecord record)
    {
        _ensureOpen();
        _directory.CheckMutation();
        Schema.Validate(record);
        var bytes = CurioRecordCodec.Encode(record);
        _indexes.CheckMutation(this, record);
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
        _indexes.CompleteMutation(Definition.Id);
        return new CurioRecordId(Definition.Id, destination.PageNumber, slot.Index);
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
        _ = DecodeRow(page, id.Slot);
        page.UpdateSlot(id.Slot, bytes);
        _indexes.BeginMutation(Definition.Id);
        file.Write(page);
        file.Flush();
        _indexes.CompleteMutation(Definition.Id);
    }

    public void Delete(CurioRecordId id)
    {
        CheckId(id);
        _directory.CheckMutation();
        _indexes.CheckMutation(this, null);
        using var file = _directory.OpenTableFile(Definition.Id);
        var page = file.Read(id.Page);
        _ = DecodeRow(page, id.Slot);
        page.DeleteSlot(id.Slot);
        _indexes.BeginMutation(Definition.Id);
        file.Write(page);
        file.Flush();
        _indexes.CompleteMutation(Definition.Id);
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
