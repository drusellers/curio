namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    sealed record PageDelta(long Sequence, int Number, int Length, bool Retained, byte[] Data);
}
