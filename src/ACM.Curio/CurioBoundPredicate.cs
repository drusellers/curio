namespace ACM.Curio;

internal sealed record CurioBoundPredicate(string Description, Func<CurioQueryRow, CurioTruth> Evaluate);
