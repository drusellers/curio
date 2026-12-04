using System.Buffers.Binary;
using System.Text;

namespace ACM.Curio;

internal ref struct CurioWalMetadataReader(ReadOnlySpan<byte> bytes)
{
    ReadOnlySpan<byte> _remaining = bytes;
    internal ReadOnlySpan<byte> Take(int length)
    {
        if (length < 0 || length > _remaining.Length) throw new CurioException("Truncated WAL metadata.");
        var result = _remaining[..length]; _remaining = _remaining[length..]; return result;
    }
    internal byte Byte() => Take(1)[0];
    internal ushort UInt16() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
    internal int Int32() => BinaryPrimitives.ReadInt32BigEndian(Take(4));
    internal long Int64() => BinaryPrimitives.ReadInt64BigEndian(Take(8));
    internal Guid Guid() => new(Take(16), bigEndian: true);
    internal string Digest() => Convert.ToHexString(Take(32));
    internal string Name()
    {
        var count = Byte(); if (count is < 1 or > 26) throw new CurioException("Invalid WAL metadata name length.");
        var data = Take(count); foreach (var value in data) if (value > 127) throw new CurioException("Non-ASCII WAL metadata name.");
        return Encoding.ASCII.GetString(data);
    }
    internal void Finish() { if (!_remaining.IsEmpty) throw new CurioException("Trailing WAL metadata."); }
}
