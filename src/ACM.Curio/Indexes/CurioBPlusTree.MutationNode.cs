using ACM.Curio.Types;

namespace ACM.Curio.Indexes;

internal static partial class CurioBPlusTree
{
    sealed class MutationNode(uint page, int level, long next, List<CurioRecord> entries)
    {
        internal uint Page = page;
        internal int Level = level;
        internal long Next = next;
        internal List<CurioRecord> Entries = entries;
        internal CurioValue Minimum => Entries[0].Values[0];
    }
}
