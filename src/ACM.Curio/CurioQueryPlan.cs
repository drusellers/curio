namespace ACM.Curio;

public sealed record CurioQueryPlan(string Kind, string Description, IReadOnlyList<CurioQueryPlan> Inputs);
