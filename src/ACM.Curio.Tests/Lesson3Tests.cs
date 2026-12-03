using System.Buffers.Binary;
using System.Data.Common;

namespace ACM.Curio.Tests;

[TestFixture]
public class Lesson3Tests
{
    static CurioPage NewPage() => new(0, CurioPage.CreatePageMemory(0));
    static ushort UInt16(CurioPage page, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(page.Mem.Span.Slice(offset, 2));

    [Test]
    public void NewPageStartsWithEmptySlottedPageMetadata()
    {
        var page = NewPage();
        Assert.That(page.SlotMeta.SlotCount, Is.Zero);
        Assert.That(page.SlotMeta.FreeSpaceStart, Is.EqualTo(20));
        Assert.That(page.SlotMeta.FreeSpaceEnd, Is.EqualTo(4096));
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(4076));
        Assert.That(page.SlotMeta.Reserved, Is.Zero);
        Assert.That(page.Mem.Slice(12, 8).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 20, 16, 0, 0, 0 }));
    }

    [Test]
    public async Task InsertingFirstRecordReturnsSlotZero()
    {
        var page = NewPage();
        var slot = await page.WriteSlotAsync("DRU"u8.ToArray());
        Assert.That(slot.Index, Is.Zero);
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(1));
        Assert.That(page.SlotMeta.FreeSpaceStart, Is.EqualTo(24));
        Assert.That(page.SlotMeta.FreeSpaceEnd, Is.EqualTo(4093));
        Assert.That((await page.ReadSlotAsync(0)).ToArray(), Is.EqualTo("DRU"u8.ToArray()));
    }

    [Test]
    public void InsertedRecordIsCopiedAndConstructorStorageIsOwned()
    {
        var buffer = CurioPage.CreatePageMemory(0);
        var page = new CurioPage(0, buffer);
        var data = "DRU"u8.ToArray();
        page.WriteSlot(data);
        data[0] = 0;
        buffer.Span.Clear();
        Assert.That(page.ReadSlot(0).ToArray(), Is.EqualTo("DRU"u8.ToArray()));
    }

    [Test]
    public void RecordsOfDifferentLengthsRemainIndependentlyReadable()
    {
        var page = NewPage();
        byte[][] records = ["A"u8.ToArray(), "longer record"u8.ToArray(), new byte[] { 0, 255, 17, 128 }, []];
        for (ushort index = 0; index < records.Length; index++)
            Assert.That(page.WriteSlot(records[index]).Index, Is.EqualTo(index));
        for (ushort index = 0; index < records.Length; index++)
            Assert.That(page.ReadSlot(index).ToArray(), Is.EqualTo(records[index]));
    }

    [Test]
    public void SlotEntriesContainBigEndianOffsetsAndLengths()
    {
        var page = NewPage();
        page.WriteSlot(new byte[258]);
        Assert.That(page.Mem.Slice(20, 4).ToArray(), Is.EqualTo(new byte[] { 0x0e, 0xfe, 0x01, 0x02 }));
        Assert.That(UInt16(page, 12), Is.EqualTo(1));
        Assert.That(UInt16(page, 14), Is.EqualTo(24));
        Assert.That(UInt16(page, 16), Is.EqualTo(3838));
        var parsed = CurioSlotEntry.From(0, page.Mem.Span.Slice(20, 4));
        Assert.That(parsed.RecordStartOffset, Is.EqualTo(3838));
        Assert.That(parsed.RecordLength, Is.EqualTo(258));
    }

    [Test]
    public void SlotDirectoryAndRecordRangesDoNotOverlap()
    {
        var page = NewPage();
        for (var i = 1; i <= 20; i++) page.WriteSlot(new byte[i * 3]);
        var previousStart = CurioPage.PageSize;
        for (var i = 0; i < page.SlotMeta.SlotCount; i++)
        {
            var start = UInt16(page, 20 + i * 4);
            var length = UInt16(page, 22 + i * 4);
            Assert.That(start, Is.GreaterThanOrEqualTo(UInt16(page, 14)));
            Assert.That(start + length, Is.EqualTo(previousStart));
            previousStart = start;
        }
        Assert.That(UInt16(page, 16), Is.EqualTo(previousStart));
    }

    [Test]
    public void InvalidSlotIdentifiersAreRejected()
    {
        var page = NewPage();
        Assert.Throws<CurioException>(() => page.ReadSlot(0));
        page.WriteSlot([42]);
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.ReadSlot(1));
        Assert.Throws<CurioException>(() => page.ReadSlot(ushort.MaxValue));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
    }

    [TestCase(4073)]
    [TestCase(4096)]
    [TestCase(65536)]
    public void RecordThatDoesNotFitIsRejectedWithoutChangingPage(int length)
    {
        var page = NewPage();
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.WriteSlot(new byte[length]));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        Assert.That(page.SlotMeta.SlotCount, Is.Zero);
    }

    [Test]
    public void FailedInsertLeavesTheCompletePageUnchanged()
    {
        var page = NewPage();
        page.WriteSlot("existing"u8.ToArray());
        var metadata = page.SlotMeta;
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.WriteSlot(new byte[metadata.FreeSpace - 3]));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(metadata.FreeSpace));
        Assert.That(page.ReadSlot(0).ToArray(), Is.EqualTo("existing"u8.ToArray()));
        Assert.That(page.WriteSlot([99]).Index, Is.EqualTo(1));
    }

    [Test]
    public void ExactFitRecordFillsPageAndRejectsEvenAnEmptyRecord()
    {
        var page = NewPage();
        var data = Enumerable.Repeat((byte)0xa5, 4072).ToArray();
        page.WriteSlot(data);
        Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        Assert.That(UInt16(page, 14), Is.EqualTo(UInt16(page, 16)));
        Assert.That(page.ReadSlot(0).ToArray(), Is.EqualTo(data));
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.WriteSlot([]));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        Assert.That(new CurioPage(0, before).ReadSlot(0).ToArray(), Is.EqualTo(data));
    }

    [Test]
    public void EmptyRecordsConsumeDirectorySpaceUntilPageIsFull()
    {
        var page = NewPage();
        for (ushort index = 0; index < 1019; index++)
            Assert.That(page.WriteSlot([]).Index, Is.EqualTo(index));
        Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.WriteSlot([]));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        var reloaded = new CurioPage(0, before);
        Assert.That(reloaded.SlotMeta.SlotCount, Is.EqualTo(1019));
        Assert.That(reloaded.ReadSlot(1018).IsEmpty, Is.True);
    }

    [Test]
    public void PageHeaderRemainsValidAfterRecordInsertion()
    {
        var page = NewPage();
        var header = page.Mem[..12].ToArray();
        page.WriteSlot("one"u8.ToArray());
        page.WriteSlot("two"u8.ToArray());
        Assert.That(page.Mem[..12].ToArray(), Is.EqualTo(header));
        Assert.That(CurioPageHeader.From(0, page.Mem.Span[..12]).PageNumber, Is.EqualTo((PageNumber)0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RecordsSurviveWriteCloseReopenAndRead(bool asyncIo)
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-slots-{Guid.NewGuid():N}");
        var connectionString = new DbConnectionStringBuilder { ["Data Source"] = path }.ConnectionString;
        byte[][] records = ["first"u8.ToArray(), new byte[] { 0, 255, 1 }, [], "last record"u8.ToArray()];
        try
        {
            byte[] expected;
            using (var connection = asyncIo ? await CurioConnection.OpenAsync(connectionString) : CurioConnection.Open(connectionString))
            {
                var page = asyncIo ? await connection.AppendAsync() : connection.Append();
                foreach (var record in records) page.WriteSlot(record);
                expected = page.Mem.ToArray();
                if (asyncIo)
                {
                    await connection.WriteAsync(page);
                    await connection.FlushAsync();
                }
                else
                {
                    connection.Write(page);
                    connection.Flush();
                }
            }
            using var reopened = asyncIo ? await CurioConnection.OpenAsync(connectionString) : CurioConnection.Open(connectionString);
            var loaded = asyncIo ? await reopened.ReadAsync(0) : reopened.Read(0);
            Assert.That(loaded.Mem.ToArray(), Is.EqualTo(expected));
            Assert.That(loaded.SlotMeta.SlotCount, Is.EqualTo(records.Length));
            for (ushort index = 0; index < records.Length; index++)
                Assert.That(loaded.ReadSlot(index).ToArray(), Is.EqualTo(records[index]));
            Assert.That(loaded.WriteSlot([77]).Index, Is.EqualTo(records.Length));
            Assert.That(loaded.ReadSlot(0).ToArray(), Is.EqualTo(records[0]));
        }
        finally
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase(12, 65535)] // Excessive count, must not allocate or slice using it.
    [TestCase(14, 0)] // Invalid directory start, not an implicit new page.
    [TestCase(14, 28)] // Directory size disagrees with count.
    [TestCase(16, 23)] // Free region is inverted.
    [TestCase(16, 4097)] // End is outside page.
    [TestCase(18, 1)] // Non-zero reserved.
    [TestCase(20, 0)] // Record overlaps metadata.
    [TestCase(20, 4095)] // Record extends past page.
    [TestCase(22, 65535)] // Record length is outside page.
    public void CorruptMetadataIsRejectedWithoutMutatingInput(int offset, int value)
    {
        var page = NewPage();
        page.WriteSlot([1, 2, 3]);
        var bytes = page.Mem.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset, 2), (ushort)value);
        var before = bytes.ToArray();
        Assert.Throws<CurioException>(() => new CurioPage(0, bytes));
        Assert.That(bytes, Is.EqualTo(before));
    }

    [Test]
    public void OverlappingRecordsAreRejected()
    {
        var page = NewPage();
        page.WriteSlot([1, 2, 3]);
        page.WriteSlot([4, 5, 6]);
        var bytes = page.Mem.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(24, 2), 4093);
        Assert.Throws<CurioException>(() => new CurioPage(0, bytes));
    }

    [Test]
    public void RecordViewsAndMetadataSnapshotsRemainStableAcrossInserts()
    {
        var page = NewPage();
        page.WriteSlot("original"u8.ToArray());
        var view = page.ReadSlot(0);
        var snapshot = page.SlotMeta;
        page.WriteSlot("another"u8.ToArray());
        Assert.That(view.ToArray(), Is.EqualTo("original"u8.ToArray()));
        Assert.That(snapshot.SlotCount, Is.EqualTo(1));
        Assert.That(snapshot.Entries.Count, Is.EqualTo(1));
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(2));
    }

    [Test]
    public void SeededVariableLengthRecordsFillAndReloadSeveralPages()
    {
        var random = new Random(1729);
        for (var iteration = 0; iteration < 10; iteration++)
        {
            var page = NewPage();
            var records = new List<byte[]>();
            while (page.SlotMeta.FreeSpace >= 4)
            {
                var length = Math.Min(random.Next(0, 300), page.SlotMeta.FreeSpace - 4);
                var bytes = new byte[length];
                random.NextBytes(bytes);
                page.WriteSlot(bytes);
                records.Add(bytes);
            }
            var reloaded = new CurioPage(0, page.Mem.ToArray());
            Assert.That(reloaded.SlotMeta.SlotCount, Is.EqualTo(records.Count));
            for (ushort index = 0; index < records.Count; index++)
                Assert.That(reloaded.ReadSlot(index).ToArray(), Is.EqualTo(records[index]));
            var before = reloaded.Mem.ToArray();
            Assert.Throws<CurioException>(() => reloaded.WriteSlot([]));
            Assert.That(reloaded.Mem.ToArray(), Is.EqualTo(before));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DiskReadsRejectCorruptSlotMetadataWithoutChangingTheFile(bool asyncIo)
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-corrupt-{Guid.NewGuid():N}");
        try
        {
            var directory = CurioDirectory.Open(path);
            using (var primary = directory.OpenPrimaryFile()) primary.Append();
            var primaryPath = Path.Combine(path, "primary.dat");
            var bytes = File.ReadAllBytes(primaryPath);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(14, 2), 0);
            File.WriteAllBytes(primaryPath, bytes);
            using (var primary = directory.OpenPrimaryFile())
            {
                if (asyncIo)
                    Assert.ThrowsAsync<CurioException>(async () => await primary.ReadAsync(0));
                else
                    Assert.Throws<CurioException>(() => primary.Read(0));
            }
            Assert.That(File.ReadAllBytes(primaryPath), Is.EqualTo(bytes));
        }
        finally
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [Test]
    public void NullRecordAndCancelledOperationsLeavePageUnchanged()
    {
        var page = NewPage();
        var before = page.Mem.ToArray();
        Assert.Throws<ArgumentNullException>(() => page.WriteSlot(null!));
        Assert.ThrowsAsync<OperationCanceledException>(async () => await page.WriteSlotAsync([1], new CancellationToken(true)));
        Assert.ThrowsAsync<OperationCanceledException>(async () => await page.ReadSlotAsync(0, new CancellationToken(true)));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
    }
}
