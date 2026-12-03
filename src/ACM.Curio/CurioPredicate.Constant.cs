namespace ACM.Curio;

public abstract partial record CurioPredicate
{
    public sealed record Constant(CurioTruth Value) : CurioPredicate;
}
