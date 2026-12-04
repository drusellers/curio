using System.Collections.Immutable;
using System.Security.Cryptography;
using static ACM.Curio.Tests.WalRegistryTests;

namespace ACM.Curio.Tests;

[TestFixture]
public class WalMetadataBoundsTests
{
    sealed class ShortStream(byte[] data, int chunk) : Stream
    {
        int _position; internal int Transferred; internal bool Closed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var size = Math.Min(Math.Min(count, chunk), data.Length - _position);
            data.AsSpan(_position, size).CopyTo(buffer.AsSpan(offset)); _position += size; Transferred += size; return size;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Closed = true; base.Dispose(disposing); }
    }

    [TestCase(1)] [TestCase(3)] [TestCase(4096)]
    public void ShortNonseekableReadsRoundTripAndDoNotCloseCaller(int chunk)
    {
        var frame = CurioWalMetadataCodec.EncodeRegistry(Registry()); using var source = new ShortStream(frame, chunk);
        var bytes = CurioWalMetadataCodec.ReadBounded(source, CurioWalMetadataCodec.MaxRegistryBytes);
        Assert.That(bytes, Is.EqualTo(frame)); Assert.That(source.Closed, Is.False);
        Assert.That(CurioWalMetadataCodec.DecodeRegistry(bytes).DatabaseId, Is.EqualTo(Database));
    }

    [Test]
    public void OversizedStreamStopsAfterOneBoundedLookaheadByte()
    {
        using var source = new ShortStream(new byte[10000], 4096);
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.ReadBounded(source, 160));
        Assert.That(source.Transferred, Is.EqualTo(161)); Assert.That(source.Closed, Is.False);
        using var exact = new ShortStream(new byte[160], 3);
        Assert.That(CurioWalMetadataCodec.ReadBounded(exact, 160).Length, Is.EqualTo(160));
    }

    [TestCase(0)] [TestCase(-1)] [TestCase(262145)]
    public void InvalidReadBudgetDoesNotTouchStream(int limit)
    {
        using var source = new ShortStream(new byte[10], 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => CurioWalMetadataCodec.ReadBounded(source, limit));
        Assert.That(source.Transferred, Is.Zero);
    }

    [Test]
    public void InclusiveDecisionCountIsBoundedAndCanonicalOrderIsChecked()
    {
        var changes = Enumerable.Range(1, 1024).Select(i => new CurioWalNamespaceChange($"table-{i:x8}.dat", CurioWalFileRole.TableHeap,
            CurioWalNamespaceOperation.Adopt, Guid.Empty, Guid.Parse(i.ToString("x32")), 0)).ToImmutableArray();
        var decision = Decision() with { Changes = changes };
        var bytes = CurioWalMetadataCodec.EncodeDecision(decision);
        Assert.That(CurioWalMetadataCodec.DecodeDecision(bytes).Changes.Length, Is.EqualTo(1024));
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeDecision(decision with { Changes = changes.Add(changes[0]) }));
        var first = bytes.AsSpan(196, 61).ToArray(); bytes.AsSpan(257, 61).CopyTo(bytes.AsSpan(196)); first.CopyTo(bytes, 257);
        SHA256.HashData(bytes.AsSpan(0, bytes.Length - 40)).CopyTo(bytes, bytes.Length - 40);
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.DecodeDecision(bytes));
    }

    [Test]
    public void NoOpRegistryGenerationStillAdvancesLsnAndPreservesEveryIncarnation()
    {
        var previous = Registry(); var result = previous with { Generation = 2, CommitLsn = 12 };
        var decision = Decision() with { BaseLsn = 11, CommitLsn = 12, RegistryGeneration = 2,
            PreviousRegistryDigest = CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(previous)),
            RegistryDigest = CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(result)), Changes = [] };
        CurioWalRegistryTransition.Validate(Database, 11, BaselineDigest, PageDigest, previous, decision, result);
        Assert.Throws<CurioException>(() => CurioWalRegistryTransition.Validate(Database, 12, BaselineDigest, PageDigest, previous, decision, result));
        Assert.Throws<CurioException>(() => CurioWalRegistryTransition.Validate(Guid.NewGuid(), 11, BaselineDigest, PageDigest, previous, decision, result));
    }

    [Test]
    public void InitialAdoptionWithoutPriorCheckpointRequiresExplicitZeroBaseline()
    {
        var result = Registry(); var decision = Decision() with { BaseLsn = 0, BaseCheckpointDigest = CurioWalMetadataCodec.ZeroDigest };
        CurioWalRegistryTransition.Validate(Database, 0, CurioWalMetadataCodec.ZeroDigest, PageDigest, null, decision, result);
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeDecision(decision with { BaseCheckpointDigest = BaselineDigest }));
        Assert.Throws<CurioException>(() => CurioWalRegistryTransition.Validate(Database, 0, CurioWalMetadataCodec.ZeroDigest, PageDigest, result, decision, result));
    }

    [Test]
    public void RegistryGenerationExhaustionNeverWraps()
    {
        var previous = Registry() with { Generation = long.MaxValue };
        var result = previous with { Generation = 1, CommitLsn = 12 };
        var decision = Decision() with { BaseLsn = 11, CommitLsn = 12, Changes = [],
            RegistryDigest = CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(result)) };
        Assert.Throws<CurioException>(() => CurioWalRegistryTransition.Validate(Database, 11, BaselineDigest, PageDigest, previous, decision, result));
    }
}
