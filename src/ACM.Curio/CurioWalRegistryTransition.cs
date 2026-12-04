namespace ACM.Curio;

/// <summary>Pure candidate authority eligibility; success is NOT proof of commit/force or live write permission.</summary>
internal static class CurioWalRegistryTransition
{
    internal static void Validate(Guid expectedDatabase, long knownCheckpointLsn, string knownCheckpointDigest,
        string knownPageLogDigest, CurioWalRegistry? previous, CurioWalAdoptionDecision decision, CurioWalRegistry result)
    {
        var resultBytes = CurioWalMetadataCodec.EncodeRegistry(result);
        _ = CurioWalMetadataCodec.EncodeDecision(decision);
        void Require(bool condition, string message) { if (!condition) throw new CurioException(message); }
        Require(expectedDatabase != Guid.Empty && result.DatabaseId == expectedDatabase && decision.DatabaseId == expectedDatabase, "Registry database identity mismatch.");
        Require(decision.BaseLsn == knownCheckpointLsn && decision.BaseCheckpointDigest == knownCheckpointDigest, "Stale/gapped checkpoint baseline.");
        Require(decision.PageLogDigest == knownPageLogDigest, "Adoption page-log digest mismatch.");
        Require(result.CommitLsn == decision.CommitLsn && result.Generation == decision.RegistryGeneration &&
            decision.RegistryDigest == CurioWalMetadataCodec.Digest(resultBytes), "Adoption resulting registry mismatch.");
        var history = new Dictionary<Guid, CurioWalRegistryEntry>();
        if (previous is null)
            Require(result.Generation == 1 && decision.PreviousRegistryDigest == CurioWalMetadataCodec.ZeroDigest, "Missing previous registry.");
        else
        {
            var previousBytes = CurioWalMetadataCodec.EncodeRegistry(previous);
            Require(previous.DatabaseId == expectedDatabase && previous.CommitLsn == knownCheckpointLsn, "Previous registry identity/LSN mismatch.");
            Require(previous.Generation < long.MaxValue && result.Generation == previous.Generation + 1 &&
                decision.PreviousRegistryDigest == CurioWalMetadataCodec.Digest(previousBytes), "Registry generation/predecessor mismatch.");
            foreach (var entry in previous.Entries) history.Add(entry.Incarnation, entry);
        }
        var live = history.Values.Where(e => !e.Retired).ToDictionary(e => e.Name, StringComparer.Ordinal);
        foreach (var change in decision.Changes)
        {
            var exists = live.TryGetValue(change.Name, out var old);
            if (change.Operation is CurioWalNamespaceOperation.Adopt or CurioWalNamespaceOperation.Create)
                Require(!exists && !history.ContainsKey(change.ResultIncarnation), "Namespace name/incarnation already consumed.");
            else
                Require(exists && old!.Incarnation == change.ExpectedIncarnation && old.Role == change.Role, "Namespace expected incarnation/role mismatch.");
            if (change.Operation is CurioWalNamespaceOperation.Delete or CurioWalNamespaceOperation.Replace)
            {
                history[old!.Incarnation] = old with { Retired = true, Length = -1 }; live.Remove(old.Name);
            }
            if (change.Operation == CurioWalNamespaceOperation.Delete) continue;
            if (change.Operation != CurioWalNamespaceOperation.Update)
                Require(!history.ContainsKey(change.ResultIncarnation), "Retired/active incarnation cannot be reused.");
            var current = new CurioWalRegistryEntry(change.Name, change.Role, change.ResultIncarnation, change.ResultLength);
            history[current.Incarnation] = current; live[current.Name] = current;
        }
        Require(history.Count == result.Entries.Length && result.Entries.All(entry =>
            history.TryGetValue(entry.Incarnation, out var expected) && entry == expected), "Registry transition omits or invents namespace/history changes.");
    }

    internal static void ValidateCheckpoint(CurioWalFeatureCheckpoint checkpoint, CurioWalAdoptionDecision decision, CurioWalRegistry registry)
    {
        _ = CurioWalMetadataCodec.EncodeCheckpoint(checkpoint);
        var decisionBytes = CurioWalMetadataCodec.EncodeDecision(decision); var registryBytes = CurioWalMetadataCodec.EncodeRegistry(registry);
        if (checkpoint.DatabaseId != decision.DatabaseId || checkpoint.DatabaseId != registry.DatabaseId ||
            checkpoint.TransactionId != decision.TransactionId || checkpoint.CommitLsn != decision.CommitLsn ||
            checkpoint.CommitLsn != registry.CommitLsn || checkpoint.RegistryGeneration != decision.RegistryGeneration ||
            checkpoint.RegistryGeneration != registry.Generation || checkpoint.RegistryDigest != decision.RegistryDigest ||
            checkpoint.RegistryDigest != CurioWalMetadataCodec.Digest(registryBytes) ||
            checkpoint.DecisionDigest != CurioWalMetadataCodec.Digest(decisionBytes))
            throw new CurioException("Feature checkpoint does not bind the exact adoption/registry.");
    }
}
