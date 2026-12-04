using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ACM.Curio;

/// <summary>Candidate metadata codecs only; no live adoption, file creation, or recovery activation. See WAL-REGISTRY.md.</summary>
internal static partial class CurioWalMetadataCodec
{
    internal const int MaxEntries = 4096, MaxLiveFiles = 1024, MaxRegistryBytes = 256 * 1024, MaxDecisionBytes = 128 * 1024;
    internal const long MaxLiveBytes = 64 * 1024 * 1024;
    internal const string ZeroDigest = "0000000000000000000000000000000000000000000000000000000000000000";
    internal static string Digest(ReadOnlySpan<byte> frame) => Convert.ToHexString(SHA256.HashData(frame));
    static void Require(bool condition, string message) { if (!condition) throw new CurioException(message); }
    static void Identity(Guid value) => Require(value != Guid.Empty, "Empty WAL metadata identity.");
    static void Hash(string value, bool zeroAllowed = false)
    {
        Require(value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'), "Invalid WAL metadata digest.");
        Require(zeroAllowed || value != ZeroDigest, "Missing WAL metadata digest.");
    }
    internal static void NameRole(string name, CurioWalFileRole role)
    {
        Require(!string.IsNullOrEmpty(name) && name.Length <= 26 && CurioTransaction.ManagedName(name), "Unsafe WAL registry name.");
        Require(role switch
        {
            CurioWalFileRole.TableCatalog => name == "catalog.dat",
            CurioWalFileRole.IndexCatalog => name == "indexes.dat",
            CurioWalFileRole.TableHeap => name.StartsWith("table-", StringComparison.Ordinal) && name.EndsWith(".dat", StringComparison.Ordinal),
            CurioWalFileRole.IndexTree => name.StartsWith("index-", StringComparison.Ordinal) && name.EndsWith(".dat", StringComparison.Ordinal),
            _ => false,
        }, "WAL registry role/name mismatch.");
    }
    static void Number(Stream stream, int value) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, value); stream.Write(b); }
    static void Number(Stream stream, long value) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, value); stream.Write(b); }
    static void Identity(Stream stream, Guid value) { Span<byte> b = stackalloc byte[16]; value.TryWriteBytes(b, bigEndian: true, out _); stream.Write(b); }
    static void Hash(Stream stream, string value) => stream.Write(Convert.FromHexString(value));
    static void Name(Stream stream, string name) { stream.WriteByte((byte)name.Length); stream.Write(Encoding.ASCII.GetBytes(name)); }
    static byte[] Frame(MemoryStream stream, ReadOnlySpan<byte> footer, int maximum)
    {
        var payload = stream.ToArray(); Require(payload.Length + 40 <= maximum, "WAL metadata byte limit.");
        stream.Write(SHA256.HashData(payload)); stream.Write(footer); return stream.ToArray();
    }
    static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> frame, ReadOnlySpan<byte> magic, ReadOnlySpan<byte> footer, int maximum)
    {
        Require(frame.Length >= 48 && frame.Length <= maximum, "Invalid WAL metadata frame length.");
        Require(frame[..8].SequenceEqual(magic) && frame[^8..].SequenceEqual(footer), "Unsupported WAL metadata framing.");
        var payload = frame[..^40];
        Require(CryptographicOperations.FixedTimeEquals(SHA256.HashData(payload), frame.Slice(frame.Length - 40, 32)), "WAL metadata checksum mismatch.");
        return payload[8..];
    }

    // Reads at most maximum+1 bytes, including on nonseekable streams. Caller owns the stream.
    internal static byte[] ReadBounded(Stream source, int maximum)
    {
        if (maximum is < 1 or > MaxRegistryBytes) throw new ArgumentOutOfRangeException(nameof(maximum));
        using var result = new MemoryStream(); var buffer = new byte[4096];
        while (result.Length <= maximum)
        {
            var wanted = (int)Math.Min(buffer.Length, maximum + 1L - result.Length);
            var read = source.Read(buffer, 0, wanted);
            if (read == 0) return result.ToArray();
            result.Write(buffer, 0, read);
        }
        throw new CurioException("WAL metadata stream byte limit.");
    }
}
