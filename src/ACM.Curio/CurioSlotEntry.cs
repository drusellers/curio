using System.Buffers.Binary;

namespace ACM.Curio;

/// <summary>
/// | `0..2` | Record start offset | unsigned 16-bit big-endian absolute page offset |
/// | `2..4` | Record length | unsigned 16-bit big-endian byte count |
/// </summary>
public class CurioSlotEntry
{
    /// <summary>
    /// 4 bytes (32 bits)
    /// </summary>
    public const int Length = 4;
    
    public required ushort Index { get; init; }
    public required ushort RecordStartOffset { get; init; }
    public required ushort RecordLength { get; init; }

    /// <summary>A tombstone is exactly (offset=0, length=0), never a live empty record.</summary>
    public bool IsDeleted => RecordStartOffset == 0 && RecordLength == 0;
    
    
    public static CurioSlotEntry From(ushort index, ReadOnlySpan<byte> b)
    {
        if (b.Length != Length) throw new CurioException("Wrong Curio Entry Length");

        var rsoSlice = b[..2];
        var rlSlice = b.Slice(2,2);
        
        var rso = BinaryPrimitives.ReadUInt16BigEndian(rsoSlice);
        var rl = BinaryPrimitives.ReadUInt16BigEndian(rlSlice);
        
        return new CurioSlotEntry
        {
            Index = index,
            RecordStartOffset = rso,
            RecordLength = rl,
        };
    }
    
    public void CopyTo(Span<byte> destination)
    {
        if (destination.Length < Length) throw new CurioException("Not enough span for Entry");
        
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(0,2), RecordStartOffset);
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(2,2), RecordLength);
    }
}
