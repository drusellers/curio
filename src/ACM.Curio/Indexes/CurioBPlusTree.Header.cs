namespace ACM.Curio.Indexes;

internal static partial class CurioBPlusTree
{
    internal sealed record Header(uint RootPage, int Height, long Entries, int Version);
}
