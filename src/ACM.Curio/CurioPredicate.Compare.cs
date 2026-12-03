namespace ACM.Curio;

public abstract partial record CurioPredicate
{
    public sealed record Compare(CurioScalarExpression Left, CurioComparison Comparison, CurioScalarExpression Right) : CurioPredicate;
}
