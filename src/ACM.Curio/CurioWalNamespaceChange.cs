namespace ACM.Curio;

internal sealed record CurioWalNamespaceChange(string Name, CurioWalFileRole Role, CurioWalNamespaceOperation Operation,
    Guid ExpectedIncarnation, Guid ResultIncarnation, long ResultLength);
