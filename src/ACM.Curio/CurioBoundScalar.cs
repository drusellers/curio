using ACM.Curio.Types;

namespace ACM.Curio;

internal sealed record CurioBoundScalar(CurioColumnType? Type, bool Nullable, string Description, Func<CurioQueryRow, CurioValue> Evaluate);
