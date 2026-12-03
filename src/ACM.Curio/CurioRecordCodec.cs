using System.Buffers.Binary;
using System.Text;

using ACM.Curio.Types;

namespace ACM.Curio;

/// <summary>Deterministic typed record encoding, independent of the page header. See FORMAT.md.</summary>
public static class CurioRecordCodec
{
    public const byte Version = 1;
    public const int HeaderSize = 7;
    public const int MaxEncodedSize = CurioPage.PageSize - CurioSlotMetadata.DirectoryStart - CurioSlotEntry.Length;
    static readonly UTF8Encoding Utf8 = new(false, true);
    static ReadOnlySpan<byte> Magic => "CRR0"u8;

    public static int GetEncodedSize(CurioRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Values.Count > ushort.MaxValue) throw new CurioException("Too many record fields.");
        var size = HeaderSize;
        foreach (var value in record.Values)
        {
            size += value switch
            {
                CurioValue.NullValue => 1,
                CurioValue.Int64 or CurioValue.DateTimeValue or CurioValue.Duration => 9,
                CurioValue.DateTimeZ => 11,
                CurioValue.Text text => 3 + TextByteCount(text.Value),
                _ => throw new CurioException("Unsupported record value type."),
            };
            if (size > MaxEncodedSize) throw new CurioException("Typed record exceeds the 4072-byte record limit.");
        }
        return size;
    }

    static int TextByteCount(string value)
    {
        // UTF-8 is at least as large as the UTF-16 code-unit count. Bound work
        // before byte counting and keep size arithmetic below page-sized limits.
        if (value.Length > MaxEncodedSize) throw new CurioException("Text exceeds the record limit.");
        try { return Utf8.GetByteCount(value); }
        catch (EncoderFallbackException) { throw new CurioException("Text contains invalid Unicode."); }
    }

    public static byte[] Encode(CurioRecord record)
    {
        var encoded = new byte[GetEncodedSize(record)];
        Magic.CopyTo(encoded);
        encoded[4] = Version;
        BinaryPrimitives.WriteUInt16BigEndian(encoded.AsSpan(5, 2), (ushort)record.Values.Count);
        var offset = HeaderSize;
        foreach (var value in record.Values)
        {
            switch (value)
            {
                case CurioValue.NullValue:
                    encoded[offset++] = 0;
                    break;
                case CurioValue.Int64 integer:
                    encoded[offset++] = 1;
                    BinaryPrimitives.WriteInt64BigEndian(encoded.AsSpan(offset, 8), integer.Value);
                    offset += 8;
                    break;
                case CurioValue.DateTimeValue local:
                    encoded[offset++] = 3;
                    BinaryPrimitives.WriteInt64BigEndian(encoded.AsSpan(offset, 8), local.Value.Ticks); offset += 8;
                    break;
                case CurioValue.DateTimeZ zoned:
                    encoded[offset++] = 4;
                    BinaryPrimitives.WriteInt64BigEndian(encoded.AsSpan(offset, 8), zoned.UtcTicks); offset += 8;
                    BinaryPrimitives.WriteInt16BigEndian(encoded.AsSpan(offset, 2), zoned.OffsetMinutes); offset += 2;
                    break;
                case CurioValue.Duration duration:
                    encoded[offset++] = 5;
                    BinaryPrimitives.WriteInt64BigEndian(encoded.AsSpan(offset, 8), duration.Value.Ticks); offset += 8;
                    break;
                case CurioValue.Text text:
                    encoded[offset++] = 2;
                    var length = Utf8.GetByteCount(text.Value);
                    BinaryPrimitives.WriteUInt16BigEndian(encoded.AsSpan(offset, 2), (ushort)length);
                    offset += 2;
                    offset += Utf8.GetBytes(text.Value.AsSpan(), encoded.AsSpan(offset, length));
                    break;
            }
        }
        return encoded;
    }

    public static CurioRecord Decode(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length < HeaderSize || encoded.Length > MaxEncodedSize)
            throw new CurioException("Invalid typed record length.");
        if (!encoded[..4].SequenceEqual(Magic)) throw new CurioException("Invalid typed record magic.");
        if (encoded[4] != Version) throw new CurioException("Unsupported typed record version.");
        var count = BinaryPrimitives.ReadUInt16BigEndian(encoded.Slice(5, 2));
        // Every field needs at least one tag byte. Check before allocating.
        if (count > encoded.Length - HeaderSize) throw new CurioException("Truncated typed record fields.");
        var values = new CurioValue[count];
        var offset = HeaderSize;
        for (var index = 0; index < count; index++)
        {
            var tag = Take(encoded, ref offset, 1)[0];
            switch (tag)
            {
                case 0:
                    values[index] = CurioValue.Null;
                    break;
                case 1:
                    values[index] = new CurioValue.Int64(BinaryPrimitives.ReadInt64BigEndian(Take(encoded, ref offset, 8)));
                    break;
                case 2:
                    var length = BinaryPrimitives.ReadUInt16BigEndian(Take(encoded, ref offset, 2));
                    var text = Take(encoded, ref offset, length);
                    try { values[index] = new CurioValue.Text(Utf8.GetString(text)); }
                    catch (DecoderFallbackException) { throw new CurioException("Invalid UTF-8 in typed record."); }
                    break;
                case 3:
                case 4:
                case 5:
                    var ticks = BinaryPrimitives.ReadInt64BigEndian(Take(encoded, ref offset, 8));
                    var minutes = tag == 4 ? BinaryPrimitives.ReadInt16BigEndian(Take(encoded, ref offset, 2)) : (short)0;
                    try
                    {
                        values[index] = tag switch
                        {
                            3 => new CurioValue.DateTimeValue(new DateTime(ticks, DateTimeKind.Unspecified)),
                            4 when minutes is >= -840 and <= 840 => new CurioValue.DateTimeZ(new DateTimeOffset(ticks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(minutes))),
                            5 => new CurioValue.Duration(TimeSpan.FromTicks(ticks)),
                            _ => throw new CurioException("Invalid datetimez offset."),
                        };
                    }
                    catch (ArgumentException) { throw new CurioException("Invalid temporal ticks or local/UTC range."); }
                    break;
                default:
                    throw new CurioException($"Unknown typed record tag: {tag}.");
            }
        }
        if (offset != encoded.Length) throw new CurioException("Trailing bytes after typed record.");
        return new CurioRecord(values);
    }

    static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> encoded, ref int offset, int length)
    {
        if (length > encoded.Length - offset) throw new CurioException("Truncated typed record field.");
        var result = encoded.Slice(offset, length);
        offset += length;
        return result;
    }
}
