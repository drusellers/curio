using System.Buffers.Binary;

namespace ACM.Curio;

public class CurioPage
{
    public const int PageSize = 4096;
    Memory<byte> _pageData;

    public CurioPage(PageNumber pageNumber, Memory<byte> buff)
    {
        if (buff.Length != PageSize) throw new CurioException("Bad Buffer");

        PageNumber = pageNumber;
        Header = CurioPageHeader.From(pageNumber, buff.Span[..CurioPageHeader.Length]);
        _ = CurioSlotMetadata.From(buff[CurioPageHeader.Length..]);
        // The page owns its storage; the caller cannot mutate it through buff.
        _pageData = buff.ToArray();
    }

    public PageNumber PageNumber { get; }
    public CurioPageHeader Header { get; }
    public CurioSlotMetadata SlotMeta => CurioSlotMetadata.From(Payload());

    public static Offset CalculateOffset(uint pageNumber) =>
        new(PageSize * pageNumber, PageSize * (pageNumber + 1), PageSize);

    public static Offset CalculateOffset(PageNumber pageNumber) => CalculateOffset((uint)pageNumber);

    public static Memory<byte> CreatePageMemory(PageNumber pageNumber)
    {
        var memory = new Memory<byte>(new byte[PageSize]);
        new CurioPageHeader { PageNumber = pageNumber }.CopyTo(memory.Span);
        CurioSlotMetadata.CreateEmpty().CopyTo(memory.Span[CurioPageHeader.Length..]);
        return memory;
    }

    public static Memory<byte> CreateEmptyPageMemory() => new byte[PageSize];

    /// <summary>Read-only view including slot metadata, directory, free space, and records.</summary>
    public ReadOnlyMemory<byte> Payload() => _pageData[CurioPageHeader.Length..];

    /// <summary>
    /// Copies a record into the page and returns its stable zero-based slot.
    /// Empty records are allowed and consume one slot entry. Rejected inserts
    /// leave all page bytes unchanged; no disk I/O is performed here.
    /// </summary>
    public CurioSlotEntry WriteSlot(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var metadata = SlotMeta;
        if (data.Length > metadata.FreeSpace - CurioSlotEntry.Length)
            throw new CurioException("Record does not fit in the page.");

        var entry = new CurioSlotEntry
        {
            Index = metadata.SlotCount,
            RecordStartOffset = (ushort)(metadata.FreeSpaceEnd - data.Length),
            RecordLength = (ushort)data.Length,
        };

        // All validation and allocation precedes mutation. The following slices
        // and writes are bounded by the validated free-space calculation.
        data.AsSpan().CopyTo(_pageData.Span.Slice(entry.RecordStartOffset, entry.RecordLength));
        entry.CopyTo(_pageData.Span.Slice(metadata.FreeSpaceStart, CurioSlotEntry.Length));
        var header = _pageData.Span.Slice(CurioPageHeader.Length, CurioSlotMetadata.Length);
        BinaryPrimitives.WriteUInt16BigEndian(header[..2], (ushort)(metadata.SlotCount + 1));
        BinaryPrimitives.WriteUInt16BigEndian(header.Slice(2, 2), (ushort)(metadata.FreeSpaceStart + CurioSlotEntry.Length));
        BinaryPrimitives.WriteUInt16BigEndian(header.Slice(4, 2), entry.RecordStartOffset);
        return entry;
    }

    // In-memory operations complete synchronously; these wrappers preserve the async API.
    public Task<CurioSlotEntry> WriteSlotAsync(byte[] data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(WriteSlot(data));
    }

    /// <summary>
    /// Replaces a live record without changing its slot ID. Reclaims space by
    /// repacking into a new buffer; failure leaves the original page unchanged.
    /// Previously returned views retain their original bytes.
    /// </summary>
    public void UpdateSlot(ushort slotIndex, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var metadata = SlotMeta;
        var entry = RequireLiveSlot(metadata, slotIndex);
        if (data.Length > metadata.FreeSpace + entry.RecordLength)
            throw new CurioException("Updated record does not fit in the page.");
        Rebuild(metadata, slotIndex, data);
    }

    /// <summary>
    /// Marks a live slot deleted and reclaims its record bytes. Slot IDs are
    /// never renumbered or reused. Deleting an already deleted slot is an error.
    /// </summary>
    public void DeleteSlot(ushort slotIndex)
    {
        var metadata = SlotMeta;
        RequireLiveSlot(metadata, slotIndex);
        Rebuild(metadata, slotIndex, null);
    }

    public Task UpdateSlotAsync(ushort slotIndex, byte[] data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        UpdateSlot(slotIndex, data);
        return Task.CompletedTask;
    }

    public Task DeleteSlotAsync(ushort slotIndex, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        DeleteSlot(slotIndex);
        return Task.CompletedTask;
    }

    static CurioSlotEntry RequireLiveSlot(CurioSlotMetadata metadata, ushort slotIndex)
    {
        if (slotIndex >= metadata.SlotCount) throw new CurioException("Invalid slot identifier.");
        var entry = metadata.Entries[slotIndex];
        if (entry.IsDeleted) throw new CurioException("Slot has been deleted.");
        return entry;
    }

    // null means deletion; an empty array remains a live empty record.
    void Rebuild(CurioSlotMetadata metadata, ushort slotIndex, byte[]? replacement)
    {
        var rebuilt = new byte[PageSize];
        _pageData.Span[..CurioPageHeader.Length].CopyTo(rebuilt);
        var cursor = PageSize;
        foreach (var entry in metadata.Entries)
        {
            var deleted = entry.IsDeleted || (entry.Index == slotIndex && replacement is null);
            var length = 0;
            if (!deleted)
            {
                ReadOnlySpan<byte> record = entry.Index == slotIndex
                    ? replacement.AsSpan()
                    : _pageData.Span.Slice(entry.RecordStartOffset, entry.RecordLength);
                length = record.Length;
                cursor -= length;
                record.CopyTo(rebuilt.AsSpan(cursor, length));
            }
            new CurioSlotEntry
            {
                Index = entry.Index,
                RecordStartOffset = deleted ? (ushort)0 : (ushort)cursor,
                RecordLength = (ushort)length,
            }.CopyTo(rebuilt.AsSpan(CurioSlotMetadata.DirectoryStart + entry.Index * CurioSlotEntry.Length, CurioSlotEntry.Length));
        }

        var header = rebuilt.AsSpan(CurioPageHeader.Length, CurioSlotMetadata.Length);
        BinaryPrimitives.WriteUInt16BigEndian(header[..2], metadata.SlotCount);
        BinaryPrimitives.WriteUInt16BigEndian(header.Slice(2, 2), metadata.FreeSpaceStart);
        BinaryPrimitives.WriteUInt16BigEndian(header.Slice(4, 2), (ushort)cursor);
        // Validate the complete candidate before replacing the page's storage.
        _ = CurioSlotMetadata.From(rebuilt.AsMemory(CurioPageHeader.Length));
        _pageData = rebuilt;
    }

    /// <summary>
    /// Returns a read-only view backed by the current page buffer. Inserts do
    /// not overwrite existing records; updates/deletes replace the buffer, so
    /// retained views keep their old bytes rather than tracking later mutations.
    /// </summary>
    public ReadOnlyMemory<byte> ReadSlot(ushort slotIndex)
    {
        var entry = RequireLiveSlot(SlotMeta, slotIndex);
        return _pageData.Slice(entry.RecordStartOffset, entry.RecordLength);
    }

    public Task<ReadOnlyMemory<byte>> ReadSlotAsync(ushort slotIndex, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(ReadSlot(slotIndex));
    }

    internal void WriteTo(Action<Memory<byte>> action) => action(_pageData);

    internal Task WriteToAsync(Func<Memory<byte>, CancellationToken, Task> action, CancellationToken ct = default) =>
        action(_pageData, ct);

    public int MemoryLength => _pageData.Length;
    public ReadOnlyMemory<byte> Mem => _pageData;
}
