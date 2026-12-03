using System.Buffers.Binary;
using System.Data.Common;

namespace ACM.Curio.Tests;

[TestFixture]
public class Lesson4Tests
{
    static CurioPage NewPage() => new(7, CurioPage.CreatePageMemory(7));

    static void AssertPacked(CurioPage page)
    {
        var metadata = page.SlotMeta;
        var end = CurioPage.PageSize;
        Assert.That(metadata.FreeSpaceStart, Is.EqualTo(20 + metadata.SlotCount * 4));
        for (ushort index = 0; index < metadata.SlotCount; index++)
        {
            var entry = CurioSlotEntry.From(index, page.Mem.Span.Slice(20 + index * 4, 4));
            if (entry.IsDeleted) continue;
            Assert.That(entry.RecordStartOffset + entry.RecordLength, Is.EqualTo(end));
            Assert.That(entry.RecordStartOffset, Is.GreaterThanOrEqualTo(metadata.FreeSpaceStart));
            end = entry.RecordStartOffset;
        }
        Assert.That(metadata.FreeSpaceEnd, Is.EqualTo(end));
        Assert.That(page.Mem.Slice(metadata.FreeSpaceStart, metadata.FreeSpace).ToArray().All(b => b == 0), Is.True);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(200)]
    public void UpdateHandlesEmptyShrinkingSameSizeAndGrowingRecords(int length)
    {
        var page = NewPage();
        page.WriteSlot("before"u8.ToArray());
        page.WriteSlot([1, 2, 3]);
        page.WriteSlot("after"u8.ToArray());
        var header = page.Mem[..12].ToArray();
        var free = page.SlotMeta.FreeSpace;
        var replacement = Enumerable.Repeat((byte)0xa5, length).ToArray();
        page.UpdateSlot(1, replacement);
        replacement.AsSpan().Clear();
        Assert.That(page.ReadSlot(0).ToArray(), Is.EqualTo("before"u8.ToArray()));
        Assert.That(page.ReadSlot(1).ToArray(), Is.EqualTo(Enumerable.Repeat((byte)0xa5, length).ToArray()));
        Assert.That(page.ReadSlot(2).ToArray(), Is.EqualTo("after"u8.ToArray()));
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(3));
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(free + 3 - length));
        Assert.That(page.Mem[..12].ToArray(), Is.EqualTo(header));
        AssertPacked(page);
        var reloaded = new CurioPage(7, page.Mem.ToArray());
        Assert.That(reloaded.ReadSlot(1).ToArray(), Is.EqualTo(page.ReadSlot(1).ToArray()));
    }

    [Test]
    public void ExactFitUpdateUsesOldRecordSpaceWithoutAnExtraDirectoryEntry()
    {
        var page = NewPage();
        page.WriteSlot([7]);
        page.WriteSlot([9]);
        page.UpdateSlot(0, new byte[4067]);
        Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        Assert.That(page.ReadSlot(0).Length, Is.EqualTo(4067));
        Assert.That(page.ReadSlot(1).ToArray(), Is.EqualTo(new byte[] { 9 }));
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.UpdateSlot(0, new byte[4068]));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        page.UpdateSlot(0, []);
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(4067));
        Assert.That(page.ReadSlot(0).IsEmpty, Is.True);
        page.UpdateSlot(0, new byte[4067]);
        AssertPacked(page);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void DeleteReclaimsBytesAndNeverRenumbersOrReusesSlots(int deletedIndex)
    {
        var page = NewPage();
        byte[][] records = ["first"u8.ToArray(), "middle"u8.ToArray(), "last"u8.ToArray()];
        foreach (var record in records) page.WriteSlot(record);
        var header = page.Mem[..12].ToArray();
        var free = page.SlotMeta.FreeSpace;
        page.DeleteSlot((ushort)deletedIndex);
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(3));
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(free + records[deletedIndex].Length));
        Assert.That(page.Mem.Slice(20 + deletedIndex * 4, 4).ToArray(), Is.EqualTo(new byte[4]));
        Assert.That(page.SlotMeta.Entries[deletedIndex].IsDeleted, Is.True);
        Assert.Throws<CurioException>(() => page.ReadSlot((ushort)deletedIndex));
        for (ushort index = 0; index < records.Length; index++)
            if (index != deletedIndex) Assert.That(page.ReadSlot(index).ToArray(), Is.EqualTo(records[index]));
        Assert.That(page.Mem[..12].ToArray(), Is.EqualTo(header));
        AssertPacked(page);
        Assert.That(page.WriteSlot([77]).Index, Is.EqualTo(3));
        Assert.That(new CurioPage(7, page.Mem.ToArray()).ReadSlot(3).ToArray(), Is.EqualTo(new byte[] { 77 }));
    }

    [Test]
    public void DeletedAndEmptyRecordsAreDistinctEvenWhenAllRecordsAreDeleted()
    {
        var page = NewPage();
        page.WriteSlot([]);
        page.WriteSlot([1]);
        page.DeleteSlot(1);
        Assert.That(page.ReadSlot(0).IsEmpty, Is.True);
        Assert.That(page.SlotMeta.Entries[0].IsDeleted, Is.False);
        Assert.That(page.SlotMeta.Entries[0].RecordStartOffset, Is.EqualTo(4096));
        page.DeleteSlot(0);
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(2));
        Assert.That(page.SlotMeta.FreeSpaceEnd, Is.EqualTo(4096));
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(4068));
        AssertPacked(page);
        var reloaded = new CurioPage(7, page.Mem.ToArray());
        Assert.Throws<CurioException>(() => reloaded.ReadSlot(0));
        Assert.Throws<CurioException>(() => reloaded.ReadSlot(1));
        Assert.That(reloaded.WriteSlot([]).Index, Is.EqualTo(2));
    }

    [Test]
    public void PayloadSpaceIsImmediatelyReusableButDeletedDirectoryEntriesRemain()
    {
        var page = NewPage();
        page.WriteSlot(new byte[2000]);
        page.WriteSlot(new byte[2068]);
        Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        page.DeleteSlot(0);
        Assert.That(page.SlotMeta.FreeSpace, Is.EqualTo(2000));
        Assert.That(page.WriteSlot(new byte[1996]).Index, Is.EqualTo(2));
        Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        Assert.That(page.ReadSlot(1).Length, Is.EqualTo(2068));
        AssertPacked(page);
    }

    [Test]
    public void DeletingEmptyRecordsDoesNotRecoverDirectoryCapacity()
    {
        var page = NewPage();
        for (var index = 0; index < 1019; index++) page.WriteSlot([]);
        page.DeleteSlot(0);
        page.DeleteSlot(1018);
        Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        var before = page.Mem.ToArray();
        Assert.Throws<CurioException>(() => page.WriteSlot([]));
        Assert.Throws<CurioException>(() => page.UpdateSlot(1, [1]));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        page.UpdateSlot(1, []);
        Assert.That(page.ReadSlot(1).IsEmpty, Is.True);
        AssertPacked(page);
    }

    [Test]
    public void InvalidDeletedNullOversizedAndCancelledMutationsLeaveAllBytesUnchanged()
    {
        var page = NewPage();
        page.WriteSlot([1, 2, 3]);
        page.WriteSlot([4]);
        page.DeleteSlot(1);
        var before = page.Mem.ToArray();
        foreach (ushort index in new ushort[] { 1, 2, ushort.MaxValue })
        {
            Assert.Throws<CurioException>(() => page.UpdateSlot(index, [7]));
            Assert.Throws<CurioException>(() => page.DeleteSlot(index));
            Assert.Throws<CurioException>(() => page.ReadSlot(index));
            Assert.ThrowsAsync<CurioException>(async () => await page.UpdateSlotAsync(index, [7]));
            Assert.ThrowsAsync<CurioException>(async () => await page.DeleteSlotAsync(index));
        }
        Assert.Throws<ArgumentNullException>(() => page.UpdateSlot(0, null!));
        Assert.Throws<CurioException>(() => page.UpdateSlot(0, new byte[65536]));
        var cancelled = new CancellationToken(true);
        Assert.ThrowsAsync<OperationCanceledException>(async () => await page.UpdateSlotAsync(0, [8], cancelled));
        Assert.ThrowsAsync<OperationCanceledException>(async () => await page.DeleteSlotAsync(0, cancelled));
        Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
        Assert.That(page.ReadSlot(0).ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
        AssertPacked(page);
    }

    [Test]
    public void RetainedViewsAndSnapshotsKeepOriginalBytesAcrossUpdateDeleteAndInsert()
    {
        var page = NewPage();
        page.WriteSlot("original"u8.ToArray());
        page.WriteSlot("other"u8.ToArray());
        var original = page.ReadSlot(0);
        var other = page.ReadSlot(1);
        var pageView = page.Mem;
        var expectedPage = pageView.ToArray();
        var metadata = page.SlotMeta;
        page.UpdateSlot(0, "new"u8.ToArray());
        var updated = page.ReadSlot(0);
        page.DeleteSlot(0);
        page.WriteSlot(new byte[100]);
        Assert.That(original.ToArray(), Is.EqualTo("original"u8.ToArray()));
        Assert.That(other.ToArray(), Is.EqualTo("other"u8.ToArray()));
        Assert.That(updated.ToArray(), Is.EqualTo("new"u8.ToArray()));
        Assert.That(pageView.ToArray(), Is.EqualTo(expectedPage));
        Assert.That(metadata.Entries[0].IsDeleted, Is.False);
        Assert.That(page.SlotMeta.Entries[0].IsDeleted, Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MutationsSurviveTwoDatabaseReopens(bool asyncIo)
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-mutate-{Guid.NewGuid():N}");
        var connectionString = new DbConnectionStringBuilder { ["Data Source"] = directory }.ConnectionString;
        try
        {
            using (var connection = asyncIo ? await CurioConnection.OpenAsync(connectionString) : CurioConnection.Open(connectionString))
            {
                var page = asyncIo ? await connection.AppendAsync() : connection.Append();
                page.WriteSlot("deleted"u8.ToArray());
                page.WriteSlot("old"u8.ToArray());
                page.WriteSlot([]);
                if (asyncIo)
                {
                    await page.DeleteSlotAsync(0);
                    await page.UpdateSlotAsync(1, "replacement"u8.ToArray());
                    await connection.WriteAsync(page);
                    await connection.FlushAsync();
                }
                else
                {
                    page.DeleteSlot(0);
                    page.UpdateSlot(1, "replacement"u8.ToArray());
                    connection.Write(page);
                    connection.Flush();
                }
            }
            using (var connection = asyncIo ? await CurioConnection.OpenAsync(connectionString) : CurioConnection.Open(connectionString))
            {
                var page = asyncIo ? await connection.ReadAsync(0) : connection.Read(0);
                Assert.Throws<CurioException>(() => page.ReadSlot(0));
                Assert.That(page.ReadSlot(1).ToArray(), Is.EqualTo("replacement"u8.ToArray()));
                Assert.That(page.ReadSlot(2).IsEmpty, Is.True);
                page.UpdateSlot(1, []);
                page.DeleteSlot(2);
                Assert.That(page.WriteSlot("appended"u8.ToArray()).Index, Is.EqualTo(3));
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
            using var final = CurioConnection.Open(connectionString);
            var result = final.Read(0);
            Assert.That(result.SlotMeta.SlotCount, Is.EqualTo(4));
            Assert.Throws<CurioException>(() => result.ReadSlot(0));
            Assert.Throws<CurioException>(() => result.ReadSlot(2));
            Assert.That(result.ReadSlot(1).IsEmpty, Is.True);
            Assert.That(result.ReadSlot(3).ToArray(), Is.EqualTo("appended"u8.ToArray()));
            AssertPacked(result);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [TestCase(20, 1)] // Malformed tombstone offset.
    [TestCase(22, 1)] // Malformed tombstone length.
    [TestCase(24, 0)] // Zero live offset but non-zero length.
    [TestCase(26, 0)] // Lost live record bytes, inconsistent packing/end.
    [TestCase(16, 4096)] // End disagrees with live bytes.
    [TestCase(18, 1)] // Reserved bits remain forbidden.
    public void MutatedPageCorruptionIsRejectedWithoutChangingInput(int offset, int value)
    {
        var page = NewPage();
        page.WriteSlot([1, 2]);
        page.WriteSlot([3, 4, 5]);
        page.DeleteSlot(0);
        page.UpdateSlot(1, [6, 7]);
        var bytes = page.Mem.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset, 2), (ushort)value);
        var before = bytes.ToArray();
        Assert.Throws<CurioException>(() => new CurioPage(7, bytes));
        Assert.That(bytes, Is.EqualTo(before));
    }

    [Test]
    public void VersionOnePageIsRejectedWithoutReinterpretation()
    {
        var bytes = CurioPage.CreatePageMemory(7).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), 1);
        var before = bytes.ToArray();
        var error = Assert.Throws<CurioException>(() => new CurioPage(7, bytes));
        Assert.That(error!.Message, Is.EqualTo("Unknown Format Version"));
        Assert.That(bytes, Is.EqualTo(before));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public async Task DiskReadsRejectCorruptTombstonesAndLegacyVersionsWithoutWriting(bool asyncIo, bool legacyVersion)
    {
        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-mutated-corrupt-{Guid.NewGuid():N}");
        var connectionString = new DbConnectionStringBuilder { ["Data Source"] = path }.ConnectionString;
        try
        {
            using (var connection = CurioConnection.Open(connectionString))
            {
                var page = connection.Append();
                page.WriteSlot([1, 2, 3]);
                page.WriteSlot([4, 5]);
                page.DeleteSlot(0);
                page.UpdateSlot(1, [6, 7, 8]);
                connection.Write(page);
                connection.Flush();
            }
            var primaryPath = Path.Combine(path, "primary.dat");
            var bytes = File.ReadAllBytes(primaryPath);
            if (legacyVersion) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), 1);
            else BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(22, 2), 1);
            File.WriteAllBytes(primaryPath, bytes);
            using (var connection = CurioConnection.Open(connectionString))
            {
                if (asyncIo) Assert.ThrowsAsync<CurioException>(async () => await connection.ReadAsync(0));
                else Assert.Throws<CurioException>(() => connection.Read(0));
            }
            Assert.That(File.ReadAllBytes(primaryPath), Is.EqualTo(bytes));
        }
        finally
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [Test]
    public void SeededMixedMutationsMatchAnIndependentRecordModel()
    {
        var random = new Random(314159);
        var page = NewPage();
        var model = new List<byte[]?>();
        for (var step = 0; step < 250; step++)
        {
            var live = Enumerable.Range(0, model.Count).Where(index => model[index] is not null).ToArray();
            var action = live.Length == 0 ? 0 : random.Next(3);
            var index = live.Length == 0 ? 0 : live[random.Next(live.Length)];
            var data = new byte[random.Next(0, 300)];
            random.NextBytes(data);
            var before = page.Mem.ToArray();
            // Calculate capacity independently of the page metadata.
            var free = 4096 - 20 - model.Count * 4 - model.Sum(record => record?.Length ?? 0);
            if (action == 0)
            {
                if (data.Length + 4 <= free)
                {
                    Assert.That(page.WriteSlot(data).Index, Is.EqualTo(model.Count));
                    model.Add(data);
                }
                else
                {
                    Assert.Throws<CurioException>(() => page.WriteSlot(data));
                    Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
                }
            }
            else if (action == 1)
            {
                if (data.Length <= free + model[index]!.Length)
                {
                    page.UpdateSlot((ushort)index, data);
                    model[index] = data;
                }
                else
                {
                    Assert.Throws<CurioException>(() => page.UpdateSlot((ushort)index, data));
                    Assert.That(page.Mem.ToArray(), Is.EqualTo(before));
                }
            }
            else
            {
                page.DeleteSlot((ushort)index);
                model[index] = null;
            }
            page = new CurioPage(7, page.Mem.ToArray());
            Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(model.Count));
            for (ushort slot = 0; slot < model.Count; slot++)
            {
                if (model[slot] is null) Assert.Throws<CurioException>(() => page.ReadSlot(slot));
                else Assert.That(page.ReadSlot(slot).ToArray(), Is.EqualTo(model[slot]));
            }
            AssertPacked(page);
        }
    }
}
