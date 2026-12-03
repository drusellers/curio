using System.Buffers.Binary;

namespace ACM.Curio;

/// <summary>
/// Immutable snapshot of a page's metadata and slot directory. Numeric fields
/// occupy bytes 12..20 of the page; entries follow at byte 20, all big-endian.
/// </summary>
public sealed class CurioSlotMetadata
{
    public const int Length = 8;
    public const int DirectoryStart = CurioPageHeader.Length + Length;

    CurioSlotMetadata(ushort freeSpaceStart, ushort freeSpaceEnd, CurioSlotEntry[] entries)
    {
        FreeSpaceStart = freeSpaceStart;
        FreeSpaceEnd = freeSpaceEnd;
        Entries = Array.AsReadOnly(entries);
    }

    public ushort SlotCount => (ushort)Entries.Count;
    public ushort FreeSpaceStart { get; }
    public ushort FreeSpaceEnd { get; }
    public ushort Reserved => 0;
    public int FreeSpace => FreeSpaceEnd - FreeSpaceStart;
    public IReadOnlyList<CurioSlotEntry> Entries { get; }

    internal static CurioSlotMetadata CreateEmpty() =>
        new(DirectoryStart, CurioPage.PageSize, []);

    /// <summary>Parses the complete payload after the 12-byte page header.</summary>
    public static CurioSlotMetadata From(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length != CurioPage.PageSize - CurioPageHeader.Length)
            throw new CurioException("Invalid slotted-page payload length.");

        var bytes = payload.Span;
        var count = BinaryPrimitives.ReadUInt16BigEndian(bytes[..2]);
        var start = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(2, 2));
        var end = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4, 2));
        var reserved = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(6, 2));

        // Validate before allocating entries or slicing untrusted offsets.
        if (reserved != 0 || start != DirectoryStart + count * CurioSlotEntry.Length ||
            start > end || end > CurioPage.PageSize)
            throw new CurioException("Invalid slotted-page metadata.");

        var entries = new CurioSlotEntry[count];
        var previousStart = CurioPage.PageSize;
        for (ushort index = 0; index < count; index++)
        {
            var offset = Length + index * CurioSlotEntry.Length;
            var entry = CurioSlotEntry.From(index, bytes.Slice(offset, CurioSlotEntry.Length));
            entries[index] = entry;
            // Tombstones keep their directory slot but occupy no record bytes.
            if (entry.IsDeleted) continue;
            // Live records pack backward in slot order, without gaps.
            if (entry.RecordStartOffset < end ||
                entry.RecordStartOffset + entry.RecordLength != previousStart)
                throw new CurioException("Invalid slotted-page record range.");
            previousStart = entry.RecordStartOffset;
        }

        if (previousStart != end)
            throw new CurioException("Invalid slotted-page free-space end.");

        return new CurioSlotMetadata(start, end, entries);
    }

    public void CopyTo(Span<byte> destination)
    {
        if (destination.Length < Length) throw new CurioException("Not enough space for slot metadata.");
        BinaryPrimitives.WriteUInt16BigEndian(destination[..2], SlotCount);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(2, 2), FreeSpaceStart);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(4, 2), FreeSpaceEnd);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(6, 2), Reserved);
    }
}
