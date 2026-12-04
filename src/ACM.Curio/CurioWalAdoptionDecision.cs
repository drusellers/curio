using System.Collections.Immutable;

namespace ACM.Curio;

/// <summary>Candidate metadata authority, not an executable migration or force certificate. See WAL-REGISTRY.md.</summary>
internal sealed record CurioWalAdoptionDecision(Guid DatabaseId, Guid TransactionId, long BaseLsn, long CommitLsn,
    long RegistryGeneration, string BaseCheckpointDigest, string PreviousRegistryDigest, string RegistryDigest,
    string PageLogDigest, ImmutableArray<CurioWalNamespaceChange> Changes);
