using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

internal static partial class CurioBPlusTree
{
    sealed record Child(CurioValue? Minimum, uint Page);
}
