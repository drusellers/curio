namespace ACM.Curio;

public abstract partial record CurioPredicate
{
    public sealed record Or(CurioPredicate Left, CurioPredicate Right) : CurioPredicate;
}
