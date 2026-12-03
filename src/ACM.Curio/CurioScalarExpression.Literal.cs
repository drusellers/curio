using ACM.Curio.Types;

namespace ACM.Curio;

public abstract partial record CurioScalarExpression
{
    public sealed record Literal(CurioValue Value) : CurioScalarExpression;
}
