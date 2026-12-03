namespace ACM.Curio;

public abstract partial record CurioPredicate
{
    public sealed record And(CurioPredicate Left, CurioPredicate Right) : CurioPredicate;
}
