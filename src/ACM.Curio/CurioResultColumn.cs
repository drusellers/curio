using ACM.Curio.Types;

namespace ACM.Curio;

public sealed record CurioResultColumn(string Name, CurioColumnType? Type, bool IsNullable);
