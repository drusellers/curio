using System.Buffers.Binary;
using System.Data.Common;
using ACM.Curio.Cli;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class TemporalTests
{
    [Test]
    public void TemporalTagsHaveExactBigEndianTickAndOffsetEncoding()
    {
        var row = new CurioRecord(new CurioValue.DateTimeValue(new DateTime(1, DateTimeKind.Unspecified)),
            new CurioValue.DateTimeZ(new DateTimeOffset(2000, 1, 1, 1, 0, 0, TimeSpan.FromHours(1))),
            new CurioValue.Duration(TimeSpan.FromTicks(-1)));
        var bytes = CurioRecordCodec.Encode(row);
        Assert.That(bytes.Length, Is.EqualTo(36));
        Assert.That(bytes[7], Is.EqualTo(3));
        Assert.That(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(8, 8)), Is.EqualTo(1));
        Assert.That(bytes[16], Is.EqualTo(4));
        Assert.That(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(17, 8)), Is.EqualTo(new DateTime(2000, 1, 1).Ticks));
        Assert.That(BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(25, 2)), Is.EqualTo(60));
        Assert.That(bytes[27], Is.EqualTo(5));
        Assert.That(bytes[28..], Is.EqualTo(Enumerable.Repeat((byte)255, 8).ToArray()));
        Assert.That(CurioRecordCodec.Decode(bytes).Values, Is.EqualTo(row.Values));
        Assert.That(CurioRecordCodec.GetEncodedSize(row), Is.EqualTo(bytes.Length));
    }

    [Test]
    public void BoundariesAndOffsetRepresentationRoundTripExactly()
    {
        CurioValue[] values = [new CurioValue.DateTimeValue(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Unspecified)),
            new CurioValue.DateTimeValue(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Unspecified)),
            new CurioValue.DateTimeZ(DateTimeOffset.MinValue), new CurioValue.DateTimeZ(DateTimeOffset.MaxValue),
            new CurioValue.Duration(TimeSpan.MinValue), new CurioValue.Duration(TimeSpan.MaxValue)];
        var record = new CurioRecord(values);
        Assert.That(CurioRecordCodec.Decode(CurioRecordCodec.Encode(record)).Values, Is.EqualTo(values));
        var offset = new CurioValue.DateTimeZ(DateTimeOffset.Parse("2026-01-01T12:00:00+05:45"));
        var utc = new CurioValue.DateTimeZ(offset.Value.ToUniversalTime());
        Assert.That(offset, Is.Not.EqualTo(utc)); // Instant equal, representation/retained offset differs.
        Assert.That(offset.UtcTicks, Is.EqualTo(utc.UtcTicks));
        Assert.Throws<CurioException>(() => new CurioValue.DateTimeValue(DateTime.UtcNow));
    }

    [TestCase("datetime", "2026-12-02T12:34:56.0000001")]
    [TestCase("datetime", "0001-01-01T00:00:00")]
    [TestCase("datetime", "9999-12-31T23:59:59.9999999")]
    [TestCase("datetimez", "2026-12-02T12:34:56.1234567+05:45")]
    [TestCase("datetimez", "2026-12-02T12:34:56Z")]
    [TestCase("duration", "-10675199.02:48:05.4775808")]
    [TestCase("duration", "00:00:00.0000001")]
    public void StrictTemporalTextRoundTrips(string type, string input)
    {
        var value = CurioTemporal.Parse(type, input);
        var row = new CurioRecord(value);
        Assert.That(CurioRecordCodec.Decode(CurioRecordCodec.Encode(row)).Values[0], Is.EqualTo(value));
    }

    [TestCase("datetime", "2026-01-01T12:00:00Z")]
    [TestCase("datetime", "01/02/2026")]
    [TestCase("datetime", "2026-02-30T00:00:00")]
    [TestCase("datetime", "2026-01-01T00:00:00.12345678")]
    [TestCase("datetimez", "2026-01-01T00:00:00")]
    [TestCase("datetimez", "2026-01-01T00:00:00+15:00")]
    [TestCase("datetimez", "0001-01-01T00:00:00+14:00")]
    [TestCase("duration", "P1M")]
    [TestCase("duration", "1")]
    [TestCase("duration", "00:00:00.12345678")]
    public void AmbiguousInvalidOrOverprecisionTextIsRejected(string type, string input) =>
        Assert.Throws<CurioException>(() => CurioTemporal.Parse(type, input));

    [Test]
    public void MalformedTicksOffsetsAndTruncatedTemporalFieldsAreRejected()
    {
        var data = CurioRecordCodec.Encode(new CurioRecord(new CurioValue.DateTimeZ(DateTimeOffset.MinValue)));
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(16, 2), 841);
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(data));
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(16, 2), -1); // Local time before year 1.
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(data));
        var local = CurioRecordCodec.Encode(new CurioRecord(new CurioValue.DateTimeValue(DateTime.MinValue)));
        BinaryPrimitives.WriteInt64BigEndian(local.AsSpan(8, 8), -1);
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(local));
        Assert.Throws<CurioException>(() => CurioRecordCodec.Decode(data[..^1]));
    }

    [Test]
    public void TemporalSchemasAndCliRowsPersistWithOffsetAndTickPrecision()
    {
        var path = Path.Combine(Path.GetTempPath(), "curio-time-" + Guid.NewGuid().ToString("N"));
        int Run(params string[] command)
        { using var output = new StringWriter(); using var error = new StringWriter(); return CliApplication.Run([path, .. command], output, error); }
        try
        {
            Assert.That(Run("table", "create", "times", "local:datetime", "instant:datetimez", "elapsed:duration"), Is.Zero);
            Assert.That(Run("table", "insert", "times", "datetime:2026-01-01T00:00:00.0000001", "datetimez:2026-01-01T05:45:00.0000001+05:45", "duration:-00:00:00.0000001"), Is.Zero);
            using var connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = path }.ConnectionString);
            var table = connection.OpenTable("times");
            var row = table.Scan().Single().Record;
            Assert.That(((CurioValue.DateTimeValue)row.Values[0]).Value.Ticks % 10000000, Is.EqualTo(1));
            Assert.That(((CurioValue.DateTimeZ)row.Values[1]).OffsetMinutes, Is.EqualTo(345));
            Assert.That(((CurioValue.Duration)row.Values[2]).Value.Ticks, Is.EqualTo(-1));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
