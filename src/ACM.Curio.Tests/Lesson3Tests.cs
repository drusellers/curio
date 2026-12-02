namespace ACM.Curio.Tests;

[TestFixture]
public class Lesson3Tests : BaseCurioTests
{
    [Test]
    public async Task NewPageStartsWithEmptySlottedPageMetadata()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        var page = await file.AppendAsync();
        var slotData = page.SlotMeta;
        
        // Create a fresh page and inspect the slotted-page metadata after the
        // 12-byte Curio page header. Verify slot count is zero, free-space start
        // is 20, free-space end is 4096, and the reserved field is zero.
        Assert.That(slotData.SlotCount, Is.EqualTo(0));
        Assert.That(slotData.FreeSpaceStart, Is.EqualTo(20));
        Assert.That(slotData.FreeSpaceEnd, Is.EqualTo(4096));
        Assert.That(slotData.Reserved, Is.EqualTo(0));
    }

    [Test]
    public async Task InsertingFirstRecordReturnsSlotZero()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        var page = await file.AppendAsync();

        var data = "DRU"u8.ToArray();
        var slot = await page.WriteSlotAsync(data);
        
        // Insert one recognizable byte sequence. Verify the returned slot
        // identifier is zero and the slot count becomes one.
        
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(1));
        Assert.That(slot.Index, Is.EqualTo(0));
    }

    [Test]
    public async Task InsertedRecordCanBeReadBackUnchanged()
    {
        using var file = await CurioFile.OpenAsync(DbFileName);
        var page = await file.AppendAsync();

        var data = "DRU"u8.ToArray();
        var slot = await page.WriteSlotAsync(data);

        // Insert a non-zero byte sequence, read it by slot identifier, and
        // compare every returned byte with the original sequence.
        var reslot = await page.ReadSlotAsync(slot.Index);
        
        Assert.That(reslot.ToArray().SequenceCompareTo(data), Is.EqualTo(0));
    }

    [Test]
    public void RecordsOfDifferentLengthsRemainIndependentlyReadable()
    {
        // Insert several records with different lengths and recognizable
        // contents. Verify each slot returns only its own exact record bytes.
        Assert.Fail("Support independent variable-length records.");
    }

    [Test]
    public void SlotEntriesContainBigEndianOffsetsAndLengths()
    {
        // Insert a record and inspect the raw slot entry. Verify its absolute
        // record offset and byte length use the documented big-endian format.
        Assert.Fail("Encode slot offsets and lengths deterministically.");
    }

    [Test]
    public void SlotDirectoryAndRecordRangesDoNotOverlap()
    {
        // Insert multiple records and inspect the slot metadata. Verify the
        // directory grows forward, records grow backward, and no ranges overlap.
        Assert.Fail("Maintain non-overlapping slotted-page regions.");
    }

    [Test]
    public void InvalidSlotIdentifiersAreRejected()
    {
        // Try to read a slot equal to the slot count and a much larger slot.
        // Both are missing slots and must be rejected without changing the page.
        Assert.Fail("Reject missing slot identifiers.");
    }

    [Test]
    public void RecordThatDoesNotFitIsRejected()
    {
        // Attempt to insert a record whose bytes plus a 4-byte slot entry exceed
        // the available free space. Reject it explicitly rather than extending
        // the page or creating an invalid slot.
        Assert.Fail("Reject records that do not fit in the page.");
    }

    [Test]
    public void FailedInsertLeavesTheCompletePageUnchanged()
    {
        // Capture all 4096 page bytes, attempt an insertion that cannot fit,
        // and compare the complete page afterward with the original snapshot.
        Assert.Fail("Make failed insertions atomic from the page's perspective.");
    }

    [Test]
    public void PageHeaderRemainsValidAfterRecordInsertion()
    {
        // Insert records and verify the Lesson 2 page header is unchanged and
        // still validates, including its page number and format version.
        Assert.Fail("Preserve the existing page header while inserting records.");
    }

    [Test]
    public void RecordsSurviveWriteCloseReopenAndRead()
    {
        // Insert records, write and flush the page, dispose the file, reopen it,
        // and read the same slots. Compare complete record contents and metadata.
        Assert.Fail("Persist slotted-page records across a file round trip.");
    }
}
