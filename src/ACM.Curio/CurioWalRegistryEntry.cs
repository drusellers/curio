namespace ACM.Curio;

internal sealed record CurioWalRegistryEntry(string Name, CurioWalFileRole Role, Guid Incarnation, long Length, bool Retired = false);
