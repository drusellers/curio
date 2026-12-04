namespace ACM.Curio;

public sealed partial class CurioTransaction
{
    sealed record FileDelta(string Name, long Length, PageDelta[] Pages);
}
