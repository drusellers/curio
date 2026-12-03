namespace ACM.Curio;

public sealed partial class CurioBufferPool
{
    internal sealed class Frame(ICurioPageSource source, uint number, CurioPage page)
    {
        internal readonly ICurioPageSource Source = source;
        internal readonly uint Number = number;
        internal CurioPage Page = page;
        internal int Pins;
        internal bool Dirty;
        internal long Stamp, Version;
    }
}
