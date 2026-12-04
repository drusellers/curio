using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace ACM.Curio.Tests;

[TestFixture]
public class WalRegistryTests
{
    internal static readonly Guid Database = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
    internal static readonly Guid First = Guid.Parse("00000000-0000-0000-0000-000000000001");
    internal static readonly Guid Second = Guid.Parse("00000000-0000-0000-0000-000000000002");
    internal static readonly Guid Transaction = Guid.Parse("11111111-2222-3333-4444-555555555555");
    internal static readonly string BaselineDigest = CurioWalMetadataCodec.Digest("baseline"u8);
    internal static readonly string PageDigest = CurioWalMetadataCodec.Digest("page-log"u8);
    internal static CurioWalRegistry Registry() => new(Database, 1, 11,
        [new("catalog.dat", CurioWalFileRole.TableCatalog, First, 4096), new("table-00000001.dat", CurioWalFileRole.TableHeap, Second, 4096)]);
    internal static CurioWalAdoptionDecision Decision(CurioWalRegistry? registry = null)
    {
        registry ??= Registry();
        return new(Database, Transaction, 7, 11, 1, BaselineDigest, CurioWalMetadataCodec.ZeroDigest,
            CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(registry)), PageDigest,
            [new("catalog.dat", CurioWalFileRole.TableCatalog, CurioWalNamespaceOperation.Adopt, Guid.Empty, First, 4096),
             new("table-00000001.dat", CurioWalFileRole.TableHeap, CurioWalNamespaceOperation.Adopt, Guid.Empty, Second, 4096)]);
    }
    internal static CurioWalFeatureCheckpoint Checkpoint(CurioWalAdoptionDecision? decision = null)
    {
        decision ??= Decision(); return new(Database, decision.TransactionId, decision.CommitLsn, decision.RegistryGeneration,
            decision.RegistryDigest, CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeDecision(decision)));
    }
    static void Sign(byte[] bytes) => SHA256.HashData(bytes.AsSpan(0, bytes.Length - 40)).CopyTo(bytes, bytes.Length - 40);

    [Test]
    public void GoldenEmptyRegistryAndCheckpointFramesAreExplicitAndBounded()
    {
        var empty = new CurioWalRegistry(Database, 1, 9, []); var bytes = CurioWalMetadataCodec.EncodeRegistry(empty);
        Assert.That(bytes.Length, Is.EqualTo(86));
        Assert.That(Convert.ToHexString(bytes[..46]), Is.EqualTo("435552524547303100112233445566778899AABBCCDDEEFF00000000000000010000000000000009000300000000"));
        Assert.That(bytes[^8..], Is.EqualTo("REGEND01"u8.ToArray()));
        Assert.That(bytes.AsSpan(bytes.Length - 40, 32).ToArray(), Is.EqualTo(SHA256.HashData(bytes.AsSpan(0, bytes.Length - 40))));
        var checkpoint = CurioWalMetadataCodec.EncodeCheckpoint(Checkpoint()); Assert.That(checkpoint.Length, Is.EqualTo(160));
        Assert.That(checkpoint[..8], Is.EqualTo("CURCKP02"u8.ToArray())); Assert.That(checkpoint[^8..], Is.EqualTo("CHECK002"u8.ToArray()));
        Assert.That(BinaryPrimitives.ReadInt64BigEndian(checkpoint.AsSpan(40, 8)), Is.EqualTo(11));
    }

    [Test]
    public void CanonicalRoundTripsBindExactRegistryDecisionAndCheckpoint()
    {
        var registry = Registry(); var decision = Decision(registry); var checkpoint = Checkpoint(decision);
        var frames = new[] { CurioWalMetadataCodec.EncodeRegistry(registry), CurioWalMetadataCodec.EncodeDecision(decision), CurioWalMetadataCodec.EncodeCheckpoint(checkpoint) };
        var decoded = CurioWalMetadataCodec.DecodeRegistry(frames[0]); var adopted = CurioWalMetadataCodec.DecodeDecision(frames[1]);
        var completed = CurioWalMetadataCodec.DecodeCheckpoint(frames[2]);
        CurioWalRegistryTransition.Validate(Database, 7, BaselineDigest, PageDigest, null, adopted, decoded);
        CurioWalRegistryTransition.ValidateCheckpoint(completed, adopted, decoded);
        Assert.That(CurioWalMetadataCodec.EncodeRegistry(decoded), Is.EqualTo(frames[0]));
        Assert.That(CurioWalMetadataCodec.EncodeDecision(adopted), Is.EqualTo(frames[1]));
        Assert.That(CurioWalMetadataCodec.EncodeCheckpoint(completed), Is.EqualTo(frames[2]));
        Assert.That(CurioWalMetadataCodec.EncodeRegistry(registry with { Entries = registry.Entries.Reverse().ToImmutableArray() }), Is.EqualTo(frames[0]));
        Assert.That(CurioWalMetadataCodec.EncodeDecision(decision with { Changes = decision.Changes.Reverse().ToImmutableArray() }), Is.EqualTo(frames[1]));
        foreach (var frame in frames) Array.Fill(frame, (byte)0);
        Assert.That(decoded.Entries[0].Name, Is.EqualTo("catalog.dat"));
        Assert.That(adopted.RegistryDigest, Is.EqualTo(decision.RegistryDigest));
    }

    [TestCase("registry")] [TestCase("decision")] [TestCase("checkpoint")]
    public void EveryPrefixEverySingleByteFlipAndTrailingDataAreRejected(string kind)
    {
        var bytes = kind switch { "registry" => CurioWalMetadataCodec.EncodeRegistry(Registry()), "decision" => CurioWalMetadataCodec.EncodeDecision(Decision()), _ => CurioWalMetadataCodec.EncodeCheckpoint(Checkpoint()) };
        void Decode(byte[] frame) { if (kind == "registry") _ = CurioWalMetadataCodec.DecodeRegistry(frame); else if (kind == "decision") _ = CurioWalMetadataCodec.DecodeDecision(frame); else _ = CurioWalMetadataCodec.DecodeCheckpoint(frame); }
        for (var i = 0; i < bytes.Length; i++)
        {
            var bad = bytes.ToArray(); bad[i] ^= 1; Assert.Throws<CurioException>(() => Decode(bad), "flip " + i);
            Assert.Throws<CurioException>(() => Decode(bytes[..i]), "prefix " + i);
        }
        Assert.Throws<CurioException>(() => Decode(bytes.Concat(new byte[] { 0 }).ToArray()));
    }

    [TestCase("database")] [TestCase("generation")] [TestCase("lsn")] [TestCase("format")]
    [TestCase("count")] [TestCase("name-length")] [TestCase("unicode-name")]
    [TestCase("role")] [TestCase("state")] [TestCase("incarnation")] [TestCase("length")]
    public void ResignedInvalidRegistryFieldsAreRejected(string field)
    {
        var bytes = CurioWalMetadataCodec.EncodeRegistry(Registry());
        if (field == "database") bytes.AsSpan(8, 16).Clear();
        if (field == "generation") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(24, 8), 0);
        if (field == "lsn") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(32, 8), -1);
        if (field == "format") bytes[41] = 4;
        if (field == "count") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(42, 4), int.MaxValue);
        if (field == "name-length") bytes[46] = 255;
        if (field == "unicode-name") bytes[47] = 255;
        if (field == "role") bytes[58] = 99;
        if (field == "state") bytes[59] = 9;
        if (field == "incarnation") bytes.AsSpan(60, 16).Clear();
        if (field == "length") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(76, 8), 3);
        Sign(bytes); Assert.Throws<CurioException>(() => CurioWalMetadataCodec.DecodeRegistry(bytes));
    }

    [TestCase("../catalog.dat")] [TestCase("CATALOG.DAT")] [TestCase("primary.dat")]
    [TestCase("wal.checkpoint")] [TestCase("table-00000000.dat")] [TestCase("table-0000000g.dat")]
    [TestCase("table-00000001.index-dirty")] [TestCase("/catalog.dat")]
    public void RegistryNeverGrantsOwnershipFromUnsafeOrWrongRoleNames(string name)
    {
        var registry = Registry() with { Entries = [new(name, CurioWalFileRole.TableCatalog, First, 0)] };
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeRegistry(registry));
    }

    [TestCase("duplicate-identity")] [TestCase("duplicate-name")] [TestCase("wrong-role")]
    [TestCase("empty-id")] [TestCase("unaligned")] [TestCase("negative")]
    [TestCase("oversize")] [TestCase("retired-length")] [TestCase("default-array")]
    public void InvalidRegistryModelsAreRefusedBeforeEncoding(string kind)
    {
        var registry = Registry(); var entry = registry.Entries[0];
        registry = kind switch
        {
            "duplicate-identity" => registry with { Entries = [entry, registry.Entries[1] with { Incarnation = First }] },
            "duplicate-name" => registry with { Entries = [entry, entry with { Incarnation = Second }] },
            "wrong-role" => registry with { Entries = [entry with { Role = CurioWalFileRole.IndexTree }] },
            "empty-id" => registry with { Entries = [entry with { Incarnation = Guid.Empty }] },
            "unaligned" => registry with { Entries = [entry with { Length = 1 }] },
            "negative" => registry with { Entries = [entry with { Length = -1 }] },
            "oversize" => registry with { Entries = [entry with { Length = CurioWalMetadataCodec.MaxLiveBytes + 4096 }] },
            "retired-length" => registry with { Entries = [entry with { Retired = true }] },
            _ => registry with { Entries = default },
        };
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeRegistry(registry));
    }

    [Test]
    public void InclusiveRegistryLimitsAndHistoryAreBoundedWithoutPruning()
    {
        var entries = Enumerable.Range(1, 4096).Select(i => new CurioWalRegistryEntry("table-00000001.dat", CurioWalFileRole.TableHeap,
            Guid.Parse(i.ToString("x32")), -1, true)).ToImmutableArray();
        var registry = new CurioWalRegistry(Database, 1, 1, entries);
        Assert.That(CurioWalMetadataCodec.DecodeRegistry(CurioWalMetadataCodec.EncodeRegistry(registry)).Entries.Length, Is.EqualTo(4096));
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeRegistry(registry with { Entries = entries.Add(entries[0] with { Incarnation = Guid.NewGuid() }) }));
        var live = Enumerable.Range(1, 1024).Select(i => new CurioWalRegistryEntry($"table-{i:x8}.dat", CurioWalFileRole.TableHeap, Guid.Parse(i.ToString("x32")), 65536)).ToImmutableArray();
        _ = CurioWalMetadataCodec.EncodeRegistry(registry with { Entries = live });
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeRegistry(registry with { Entries = live.SetItem(0, live[0] with { Length = 69632 }) }));
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeRegistry(registry with { Entries = live.Add(new("table-00000401.dat", CurioWalFileRole.TableHeap, Guid.NewGuid(), 0)) }));
    }
}
