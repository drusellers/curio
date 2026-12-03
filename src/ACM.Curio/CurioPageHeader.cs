using System.Buffers.Binary;

namespace ACM.Curio;

/// <summary>
/// | Byte range | Field | Encoding/value |
/// | --- | --- | --- |
/// | `0..4` | Magic | ASCII bytes `CUR0` |
/// | `4..6` | Format version | unsigned 16-bit integer, big-endian, value `2` |
/// | `6` | Page kind | unsigned byte, value `0` for `Empty` in this lesson |
/// | `7` | Reserved | byte value `0` |
/// | `8..12` | Page number | unsigned 32-bit integer, big-endian |
/// </summary>
public class CurioPageHeader
{
    public const int Length = 12;

    private static readonly byte[] Magic =
    [
        0x43, // C
        0x55, // U
        0x52, // R
        0x30 // 0
    ];

    public CurioFormatVersion FormatVersion { get; init; } = CurioFormatVersion.MutableSlots;
    
    public CurioPageKind PageKind { get; init; } = CurioPageKind.Empty;
    
    public byte Reserved { get; init; }
    public PageNumber PageNumber { get; init; }
    
    public static CurioPageHeader From(PageNumber pageNumber, ReadOnlySpan<byte> b)
    {
        if (b.Length != Length) throw new CurioException("Wrong Header Length");

        var actualMagic = b[..4];

        if (!actualMagic.SequenceEqual(Magic))
        {
            throw new CurioException("Bad Magic");
        }
        
        var version = b.Slice(4, 2); // 16 bit / big endian
        var pageKind = b.Slice(6,1);
        var reserved = b.Slice(7, 1);
        var pageNumberBytes = b.Slice(8, 4); // 32 bit integer / big endian

        var fv = BinaryPrimitives.ReadUInt16BigEndian(version);
        var pn = BinaryPrimitives.ReadUInt32BigEndian(pageNumberBytes);

        if (fv != (ushort)CurioFormatVersion.MutableSlots)
        {
            throw new CurioException("Unknown Format Version");
        }

        // how to make this work with Enum
        var pk = pageKind[0];
        if (pk != 0)
        {
            throw new CurioException("Unknown Page Kind");
        }

        var r = reserved[0];
        if (r != 0)
        {
            throw new CurioException("Unknown Reserved Byte");
        }
            
        if (pageNumber != pn)
        {
            throw new CurioException("Invalid Page Number");
        }
        
        return new CurioPageHeader
        {
            FormatVersion = (CurioFormatVersion)fv,
            PageKind = (CurioPageKind)pk,
            Reserved = r,
            PageNumber = pn,
        };
    }
    
    public ReadOnlyMemory<byte> ToMemory()
    {
        var m = new Memory<byte>(new byte[12]);
        CopyTo(m.Span);
        return m;
    }

    public void CopyTo(Span<byte> destination)
    {
        if (destination.Length < Length) throw new CurioException("Not enough span");
        
        // write magic
        Magic.CopyTo(destination);
        
        // format version
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(4,2), (ushort)FormatVersion);
        
        // page kind
        destination[6] = (byte)PageKind;
        
        // reserved
        destination[7] = Reserved;
        
        // Write Page Number
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(8,4), PageNumber);
    }

    
    public enum CurioPageKind : byte
    {
        Empty = 0
    }

    public enum CurioFormatVersion : ushort
    {
        Initial = 1,
        MutableSlots = 2
    }
}