namespace ACM.Curio;

public readonly record struct PageNumber(uint i)
{
    public static implicit operator PageNumber(uint value) => new(value);
    public static implicit operator uint(PageNumber value) => value.i;
}