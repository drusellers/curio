using System.Buffers.Binary;

namespace ACM.Curio;

/// 12..14 - slot count 
/// 14..16 - free space start
/// 16..18 - free space end
/// 18..20 - reserved
public class CurioSlotMetadata(ushort freeSpaceStart, ushort freeSpaceEnd, ushort reserved)
{
    public const int Length = 8;

    public ushort SlotCount => (ushort)Entries.Count;
    public ushort FreeSpaceStart { get; internal set; } = freeSpaceStart;
    public ushort FreeSpaceEnd { get; internal set; } = freeSpaceEnd;
    public ushort Reserved { get; internal set; } = reserved;

    public List<CurioSlotEntry> Entries { get; } = new();
    
    public static CurioSlotMetadata From(Memory<byte> b)
    {
        if (b.Length != Length) throw new CurioException("Bad Slot Metadata Span Length");

        var slotCount = BinaryPrimitives.ReadUInt16BigEndian(b.Slice(0, 2).Span);
        var freeSpaceStart = BinaryPrimitives.ReadUInt16BigEndian(b.Slice(2, 2).Span);
        var freeSpaceEnd = BinaryPrimitives.ReadUInt16BigEndian(b.Slice(4, 2).Span);
        var reserved = BinaryPrimitives.ReadUInt16BigEndian(b.Slice(6, 2).Span);

        // if its zero then we are a new page
        if (freeSpaceStart == 0) freeSpaceStart = CurioPageHeader.Length + Length;
        if (freeSpaceEnd == 0) freeSpaceEnd = CurioPage.PageSize;
        
        // TODO: Now Read the Slot Data (each count is 4 bytes)
        var md =  new CurioSlotMetadata(freeSpaceStart, freeSpaceEnd, reserved);

        return md;
    }

    public void CopyTo(Span<byte> destination)
    {
        if (destination.Length < Length) throw new CurioException("Not enough span");
        
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(0,2), SlotCount);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(2,2), FreeSpaceStart);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(4,2), FreeSpaceEnd);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(6,2), Reserved);
    }

    
    public CurioSlotEntry AddSlot(ushort length)
    {
        var currentIndex = (ushort)Entries.Count;

        var recordStartOffset = (ushort)(FreeSpaceEnd - length);
        
        // calculate offset
        var entry = new CurioSlotEntry
        {
            Index = currentIndex,
            RecordStartOffset = recordStartOffset,
            RecordLength = length,
        };

        Entries.Add(entry);
        return entry;
    }
}