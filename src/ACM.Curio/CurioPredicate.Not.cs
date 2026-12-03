namespace ACM.Curio;

public abstract partial record CurioPredicate
{
    public sealed record Not(CurioPredicate Operand) : CurioPredicate;
}
