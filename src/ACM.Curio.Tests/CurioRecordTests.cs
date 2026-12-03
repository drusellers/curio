using System.Buffers.Binary;
using System.Data.Common;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class CurioRecordTests
{
    [Test]
    public void MixedRecordHasExactDeterministicBytes()
    {
        var record = new CurioRecord(CurioValue.Null, new CurioValue.Int64(-2), new CurioValue.Text("é"));
        var expected = Convert.FromHexString("435252300100030001fffffffffffffffe020002c3a9");
        Assert.That(CurioRecordCodec.Encode(record), Is.EqualTo(expected));
        Assert.That(CurioRecordCodec.GetEncodedSize(record), Is.EqualTo(expected.Length));
        Assert.That(CurioRecordCodec.Decode(expected).Values, Is.EqualTo(record.Values));
    }

    [TestCase(long.MinValue, "8000000000000000")]
    [TestCase(-1L, "ffffffffffffffff")]
    [TestCase(0L, "0000000000000000")]
    [TestCase(1L, "0000000000000001")]
    [TestCase(long.MaxValue, "7fffffffffffffff")]
    public void SignedInt64UsesEightBigEndianTwosComplementBytes(long value, string hex)
    {
        var record = new CurioRecord(new CurioValue.Int64(value));
        var encoded = CurioRecordCodec.Encode(record);
        Assert.That(Convert.ToHexStringLower(encoded), Is.EqualTo("4352523001000101" + hex));
        Assert.That(CurioRecordCodec.Decode(encoded).Values, Is.EqualTo(record.Values));
    }

    [TestCase("")]
    [TestCase("null")]
    [TestCase("hello\0world")]
    [TestCase("café 👋 世界")]
    [TestCase("e\u0301")]
    public void TextRoundTripsWithoutNormalizationOrNullCoercion(string text)
    {
        var record = new CurioRecord(new CurioValue.Text(text));
        var encoded = CurioRecordCodec.Encode(record);
        Assert.That(CurioRecordCodec.GetEncodedSize(record), Is.EqualTo(encoded.Length));
        Assert.That(CurioRecordCodec.Decode(encoded).Values, Is.EqualTo(record.Values));
    }

    [Test]
    public void EmptyRowNullEmptyTextAndRawEmptySlotAreDistinct()
    {
        Assert.That(Convert.ToHexStringLower(CurioRecordCodec.Encode(new CurioRecord())), Is.EqualTo("43525230010000"));
        Assert.That(Convert.ToHexStringLower(CurioRecordCodec.Encode(new CurioRecord(CurioValue.Null))), Is.EqualTo("4352523001000100"));
        Assert.That(Convert.ToHexStringLower(CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("")))), Is.EqualTo("43525230010001020000"));
        Assert.That(CurioRecordCodec.Decode(CurioRecordCodec.Encode(new CurioRecord())).Values, Is.Empty);
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode([]));
    }

    [Test]
    public void RowSnapshotsInputAndDecodedValuesDoNotAliasEncodedBytes()
    {
        CurioValue[] values = [new CurioValue.Text("original"), new CurioValue.Int64(123)];
        var record = new CurioRecord(values);
        values[0] = CurioValue.Null;
        var encoded = CurioRecordCodec.Encode(record);
        var decoded = CurioRecordCodec.Decode(encoded);
        encoded.AsSpan().Clear();
        Assert.That(record.Values[0], Is.EqualTo(new CurioValue.Text("original")));
        Assert.That(decoded.Values, Is.EqualTo(record.Values));
        Assert.That(((IList<CurioValue>)record.Values).IsReadOnly, Is.True);
    }

    [Test]
    public void MaximumSizedTextAndNullRowsFitExactlyInAnEmptyPage()
    {
        foreach (var record in new[]
        {
            new CurioRecord(new CurioValue.Text(new string('x', 4062))),
            new CurioRecord(Enumerable.Repeat(CurioValue.Null, 4065).ToArray()),
        })
        {
            var encoded = CurioRecordCodec.Encode(record);
            Assert.That(CurioRecordCodec.GetEncodedSize(record), Is.EqualTo(4072));
            Assert.That(encoded.Length, Is.EqualTo(4072));
            Assert.That(CurioRecordCodec.Decode(encoded).Values, Is.EqualTo(record.Values));
            var page = new CurioPage(0, CurioPage.CreatePageMemory(0));
            page.WriteSlot(encoded);
            Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
            Assert.That(CurioRecordCodec.Decode(page.ReadSlot(0).Span).Values, Is.EqualTo(record.Values));
        }
    }

    [Test]
    public void OversizedRecordsAreRejectedBeforeEncoding()
    {
        foreach (var record in new[]
        {
            new CurioRecord(new CurioValue.Text(new string('x', 4063))),
            new CurioRecord(new CurioValue.Text(new string('é', 2032))),
            new CurioRecord(Enumerable.Repeat(CurioValue.Null, 4066).ToArray()),
            new CurioRecord(Enumerable.Repeat(CurioValue.Null, 65536).ToArray()),
        })
        {
            Assert.Throws<CurioException>(() => CurioRecordCodec.GetEncodedSize(record));
            Assert.Throws<CurioException>(() => CurioRecordCodec.Encode(record));
        }
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(new byte[4073]));
    }

    [Test]
    public void ClrNullAndInvalidUnicodeAreRejectedExplicitly()
    {
        Assert.Throws<ArgumentNullException>(() => new CurioValue.Text(null!));
        Assert.Throws<ArgumentNullException>(() => new CurioRecord((CurioValue[])null!));
        Assert.Throws<ArgumentNullException>(() => new CurioRecord([null!]));
        Assert.Throws<ArgumentNullException>(() => CurioRecordCodec.Encode(null!));
        Assert.Throws<ArgumentNullException>(() => CurioRecordCodec.GetEncodedSize(null!));
        foreach (var value in new[] { "\ud800", "\udfff", "before\ud800after" })
        {
            var record = new CurioRecord(new CurioValue.Text(value));
            Assert.Throws<CurioException>(() => CurioRecordCodec.Encode(record));
            Assert.Throws<CurioException>(() => CurioRecordCodec.GetEncodedSize(record));
        }
    }

    [Test]
    public void EveryTruncatedPrefixAndTrailingBytesAreRejectedWithoutModifyingInput()
    {
        var bytes = CurioRecordCodec.Encode(new CurioRecord(CurioValue.Null, new CurioValue.Int64(-99), new CurioValue.Text("café")));
        for (var length = 0; length < bytes.Length; length++)
        {
            var prefix = bytes[..length];
            var before = prefix.ToArray();
            Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(prefix), $"Length {length}");
            Assert.That(prefix, Is.EqualTo(before));
        }
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode([.. bytes, 0]));
    }

    [TestCase("43525230010001ff")] // Unknown tag.
    [TestCase("43525230020000")] // Unknown record version.
    [TestCase("00525230010000")] // Wrong magic.
    [TestCase("4352523001ffff00")] // Excessive field count.
    [TestCase("4352523001000000")] // Empty row with trailing bytes.
    [TestCase("4352523001000102ffff")] // Text length exceeds remaining bytes.
    [TestCase("43525230010001020001ff")] // Invalid UTF-8 byte.
    [TestCase("43525230010001020002c080")] // Overlong UTF-8 NUL.
    [TestCase("43525230010001020003eda080")] // UTF-8 surrogate.
    [TestCase("43525230010001020001c3")] // Incomplete UTF-8 sequence.
    public void MalformedRecordsAreRejected(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(bytes));
        Assert.That(Convert.ToHexStringLower(bytes), Is.EqualTo(hex));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TypedRecordsSurviveReopenUpdateDeleteAndASecondReopen(bool asyncIo)
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-records-{Guid.NewGuid():N}");
        var connectionString = new DbConnectionStringBuilder { ["Data Source"] = path }.ConnectionString;
        var original = new CurioRecord(CurioValue.Null, new CurioValue.Int64(long.MinValue), new CurioValue.Text("café 👋"));
        var changed = new CurioRecord(new CurioValue.Text("changed"), new CurioValue.Int64(long.MaxValue));
        try
        {
            using (var connection = CurioConnection.Open(connectionString))
            {
                var page = connection.Append();
                page.WriteSlot(CurioRecordCodec.Encode(original));
                page.WriteSlot(CurioRecordCodec.Encode(new CurioRecord()));
                page.WriteSlot(CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text(""))));
                if (asyncIo)
                {
                    await connection.WriteAsync(page);
                    await connection.FlushAsync();
                }
                else { connection.Write(page); connection.Flush(); }
            }
            using (var connection = CurioConnection.Open(connectionString))
            {
                var page = asyncIo ? await connection.ReadAsync(0) : connection.Read(0);
                Assert.That(CurioRecordCodec.Decode(page.ReadSlot(0).Span).Values, Is.EqualTo(original.Values));
                Assert.That(CurioRecordCodec.Decode(page.ReadSlot(1).Span).Values, Is.Empty);
                page.UpdateSlot(0, CurioRecordCodec.Encode(changed));
                page.DeleteSlot(1);
                if (asyncIo)
                {
                    await connection.WriteAsync(page);
                    await connection.FlushAsync();
                }
                else { connection.Write(page); connection.Flush(); }
            }
            using var final = CurioConnection.Open(connectionString);
            var loaded = asyncIo ? await final.ReadAsync(0) : final.Read(0);
            Assert.That(CurioRecordCodec.Decode(loaded.ReadSlot(0).Span).Values, Is.EqualTo(changed.Values));
            Assert.Throws<CurioException>(() => loaded.ReadSlot(1));
            Assert.That(CurioRecordCodec.Decode(loaded.ReadSlot(2).Span).Values, Is.EqualTo(new CurioRecord(new CurioValue.Text("")).Values));
            Assert.That((ushort)loaded.Header.FormatVersion, Is.EqualTo(2));
            Assert.That(loaded.WriteSlot(CurioRecordCodec.Encode(original)).Index, Is.EqualTo(3));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
    }

    [Test]
    public void SeededRowsRoundTripAndSizeMatchesEncoding()
    {
        var random = new Random(8128);
        for (var iteration = 0; iteration < 100; iteration++)
        {
            var values = new CurioValue[random.Next(0, 30)];
            for (var index = 0; index < values.Length; index++)
                values[index] = random.Next(3) switch
                {
                    0 => CurioValue.Null,
                    1 => new CurioValue.Int64(random.NextInt64(long.MinValue, long.MaxValue)),
                    _ => new CurioValue.Text(string.Concat(Enumerable.Repeat("aé👋\0", random.Next(0, 10)))),
                };
            var record = new CurioRecord(values);
            var encoded = CurioRecordCodec.Encode(record);
            Assert.That(CurioRecordCodec.GetEncodedSize(record), Is.EqualTo(encoded.Length));
            Assert.That(BinaryPrimitives.ReadUInt16BigEndian(encoded.AsSpan(5, 2)), Is.EqualTo(values.Length));
            Assert.That(CurioRecordCodec.Decode(encoded).Values, Is.EqualTo(values));
            Assert.That(CurioRecordCodec.Encode(CurioRecordCodec.Decode(encoded)), Is.EqualTo(encoded));
        }
    }
}
