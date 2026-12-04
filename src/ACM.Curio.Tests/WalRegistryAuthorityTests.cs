using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using static ACM.Curio.Tests.WalRegistryTests;

namespace ACM.Curio.Tests;

[TestFixture]
public class WalRegistryAuthorityTests
{
    static (CurioWalRegistry Previous, CurioWalRegistry Result, CurioWalAdoptionDecision Decision) Transition(CurioWalNamespaceOperation operation)
    {
        var previous = Registry(); var fresh = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var old = previous.Entries[1]; var entries = previous.Entries;
        CurioWalNamespaceChange change;
        if (operation == CurioWalNamespaceOperation.Delete)
        { entries = entries.SetItem(1, old with { Retired = true, Length = -1 }); change = new(old.Name, old.Role, operation, old.Incarnation, Guid.Empty, -1); }
        else if (operation == CurioWalNamespaceOperation.Replace)
        { entries = entries.SetItem(1, old with { Retired = true, Length = -1 }).Add(old with { Incarnation = fresh, Length = 8192 }); change = new(old.Name, old.Role, operation, old.Incarnation, fresh, 8192); }
        else if (operation == CurioWalNamespaceOperation.Create)
        { entries = entries.Add(new("index-00000001.dat", CurioWalFileRole.IndexTree, fresh, 8192)); change = new("index-00000001.dat", CurioWalFileRole.IndexTree, operation, Guid.Empty, fresh, 8192); }
        else
        { entries = entries.SetItem(1, old with { Length = 8192 }); change = new(old.Name, old.Role, operation, old.Incarnation, old.Incarnation, 8192); }
        var result = new CurioWalRegistry(Database, 2, 20, entries);
        var decision = new CurioWalAdoptionDecision(Database, Transaction, 11, 20, 2, BaselineDigest,
            CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(previous)),
            CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(result)), PageDigest, [change]);
        return (previous, result, decision);
    }
    static void Validate(CurioWalRegistry previous, CurioWalRegistry result, CurioWalAdoptionDecision decision) =>
        CurioWalRegistryTransition.Validate(Database, 11, BaselineDigest, PageDigest, previous, decision, result);
    static void Sign(byte[] bytes) => SHA256.HashData(bytes.AsSpan(0, bytes.Length - 40)).CopyTo(bytes, bytes.Length - 40);

    [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(5)]
    public void ExactNamespaceOperationsPreserveHistory(int operationCode)
    {
        var operation = (CurioWalNamespaceOperation)operationCode;
        var state = Transition(operation); Validate(state.Previous, state.Result, state.Decision);
        var bytes = CurioWalMetadataCodec.EncodeDecision(state.Decision);
        Validate(state.Previous, CurioWalMetadataCodec.DecodeRegistry(CurioWalMetadataCodec.EncodeRegistry(state.Result)), CurioWalMetadataCodec.DecodeDecision(bytes));
        var checkpoint = new CurioWalFeatureCheckpoint(Database, Transaction, 20, 2, state.Decision.RegistryDigest, CurioWalMetadataCodec.Digest(bytes));
        CurioWalRegistryTransition.ValidateCheckpoint(checkpoint, state.Decision, state.Result);
    }

    [TestCase("database")] [TestCase("base-lsn")] [TestCase("checkpoint-digest")]
    [TestCase("page-log")] [TestCase("predecessor")] [TestCase("generation")]
    [TestCase("result-digest")] [TestCase("expected-incarnation")] [TestCase("missing-change")]
    [TestCase("history-loss")] [TestCase("invented-file")]
    public void StaleGappedOrConflictingTransitionsAreIneligible(string mismatch)
    {
        var state = Transition(CurioWalNamespaceOperation.Replace); var previous = state.Previous; var result = state.Result; var decision = state.Decision;
        if (mismatch == "database") decision = decision with { DatabaseId = Guid.NewGuid() };
        if (mismatch == "base-lsn") decision = decision with { BaseLsn = 12 };
        if (mismatch == "checkpoint-digest") decision = decision with { BaseCheckpointDigest = new string('A', 64) };
        if (mismatch == "page-log") decision = decision with { PageLogDigest = new string('A', 64) };
        if (mismatch == "predecessor") decision = decision with { PreviousRegistryDigest = new string('A', 64) };
        if (mismatch == "generation") decision = decision with { RegistryGeneration = 3 };
        if (mismatch == "result-digest") decision = decision with { RegistryDigest = new string('A', 64) };
        if (mismatch == "expected-incarnation") decision = decision with { Changes = [decision.Changes[0] with { ExpectedIncarnation = First }] };
        if (mismatch == "missing-change") decision = decision with { Changes = [] };
        if (mismatch == "history-loss") result = result with { Entries = result.Entries.Where(e => !e.Retired).ToImmutableArray() };
        if (mismatch == "invented-file") result = result with { Entries = result.Entries.Add(new("index-00000001.dat", CurioWalFileRole.IndexTree, Guid.NewGuid(), 0)) };
        if (mismatch is "history-loss" or "invented-file") decision = decision with { RegistryDigest = CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(result)) };
        Assert.Throws<CurioException>(() => Validate(previous, result, decision));
    }

    [Test]
    public void RetiredIncarnationCannotBeReusedEvenAfterNameIsFree()
    {
        var deleted = Transition(CurioWalNamespaceOperation.Delete); var previous = deleted.Result;
        var result = previous with { Generation = 3, CommitLsn = 30 };
        var decision = deleted.Decision with { BaseLsn = 20, CommitLsn = 30, RegistryGeneration = 3,
            PreviousRegistryDigest = CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(previous)),
            RegistryDigest = CurioWalMetadataCodec.Digest(CurioWalMetadataCodec.EncodeRegistry(result)),
            Changes = [new("table-00000001.dat", CurioWalFileRole.TableHeap, CurioWalNamespaceOperation.Create, Guid.Empty, Second, 0)] };
        Assert.Throws<CurioException>(() => CurioWalRegistryTransition.Validate(Database, 20, BaselineDigest, PageDigest, previous, decision, result));
    }

    [TestCase("database")] [TestCase("transaction")] [TestCase("lsn")]
    [TestCase("generation")] [TestCase("registry")] [TestCase("decision")]
    public void CheckpointMustBindExactAuthorityNotJustHighWater(string mismatch)
    {
        var registry = Registry(); var decision = Decision(registry); var checkpoint = Checkpoint(decision);
        checkpoint = mismatch switch
        {
            "database" => checkpoint with { DatabaseId = Guid.NewGuid() }, "transaction" => checkpoint with { TransactionId = Guid.NewGuid() },
            "lsn" => checkpoint with { CommitLsn = 12 }, "generation" => checkpoint with { RegistryGeneration = 2 },
            "registry" => checkpoint with { RegistryDigest = new string('A', 64) }, _ => checkpoint with { DecisionDigest = new string('A', 64) },
        };
        Assert.Throws<CurioException>(() => CurioWalRegistryTransition.ValidateCheckpoint(checkpoint, decision, registry));
    }

    [TestCase("base")] [TestCase("commit")] [TestCase("generation")]
    [TestCase("checkpoint")] [TestCase("predecessor")] [TestCase("registry")]
    [TestCase("page-log")] [TestCase("count")] [TestCase("role")] [TestCase("operation")]
    public void ResignedMalformedAdoptionIsRejected(string field)
    {
        var bytes = CurioWalMetadataCodec.EncodeDecision(Decision());
        if (field == "base") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(40, 8), -1);
        if (field == "commit") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(48, 8), 7);
        if (field == "generation") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(56, 8), 0);
        if (field == "checkpoint") bytes.AsSpan(64, 32).Clear();
        if (field == "predecessor") bytes[96] = 1;
        if (field == "registry") bytes.AsSpan(128, 32).Clear();
        if (field == "page-log") bytes.AsSpan(160, 32).Clear();
        if (field == "count") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(192, 4), int.MaxValue);
        if (field == "role") bytes[208] = 99;
        if (field == "operation") bytes[209] = 99;
        Sign(bytes); Assert.Throws<CurioException>(() => CurioWalMetadataCodec.DecodeDecision(bytes));
    }

    [TestCase("database")] [TestCase("transaction")] [TestCase("lsn")]
    [TestCase("generation")] [TestCase("registry")] [TestCase("decision")]
    public void ResignedInvalidCheckpointFieldsAreRejected(string field)
    {
        var bytes = CurioWalMetadataCodec.EncodeCheckpoint(Checkpoint());
        if (field == "database") bytes.AsSpan(8, 16).Clear();
        if (field == "transaction") bytes.AsSpan(24, 16).Clear();
        if (field == "lsn") System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(40, 8), 0);
        if (field == "generation") System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(48, 8), -1);
        if (field == "registry") bytes.AsSpan(56, 32).Clear();
        if (field == "decision") bytes.AsSpan(88, 32).Clear();
        Sign(bytes); Assert.Throws<CurioException>(() => CurioWalMetadataCodec.DecodeCheckpoint(bytes));
    }

    [Test]
    public void CanonicalOrderIsVerifiedRatherThanSilentlyNormalizedOnRead()
    {
        var entries = ImmutableArray.Create(new CurioWalRegistryEntry("table-00000001.dat", CurioWalFileRole.TableHeap, First, 0),
            new CurioWalRegistryEntry("table-00000002.dat", CurioWalFileRole.TableHeap, Second, 0));
        var bytes = CurioWalMetadataCodec.EncodeRegistry(new(Database, 1, 1, entries)); var first = bytes.AsSpan(46, 45).ToArray();
        bytes.AsSpan(91, 45).CopyTo(bytes.AsSpan(46)); first.CopyTo(bytes, 91); Sign(bytes);
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.DecodeRegistry(bytes));
    }

    [Test]
    public void UnsupportedOrInconsistentNamespaceActionsCannotEncode()
    {
        var original = Decision(); var good = original.Changes[0];
        var invalid = new[]
        {
            good with { Operation = (CurioWalNamespaceOperation)0 }, good with { ExpectedIncarnation = First },
            good with { ResultIncarnation = Guid.Empty }, good with { ResultLength = -1 },
            good with { Operation = CurioWalNamespaceOperation.Create },
            good with { Operation = CurioWalNamespaceOperation.Delete, ExpectedIncarnation = First, ResultLength = -1 },
        };
        foreach (var change in invalid) Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeDecision(original with { Changes = [change] }));
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeDecision(original with { Changes = [good, good] }));
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeDecision(original with { Changes = default }));
        Assert.Throws<CurioException>(() => CurioWalMetadataCodec.EncodeDecision(original with { RegistryDigest = new string('a', 64) }));
    }
}
