using ACM.Curio.Types;

namespace ACM.Curio.Sql.Execution;

/// <summary>SQL-visible source identity mapped to an existing executor column path.</summary>
internal sealed record SqlInputColumn(string Name, string Qualifier, string Path, CurioColumnType Type);
