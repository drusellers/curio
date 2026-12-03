namespace ACM.Curio;

public abstract partial record CurioScalarExpression
{
    public sealed record Column(string Name) : CurioScalarExpression;
}
