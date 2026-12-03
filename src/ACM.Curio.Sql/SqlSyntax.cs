using System.Collections.Immutable;
using System.Text.Json.Serialization;
using ACM.Curio.Parsing;

namespace ACM.Curio.Sql;

public abstract record SqlNode(PegSpan Span);
public sealed record SqlIdentifier(string Text, PegSpan Span) : SqlNode(Span);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SqlSelectStatement), "select")]
[JsonDerivedType(typeof(SqlInsertStatement), "insert")]
[JsonDerivedType(typeof(SqlUpdateStatement), "update")]
[JsonDerivedType(typeof(SqlDeleteStatement), "delete")]
[JsonDerivedType(typeof(SqlCreateTableStatement), "createTable")]
[JsonDerivedType(typeof(SqlDropTableStatement), "dropTable")]
public abstract record SqlStatement(PegSpan Span) : SqlNode(Span);
public sealed record SqlSelectStatement(ImmutableArray<SqlSelectItem> Items, SqlTableReference From,
    ImmutableArray<SqlJoin> Joins, SqlWhereClause? Where, SqlOrderClause? OrderBy, SqlLimitClause? Limit, PegSpan Span) : SqlStatement(Span);
public sealed record SqlInsertStatement(SqlIdentifier Table, ImmutableArray<SqlIdentifier> Columns,
    ImmutableArray<SqlValuesRow> Rows, PegSpan Span) : SqlStatement(Span);
public sealed record SqlUpdateStatement(SqlIdentifier Table, ImmutableArray<SqlAssignment> Assignments, SqlWhereClause? Where, PegSpan Span) : SqlStatement(Span);
public sealed record SqlDeleteStatement(SqlIdentifier Table, SqlWhereClause? Where, PegSpan Span) : SqlStatement(Span);
public sealed record SqlCreateTableStatement(SqlIdentifier Table, bool IfNotExists, ImmutableArray<SqlColumnDefinition> Columns, PegSpan Span) : SqlStatement(Span);
public sealed record SqlDropTableStatement(SqlIdentifier Table, bool IfExists, PegSpan Span) : SqlStatement(Span);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SqlColumnExpression), "column")]
[JsonDerivedType(typeof(SqlIntegerExpression), "integer")]
[JsonDerivedType(typeof(SqlStringExpression), "string")]
[JsonDerivedType(typeof(SqlNullExpression), "null")]
[JsonDerivedType(typeof(SqlParameterExpression), "parameter")]
[JsonDerivedType(typeof(SqlStarExpression), "star")]
public abstract record SqlExpression(PegSpan Span) : SqlNode(Span);
public sealed record SqlColumnExpression(ImmutableArray<SqlIdentifier> Parts, PegSpan Span) : SqlExpression(Span);
// Keep decimal spelling/precision; range and parameter types belong to binding, not syntax.
public sealed record SqlIntegerExpression(string Text, PegSpan Span) : SqlExpression(Span);
public sealed record SqlStringExpression(string Value, PegSpan Span) : SqlExpression(Span);
public sealed record SqlNullExpression(PegSpan Span) : SqlExpression(Span);
public sealed record SqlParameterExpression(SqlIdentifier Name, PegSpan Span) : SqlExpression(Span);
public sealed record SqlStarExpression(SqlIdentifier? Qualifier, PegSpan Span) : SqlExpression(Span);

public enum SqlComparison { Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual }
public enum SqlLogicalOperator { And, Or }
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SqlComparisonPredicate), "comparison")]
[JsonDerivedType(typeof(SqlNullPredicate), "isNull")]
[JsonDerivedType(typeof(SqlLogicalPredicate), "logical")]
[JsonDerivedType(typeof(SqlNotPredicate), "not")]
[JsonDerivedType(typeof(SqlGroupedPredicate), "group")]
[JsonDerivedType(typeof(SqlTruthPredicate), "truth")]
public abstract record SqlPredicate(PegSpan Span) : SqlNode(Span);
public sealed record SqlComparisonPredicate(SqlExpression Left, SqlComparison Operator, SqlExpression Right, PegSpan Span) : SqlPredicate(Span);
public sealed record SqlNullPredicate(SqlExpression Expression, bool Negated, PegSpan Span) : SqlPredicate(Span);
public sealed record SqlLogicalPredicate(SqlPredicate Left, SqlLogicalOperator Operator, SqlPredicate Right, PegSpan Span) : SqlPredicate(Span);
public sealed record SqlNotPredicate(SqlPredicate Operand, PegSpan Span) : SqlPredicate(Span);
public sealed record SqlGroupedPredicate(SqlPredicate Predicate, PegSpan Span) : SqlPredicate(Span);
public sealed record SqlTruthPredicate(bool Value, PegSpan Span) : SqlPredicate(Span);

public sealed record SqlSelectItem(SqlExpression Expression, SqlIdentifier? Alias, PegSpan Span) : SqlNode(Span);
public sealed record SqlTableReference(SqlIdentifier Name, SqlIdentifier? Alias, PegSpan Span) : SqlNode(Span);
public enum SqlJoinKind { Inner, Left }
public sealed record SqlJoin(SqlJoinKind Kind, SqlTableReference Table, SqlPredicate On, PegSpan Span) : SqlNode(Span);
public sealed record SqlWhereClause(SqlPredicate Condition, PegSpan Span) : SqlNode(Span);
public enum SqlOrderDirection { Ascending, Descending }
public enum SqlNullOrder { First, Last }
public sealed record SqlOrderTerm(SqlColumnExpression Column, SqlOrderDirection? Direction, SqlNullOrder? Nulls, PegSpan Span) : SqlNode(Span);
public sealed record SqlOrderClause(ImmutableArray<SqlOrderTerm> Terms, PegSpan Span) : SqlNode(Span);
public sealed record SqlLimitClause(SqlExpression Count, PegSpan Span) : SqlNode(Span);
public sealed record SqlValuesRow(ImmutableArray<SqlExpression> Values, PegSpan Span) : SqlNode(Span);
public sealed record SqlAssignment(SqlIdentifier Column, SqlExpression Value, PegSpan Span) : SqlNode(Span);
public enum SqlDataType { Int64, Text, DateTime, DateTimeZ, Duration }
public enum SqlNullability { Unspecified, Null, NotNull }
public sealed record SqlColumnDefinition(SqlIdentifier Name, SqlDataType Type, SqlNullability Nullability, PegSpan Span) : SqlNode(Span);
