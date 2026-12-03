using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

internal static partial class CurioBPlusTree
{
    sealed record Item(CurioValue? Minimum, byte[] Bytes);
}
