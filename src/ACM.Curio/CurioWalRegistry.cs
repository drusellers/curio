using System.Collections.Immutable;

namespace ACM.Curio;

internal sealed record CurioWalRegistry(Guid DatabaseId, long Generation, long CommitLsn, ImmutableArray<CurioWalRegistryEntry> Entries);
