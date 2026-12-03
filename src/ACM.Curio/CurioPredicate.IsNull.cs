namespace ACM.Curio;

public abstract partial record CurioPredicate
{
    public sealed record IsNull(CurioScalarExpression Expression, bool Negated = false) : CurioPredicate;
}
