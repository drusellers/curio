namespace ACM.Curio.Sql.Execution;

/// <summary>The actual existing/created definition; IF NOT EXISTS never changes an existing schema.</summary>
public sealed record SqlCreateTableResult(bool Created, CurioTableDefinition Table);
