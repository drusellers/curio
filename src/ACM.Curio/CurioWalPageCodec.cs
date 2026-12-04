using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ACM.Curio;

/// <summary>Executable candidate format contract only. No live reader/writer or migration invokes it. See WAL-PAGES.md.</summary>
internal static class CurioWalPageCodec
{
    internal const int HeaderLength = 80;
    internal const int PayloadCapacity = CurioPage.PageSize - HeaderLength;
    internal const ushort Version = 3;

    internal static byte[] Encode(Guid fileIdentity, uint pageNumber, long lsn, ReadOnlySpan<byte> payload)
    {
        if (fileIdentity == Guid.Empty) throw new ArgumentException("File incarnation must be nonempty.", nameof(fileIdentity));
        if (lsn < 0) throw new ArgumentOutOfRangeException(nameof(lsn));
        if (payload.Length > PayloadCapacity) throw new ArgumentOutOfRangeException(nameof(payload));
        var bytes = new byte[CurioPage.PageSize];
        "CUR0"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), Version);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), pageNumber);
        fileIdentity.TryWriteBytes(bytes.AsSpan(12, 16), bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(28, 8), lsn);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(36, 4), payload.Length);
        payload.CopyTo(bytes.AsSpan(HeaderLength));
        Digest(bytes).CopyTo(bytes, 48);
        return bytes;
    }

    internal static CurioWalPage Decode(Guid expectedFile, uint expectedPage, ReadOnlySpan<byte> bytes)
    {
        if (expectedFile == Guid.Empty) throw new ArgumentException("Expected file incarnation must be nonempty.", nameof(expectedFile));
        if (bytes.Length != CurioPage.PageSize) throw new CurioException("Invalid WAL page length.");
        if (!bytes[..4].SequenceEqual("CUR0"u8) || BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(4, 2)) != Version ||
            bytes[6] != 0 || bytes[7] != 0 || bytes.Slice(40, 8).IndexOfAnyExcept((byte)0) >= 0)
            throw new CurioException("Unsupported WAL page framing/version/kind/flags.");
        var identity = new Guid(bytes.Slice(12, 16), bigEndian: true);
        var number = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(8, 4));
        var lsn = BinaryPrimitives.ReadInt64BigEndian(bytes.Slice(28, 8));
        var length = BinaryPrimitives.ReadInt32BigEndian(bytes.Slice(36, 4));
        if (identity != expectedFile || number != expectedPage) throw new CurioException("WAL page identity mismatch.");
        if (lsn < 0 || length < 0 || length > PayloadCapacity) throw new CurioException("Invalid WAL page LSN/payload length.");
        if (!CryptographicOperations.FixedTimeEquals(Digest(bytes), bytes.Slice(48, 32))) throw new CurioException("WAL page checksum mismatch.");
        if (bytes[(HeaderLength + length)..].IndexOfAnyExcept((byte)0) >= 0) throw new CurioException("Noncanonical WAL page padding.");
        return new(identity, number, lsn, bytes.Slice(HeaderLength, length).ToArray());
    }

    static byte[] Digest(ReadOnlySpan<byte> bytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(bytes[..48]); hash.AppendData(bytes[HeaderLength..]);
        return hash.GetHashAndReset();
    }
}
