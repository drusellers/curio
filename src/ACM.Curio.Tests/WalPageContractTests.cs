using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ACM.Curio.Tests;

[TestFixture]
public class WalPageContractTests
{
    static readonly Guid Identity = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
    static byte[] Page() => CurioWalPageCodec.Encode(Identity, 7, 42, new byte[] { 1, 2, 3 });
    static void Sign(byte[] bytes) => SHA256.HashData(bytes[..48].Concat(bytes[80..]).ToArray()).CopyTo(bytes, 48);

    [Test]
    public void GoldenEnvelopeUsesNetworkGuidBigEndianNumbersAndFullChecksum()
    {
        var bytes = Page(); Assert.That(bytes.Length, Is.EqualTo(4096));
        Assert.That(Convert.ToHexString(bytes[..40]), Is.EqualTo("43555230000300000000000700112233445566778899AABBCCDDEEFF000000000000002A00000003"));
        Assert.That(bytes[40..48], Is.All.Zero); Assert.That(bytes[80..83], Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(bytes[83..], Is.All.Zero);
        Assert.That(bytes[48..80], Is.EqualTo(SHA256.HashData(bytes[..48].Concat(bytes[80..]).ToArray())));
    }

    [TestCase(0)] [TestCase(1)] [TestCase(8)] [TestCase(64)] [TestCase(4016)]
    public void PayloadRoundTripsWithoutAliasing(int length)
    {
        var payload = Enumerable.Range(0, length).Select(i => (byte)i).ToArray(); var expected = payload.ToArray();
        var bytes = CurioWalPageCodec.Encode(Identity, uint.MaxValue, long.MaxValue, payload); Array.Fill(payload, (byte)255);
        var decoded = CurioWalPageCodec.Decode(Identity, uint.MaxValue, bytes); Array.Fill(bytes, (byte)0);
        Assert.That(decoded.FileIdentity, Is.EqualTo(Identity)); Assert.That(decoded.PageNumber, Is.EqualTo(uint.MaxValue));
        Assert.That(decoded.Lsn, Is.EqualTo(long.MaxValue)); Assert.That(decoded.Payload.ToArray(), Is.EqualTo(expected));
    }

    [TestCase(0L)] [TestCase(1L)] [TestCase(long.MaxValue)]
    public void NonnegativeLsnBoundariesAreStructuralNotCommitProof(long lsn)
    {
        var bytes = CurioWalPageCodec.Encode(Identity, 0, lsn, []);
        Assert.That(CurioWalPageCodec.Decode(Identity, 0, bytes).Lsn, Is.EqualTo(lsn));
    }

    [Test]
    public void EverySingleByteCorruptionIsRejected()
    {
        var original = Page();
        for (var i = 0; i < original.Length; i++)
        {
            var bad = original.ToArray(); bad[i] ^= 1;
            Assert.Throws<CurioException>(() => CurioWalPageCodec.Decode(Identity, 7, bad), "byte " + i);
        }
    }

    [TestCase("magic")] [TestCase("version")] [TestCase("kind")] [TestCase("flags")]
    [TestCase("reserved")] [TestCase("negative-lsn")] [TestCase("negative-length")]
    [TestCase("oversize-length")] [TestCase("padding")] [TestCase("empty-identity")]
    public void ResignedInvalidFieldsRemainInvalid(string field)
    {
        var bytes = Page();
        if (field == "magic") bytes[0] = 0;
        if (field == "version") BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), 4);
        if (field == "kind") bytes[6] = 1;
        if (field == "flags") bytes[7] = 1;
        if (field == "reserved") bytes[47] = 1;
        if (field == "negative-lsn") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(28, 8), -1);
        if (field == "negative-length") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(36, 4), -1);
        if (field == "oversize-length") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(36, 4), 4017);
        if (field == "padding") bytes[^1] = 1;
        if (field == "empty-identity") bytes.AsSpan(12, 16).Clear();
        Sign(bytes); Assert.Throws<CurioException>(() => CurioWalPageCodec.Decode(Identity, 7, bytes));
    }

    [Test]
    public void ValidChecksumDoesNotPermitWrongFileOrPage()
    {
        var bytes = Page(); Assert.Throws<CurioException>(() => CurioWalPageCodec.Decode(Guid.NewGuid(), 7, bytes));
        Assert.Throws<CurioException>(() => CurioWalPageCodec.Decode(Identity, 8, bytes));
    }

    [TestCase(0)] [TestCase(12)] [TestCase(79)] [TestCase(4095)] [TestCase(4097)]
    public void ExactPhysicalLengthRequired(int length) => Assert.Throws<CurioException>(() => CurioWalPageCodec.Decode(Identity, 7, new byte[length]));

    [Test]
    public void InvalidEncoderArgumentsAreNotNormalized()
    {
        Assert.Throws<ArgumentException>(() => CurioWalPageCodec.Encode(Guid.Empty, 0, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => CurioWalPageCodec.Encode(Identity, 0, -1, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => CurioWalPageCodec.Encode(Identity, 0, 1, new byte[4017]));
        Assert.Throws<ArgumentException>(() => CurioWalPageCodec.Decode(Guid.Empty, 7, Page()));
    }

    [Test]
    public void CandidateAndLiveReadersRefuseImplicitVersionConversion()
    {
        var candidate = CurioWalPageCodec.Encode(Identity, 0, 1, []);
        Assert.Throws<CurioException>(() => new CurioPage(0, candidate));
        var live = CurioPage.CreatePageMemory(0).ToArray(); var before = live.ToArray();
        Assert.Throws<CurioException>(() => CurioWalPageCodec.Decode(Identity, 0, live));
        Assert.That(live, Is.EqualTo(before)); Assert.That(new CurioPage(0, live).Header.FormatVersion, Is.EqualTo(CurioPageHeader.CurioFormatVersion.MutableSlots));
    }

    [Test]
    public void LiveFileReaderRefusesCandidateWithoutModifyingBytes()
    {
        var path = Path.Combine(Path.GetTempPath(), "curio-v3-refusal-" + Guid.NewGuid().ToString("N") + ".dat");
        var bytes = CurioWalPageCodec.Encode(Identity, 0, 1, []);
        try
        {
            File.WriteAllBytes(path, bytes);
            using (var file = CurioFile.Open(path)) Assert.Throws<CurioException>(() => file.Read(0));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
        }
        finally { File.Delete(path); }
    }

    [Test]
    public void FullLegacySlotDirectoryAlsoExceedsCandidateCapacity()
    {
        var page = new CurioPage(0, CurioPage.CreatePageMemory(0));
        var count = page.SlotMeta.FreeSpace / CurioSlotEntry.Length;
        for (var i = 0; i < count; i++) page.WriteSlot([]);
        Assert.That(page.SlotMeta.SlotCount, Is.EqualTo(1019)); Assert.That(page.SlotMeta.FreeSpace, Is.Zero);
        var candidateSlots = (CurioPage.PageSize - CurioWalPageCodec.HeaderLength - CurioSlotMetadata.Length) / CurioSlotEntry.Length;
        Assert.That(candidateSlots, Is.EqualTo(1002)); Assert.That(count, Is.GreaterThan(candidateSlots));
        Assert.That(page.ReadSlot(1018).Length, Is.Zero);
    }

    [Test]
    public void ExistingMaximumRecordCannotBeSilentlyReinterpretedInSmallerPayload()
    {
        var page = new CurioPage(0, CurioPage.CreatePageMemory(0));
        var maximum = CurioPage.PageSize - CurioPageHeader.Length - CurioSlotMetadata.Length - CurioSlotEntry.Length;
        page.WriteSlot(new byte[maximum]); Assert.That(maximum, Is.EqualTo(4072));
        Assert.That(maximum, Is.GreaterThan(CurioWalPageCodec.PayloadCapacity));
        Assert.Throws<ArgumentOutOfRangeException>(() => CurioWalPageCodec.Encode(Identity, 0, 1, page.Payload().Span));
        Assert.That(page.ReadSlot(0).Length, Is.EqualTo(maximum));
    }
}
