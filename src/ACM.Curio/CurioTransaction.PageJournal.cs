using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    static Decision BuildPageDecision(string root, string workspace, Image[] images)
    {
        var files = new List<FileDelta>(); var baseline = ReadCheckpoint(root)?.Sequence ?? 0;
        if (baseline > long.MaxValue - HardBytes / CurioPage.PageSize - HardFiles - 1) throw new CurioException("WAL sequence exhausted.");
        long sequence = baseline;
        foreach (var image in images)
        {
            var pages = new List<PageDelta>();
            if (image.Bytes is not null)
            {
                var path = Path.Combine(root, image.Name);
                if (Exists(path)) Regular(path);
                using var original = Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
                var previous = new byte[CurioPage.PageSize];
                for (var offset = 0; offset < image.Bytes.Length; offset += CurioPage.PageSize)
                {
                    var size = Math.Min(CurioPage.PageSize, image.Bytes.Length - offset);
                    var current = image.Bytes.AsSpan(offset, size);
                    var retained = original is not null && original.Length >= (long)offset + size;
                    if (retained) { original!.Position = offset; original.ReadExactly(previous.AsSpan(0, size)); retained = current.SequenceEqual(previous.AsSpan(0, size)); }
                    pages.Add(new(++sequence, offset / CurioPage.PageSize, size, retained, retained ? SHA256.HashData(current) : current.ToArray()));
                }
            }
            files.Add(new(image.Name, image.Bytes?.LongLength ?? -1, pages.ToArray()));
        }
        return new(workspace, null, files.ToArray(), sequence + 1, baseline);
    }

    static byte[] EncodePageDecision(Decision decision)
    {
        using var memory = new MemoryStream(); memory.Write("CURTXN02"u8);
        Text(memory, decision.Workspace); Int64(memory, decision.BaseSequence); Int32(memory, decision.Files!.Length);
        foreach (var file in decision.Files)
        {
            Text(memory, file.Name); Int64(memory, file.Length); Int32(memory, file.Pages.Length);
            foreach (var page in file.Pages)
            {
                Int64(memory, page.Sequence); Int32(memory, page.Number); Int32(memory, page.Length);
                memory.WriteByte(page.Retained ? (byte)0 : (byte)1); memory.Write(page.Data);
            }
        }
        Int64(memory, decision.CommitSequence); return memory.ToArray();
    }

    static Decision DecodePageDecision(byte[] bytes, int payloadLength)
    {
        using var stream = new MemoryStream(bytes, 0, payloadLength, writable: false); stream.Position = 8;
        int Number32() { Span<byte> data = stackalloc byte[4]; stream.ReadExactly(data); return BinaryPrimitives.ReadInt32BigEndian(data); }
        long Number64() { Span<byte> data = stackalloc byte[8]; stream.ReadExactly(data); return BinaryPrimitives.ReadInt64BigEndian(data); }
        string String()
        {
            var size = Number32();
            if (size is < 1 or > 128 || size > stream.Length - stream.Position) throw new CurioException("Invalid page journal filename.");
            var data = new byte[size]; stream.ReadExactly(data); return new UTF8Encoding(false, true).GetString(data);
        }
        var work = String(); ValidateWorkspaceName(work);
        var baseline = Number64();
        if (baseline < 0 || baseline > long.MaxValue - HardBytes / CurioPage.PageSize - HardFiles - 1) throw new CurioException("Invalid WAL baseline.");
        var count = Number32(); if (count is < 0 or > HardFiles) throw new CurioException("Invalid page journal file count.");
        var files = new List<FileDelta>(); var names = new HashSet<string>(StringComparer.Ordinal);
        long total = 0, sequence = baseline;
        for (var i = 0; i < count; i++)
        {
            var name = String(); if (!ManagedName(name) || !names.Add(name)) throw new CurioException("Unsafe/duplicate page journal target.");
            var size = Number64(); var pageCount = Number32();
            if (size < -1 || size > HardBytes - total || (name.EndsWith(".dat", StringComparison.Ordinal) && size >= 0 && size % CurioPage.PageSize != 0))
                throw new CurioException("Invalid page journal file length.");
            var expected = size < 0 ? 0 : (int)((size + CurioPage.PageSize - 1) / CurioPage.PageSize);
            if (pageCount != expected) throw new CurioException("Incomplete page journal coverage.");
            if (size >= 0) total += size;
            var pages = new List<PageDelta>();
            for (var number = 0; number < pageCount; number++)
            {
                var lsn = Number64(); var identity = Number32(); var length = Number32(); var kind = stream.ReadByte();
                var expectedLength = (int)Math.Min(CurioPage.PageSize, size - (long)number * CurioPage.PageSize);
                if (lsn != ++sequence || identity != number || length != expectedLength || kind is not (0 or 1))
                    throw new CurioException("Invalid page journal sequence/identity/record.");
                var dataLength = kind == 0 ? 32 : length;
                if (dataLength > stream.Length - stream.Position) throw new CurioException("Truncated page journal record.");
                var data = new byte[dataLength]; stream.ReadExactly(data);
                pages.Add(new(lsn, number, length, kind == 0, data));
            }
            files.Add(new(name, size, pages.ToArray()));
        }
        if (Number64() != sequence + 1 || stream.Position != stream.Length) throw new CurioException("Invalid page journal commit sequence/trailing bytes.");
        return new(work, null, files.ToArray(), sequence + 1, baseline);
    }
}
