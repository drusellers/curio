using System.Collections.Immutable;

namespace ACM.Curio;

internal static partial class CurioWalMetadataCodec
{
    internal static byte[] EncodeDecision(CurioWalAdoptionDecision decision)
    {
        Identity(decision.DatabaseId); Identity(decision.TransactionId);
        Require(decision.BaseLsn >= 0 && decision.CommitLsn > decision.BaseLsn && decision.RegistryGeneration > 0, "Invalid adoption LSN/generation.");
        Hash(decision.BaseCheckpointDigest, decision.BaseLsn == 0);
        Require((decision.BaseLsn == 0) == (decision.BaseCheckpointDigest == ZeroDigest), "Adoption baseline/digest mismatch.");
        Hash(decision.PreviousRegistryDigest, decision.RegistryGeneration == 1);
        Require((decision.RegistryGeneration == 1) == (decision.PreviousRegistryDigest == ZeroDigest), "Adoption predecessor/generation mismatch.");
        Hash(decision.RegistryDigest); Hash(decision.PageLogDigest);
        Require(!decision.Changes.IsDefault && decision.Changes.Length <= MaxLiveFiles, "Adoption change limit.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in decision.Changes)
        {
            NameRole(change.Name, change.Role); Require(names.Add(change.Name), "Duplicate adoption target.");
            if (change.Operation is CurioWalNamespaceOperation.Adopt or CurioWalNamespaceOperation.Create)
                Require(change.ExpectedIncarnation == Guid.Empty && change.ResultIncarnation != Guid.Empty, "Invalid namespace creation/adoption.");
            else if (change.Operation == CurioWalNamespaceOperation.Delete)
                Require(change.ExpectedIncarnation != Guid.Empty && change.ResultIncarnation == Guid.Empty && change.ResultLength == -1, "Invalid namespace deletion.");
            else if (change.Operation == CurioWalNamespaceOperation.Update)
                Require(change.ExpectedIncarnation != Guid.Empty && change.ExpectedIncarnation == change.ResultIncarnation, "Update cannot change incarnation.");
            else if (change.Operation == CurioWalNamespaceOperation.Replace)
                Require(change.ExpectedIncarnation != Guid.Empty && change.ResultIncarnation != Guid.Empty && change.ExpectedIncarnation != change.ResultIncarnation, "Invalid namespace replacement.");
            else throw new CurioException("Unknown namespace operation.");
            if (change.Operation != CurioWalNamespaceOperation.Delete)
                Require(change.ResultLength >= 0 && change.ResultLength <= MaxLiveBytes && change.ResultLength % CurioPage.PageSize == 0, "Invalid namespace final length.");
            Require((decision.RegistryGeneration == 1) == (change.Operation == CurioWalNamespaceOperation.Adopt), "Adopt is initial-only; initial decisions only adopt.");
        }
        using var stream = new MemoryStream(); stream.Write("CURTXN03"u8);
        Identity(stream, decision.DatabaseId); Identity(stream, decision.TransactionId);
        Number(stream, decision.BaseLsn); Number(stream, decision.CommitLsn); Number(stream, decision.RegistryGeneration);
        Hash(stream, decision.BaseCheckpointDigest); Hash(stream, decision.PreviousRegistryDigest);
        Hash(stream, decision.RegistryDigest); Hash(stream, decision.PageLogDigest);
        Number(stream, decision.Changes.Length);
        foreach (var change in decision.Changes.OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            Name(stream, change.Name); stream.WriteByte((byte)change.Role); stream.WriteByte((byte)change.Operation);
            Identity(stream, change.ExpectedIncarnation); Identity(stream, change.ResultIncarnation); Number(stream, change.ResultLength);
        }
        return Frame(stream, "COMMIT03"u8, MaxDecisionBytes);
    }

    internal static CurioWalAdoptionDecision DecodeDecision(ReadOnlySpan<byte> frame)
    {
        var reader = new CurioWalMetadataReader(Payload(frame, "CURTXN03"u8, "COMMIT03"u8, MaxDecisionBytes));
        var database = reader.Guid(); var transaction = reader.Guid(); var baseline = reader.Int64(); var commit = reader.Int64(); var generation = reader.Int64();
        var checkpointDigest = reader.Digest(); var previousDigest = reader.Digest(); var registryDigest = reader.Digest(); var pageDigest = reader.Digest();
        var count = reader.Int32(); Require(count >= 0 && count <= MaxLiveFiles, "Adoption change limit.");
        var changes = ImmutableArray.CreateBuilder<CurioWalNamespaceChange>(count); string? previous = null;
        for (var i = 0; i < count; i++)
        {
            var name = reader.Name(); Require(previous is null || string.CompareOrdinal(previous, name) < 0, "Noncanonical adoption target order."); previous = name;
            var role = (CurioWalFileRole)reader.Byte(); var operation = (CurioWalNamespaceOperation)reader.Byte();
            changes.Add(new(name, role, operation, reader.Guid(), reader.Guid(), reader.Int64()));
        }
        reader.Finish();
        var decision = new CurioWalAdoptionDecision(database, transaction, baseline, commit, generation,
            checkpointDigest, previousDigest, registryDigest, pageDigest, changes.MoveToImmutable());
        _ = EncodeDecision(decision); return decision;
    }

    internal static byte[] EncodeCheckpoint(CurioWalFeatureCheckpoint checkpoint)
    {
        Identity(checkpoint.DatabaseId); Identity(checkpoint.TransactionId);
        Require(checkpoint.CommitLsn > 0 && checkpoint.RegistryGeneration > 0, "Invalid feature checkpoint LSN/generation.");
        Hash(checkpoint.RegistryDigest); Hash(checkpoint.DecisionDigest);
        using var stream = new MemoryStream(); stream.Write("CURCKP02"u8);
        Identity(stream, checkpoint.DatabaseId); Identity(stream, checkpoint.TransactionId);
        Number(stream, checkpoint.CommitLsn); Number(stream, checkpoint.RegistryGeneration);
        Hash(stream, checkpoint.RegistryDigest); Hash(stream, checkpoint.DecisionDigest);
        return Frame(stream, "CHECK002"u8, 160);
    }

    internal static CurioWalFeatureCheckpoint DecodeCheckpoint(ReadOnlySpan<byte> frame)
    {
        Require(frame.Length == 160, "Invalid feature checkpoint length.");
        var reader = new CurioWalMetadataReader(Payload(frame, "CURCKP02"u8, "CHECK002"u8, 160));
        var checkpoint = new CurioWalFeatureCheckpoint(reader.Guid(), reader.Guid(), reader.Int64(), reader.Int64(), reader.Digest(), reader.Digest());
        reader.Finish(); _ = EncodeCheckpoint(checkpoint); return checkpoint;
    }
}
