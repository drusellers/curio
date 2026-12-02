namespace ACM.Curio;

public readonly struct Offset(
    uint start,
    uint end,
    uint length)
{
    public uint Start { get; } = start;
    public uint End { get; } = end;
    public uint Length { get; } = length;
};