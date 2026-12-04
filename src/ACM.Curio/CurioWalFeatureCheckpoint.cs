namespace ACM.Curio;

internal sealed record CurioWalFeatureCheckpoint(Guid DatabaseId, Guid TransactionId, long CommitLsn,
    long RegistryGeneration, string RegistryDigest, string DecisionDigest);
