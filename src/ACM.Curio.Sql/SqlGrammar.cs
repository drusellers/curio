using System.Collections.Immutable;
using ACM.Curio.Parsing;
using static ACM.Curio.Sql.SqlLexicon;

namespace ACM.Curio.Sql;

internal sealed partial class SqlGrammar
{
    readonly SqlLexicon _lex = new();
    PegParser<SqlToken> K(string text) => _lex.Keyword(text);
    PegParser<SqlToken> S(string text) => _lex.Symbol(text);
    PegParser<string> W(string text) => _lex.Word(text);
    PegParser<PegOption<SqlIdentifier>> Alias() => OptionalWhen(Peg.Choice(W("AS").Select(_ => true), _lex.RawIdentifier.Select(_ => true)),
        Peg.Choice(K("AS").After(_lex.Identifier.Label("alias identifier")), _lex.Identifier));
    PegParser<SqlTableReference> Table() => _lex.Identifier.Then(Alias()).Select(pair => new SqlTableReference(pair.Left,
        pair.Right.HasValue ? pair.Right.Value : null, Cover(pair.Left.Span, pair.Right.HasValue ? pair.Right.Value.Span : pair.Left.Span)));
    internal PegParser<SqlStatement> Build()
    {
        var predicate = Predicate();
        var where = K("WHERE").Then(predicate).Select(pair => new SqlWhereClause(pair.Right, Cover(pair.Left.Span, pair.Right.Span)));
        var optionalWhere = OptionalWhen(W("WHERE"), where);
        var statement = Peg.Choice(Select(optionalWhere, predicate), Insert(), Update(optionalWhere), Delete(optionalWhere), Create(), Drop());
        var terminator = OptionalWhen(Peg.Literal(";"), S(";"));
        return _lex.Trivia.After(statement).Then(terminator).Select(pair => pair.Right.HasValue ?
            pair.Left with { Span = Cover(pair.Left.Span, pair.Right.Value.Span) } : pair.Left)
            .Before(Peg.End().Label("end of statement (unsupported syntax or extra statement)"));
    }
    PegParser<SqlStatement> Select(PegParser<PegOption<SqlWhereClause>> where, PegParser<SqlPredicate> predicate)
    {
        var star = Peg.Choice(_lex.Identifier.Then(S(".")).Then(S("*")).Select(pair => (SqlExpression)new SqlStarExpression(
                pair.Left.Left, Cover(pair.Left.Left.Span, pair.Right.Span))),
            S("*").Select(token => (SqlExpression)new SqlStarExpression(null, token.Span)));
        var item = Peg.Choice(star.Select(value => new SqlSelectItem(value, null, value.Span)),
            _lex.Scalar.Then(Alias()).Select(pair => new SqlSelectItem(pair.Left, pair.Right.HasValue ? pair.Right.Value : null,
                Cover(pair.Left.Span, pair.Right.HasValue ? pair.Right.Value.Span : pair.Left.Span))));
        var header = K("SELECT").Then(item.SeparatedBy(S(","), 1, 64)).Before(K("FROM")).Then(Table())
            .Select(pair => new SqlSelectStatement(pair.Left.Right.ToImmutableArray(), pair.Right, [], null, null, null, Cover(pair.Left.Left.Span, pair.Right.Span)));
        var joinKind = Peg.Choice(K("LEFT").Then(OptionalWhen(W("OUTER"), K("OUTER"))).Before(K("JOIN"))
                .Select(pair => (Kind: SqlJoinKind.Left, Span: pair.Left.Span)),
            K("INNER").Before(K("JOIN")).Select(token => (Kind: SqlJoinKind.Inner, token.Span)),
            K("JOIN").Select(token => (Kind: SqlJoinKind.Inner, token.Span)));
        var join = joinKind.Then(Table()).Before(K("ON")).Then(predicate).Select(pair =>
            new SqlJoin(pair.Left.Left.Kind, pair.Left.Right, pair.Right, Cover(pair.Left.Left.Span, pair.Right.Span)));
        var start = Peg.Choice(W("JOIN"), W("INNER"), W("LEFT"));
        var withJoins = header.Then(join.ManyWhile(start, max: 8)).Select(pair => pair.Left with
        { Joins = pair.Right.ToImmutableArray(), Span = pair.Right.Count == 0 ? pair.Left.Span : Cover(pair.Left.Span, pair.Right[^1].Span) });
        var withWhere = withJoins.Then(where).Select(pair => pair.Right.HasValue ? pair.Left with
        { Where = pair.Right.Value, Span = Cover(pair.Left.Span, pair.Right.Value.Span) } : pair.Left);
        var direction = OptionalWhen(Peg.Choice(W("ASC"), W("DESC")), Peg.Choice(K("ASC"), K("DESC")));
        var nullOrder = OptionalWhen(W("NULLS"), K("NULLS").After(Peg.Choice(K("FIRST"), K("LAST"))));
        var orderTerm = _lex.Column.Then(direction).Then(nullOrder).Select(pair => new SqlOrderTerm(pair.Left.Left,
            pair.Left.Right.HasValue ? (pair.Left.Right.Value.Text.Equals("ASC", StringComparison.OrdinalIgnoreCase) ? SqlOrderDirection.Ascending : SqlOrderDirection.Descending) : null,
            pair.Right.HasValue ? (pair.Right.Value.Text.Equals("FIRST", StringComparison.OrdinalIgnoreCase) ? SqlNullOrder.First : SqlNullOrder.Last) : null,
            Cover(pair.Left.Left.Span, pair.Right.HasValue ? pair.Right.Value.Span : pair.Left.Right.HasValue ? pair.Left.Right.Value.Span : pair.Left.Left.Span)));
        var order = K("ORDER").Before(K("BY")).Then(orderTerm.SeparatedBy(S(","), 1, 64)).Select(pair =>
            new SqlOrderClause(pair.Right.ToImmutableArray(), Cover(pair.Left.Span, pair.Right[^1].Span)));
        var withOrder = withWhere.Then(OptionalWhen(W("ORDER"), order)).Select(pair => pair.Right.HasValue ? pair.Left with
        { OrderBy = pair.Right.Value, Span = Cover(pair.Left.Span, pair.Right.Value.Span) } : pair.Left);
        var limit = K("LIMIT").Then(_lex.UnsignedCount).Select(pair => new SqlLimitClause(pair.Right, Cover(pair.Left.Span, pair.Right.Span)));
        return withOrder.Then(OptionalWhen(W("LIMIT"), limit)).Select(pair => (SqlStatement)(pair.Right.HasValue ? pair.Left with
        { Limit = pair.Right.Value, Span = Cover(pair.Left.Span, pair.Right.Value.Span) } : pair.Left));
    }
    PegParser<SqlStatement> Insert()
    {
        var columns = OptionalWhen(Peg.Literal("("), S("(").After(_lex.Identifier.SeparatedBy(S(","), 1, 64)).Before(S(")")));
        var row = S("(").Then(_lex.Scalar.SeparatedBy(S(","), 1, 64)).Then(S(")")).Select(pair =>
            new SqlValuesRow(pair.Left.Right.ToImmutableArray(), Cover(pair.Left.Left.Span, pair.Right.Span)));
        return K("INSERT").Before(K("INTO")).Then(_lex.Identifier).Then(columns).Before(K("VALUES"))
            .Then(row.SeparatedBy(S(","), 1, 64)).Select(pair => (SqlStatement)new SqlInsertStatement(pair.Left.Left.Right,
                pair.Left.Right.HasValue ? pair.Left.Right.Value.ToImmutableArray() : [], pair.Right.ToImmutableArray(),
                Cover(pair.Left.Left.Left.Span, pair.Right[^1].Span)));
    }
    PegParser<SqlStatement> Update(PegParser<PegOption<SqlWhereClause>> where)
    {
        var assignment = _lex.Identifier.Before(S("=")).Then(_lex.Scalar).Select(pair =>
            new SqlAssignment(pair.Left, pair.Right, Cover(pair.Left.Span, pair.Right.Span)));
        var body = K("UPDATE").Then(_lex.Identifier).Before(K("SET")).Then(assignment.SeparatedBy(S(","), 1, 64))
            .Select(pair => new SqlUpdateStatement(pair.Left.Right, pair.Right.ToImmutableArray(), null, Cover(pair.Left.Left.Span, pair.Right[^1].Span)));
        return body.Then(where).Select(pair => (SqlStatement)(pair.Right.HasValue ? pair.Left with
        { Where = pair.Right.Value, Span = Cover(pair.Left.Span, pair.Right.Value.Span) } : pair.Left));
    }
    PegParser<SqlStatement> Delete(PegParser<PegOption<SqlWhereClause>> where)
    {
        var body = K("DELETE").Before(K("FROM")).Then(_lex.Identifier).Select(pair =>
            new SqlDeleteStatement(pair.Right, null, Cover(pair.Left.Span, pair.Right.Span)));
        return body.Then(where).Select(pair => (SqlStatement)(pair.Right.HasValue ? pair.Left with
        { Where = pair.Right.Value, Span = Cover(pair.Left.Span, pair.Right.Value.Span) } : pair.Left));
    }
    PegParser<SqlStatement> Create()
    {
        var condition = OptionalWhen(W("IF"), K("IF").Before(K("NOT")).Before(K("EXISTS")));
        var type = Peg.Choice(new[] { "BIGINT", "INT64", "INTEGER", "TEXT", "DATETIME", "DATETIMEZ", "DURATION" }.Select(K).ToArray());
        var nullable = OptionalWhen(Peg.Choice(W("NULL"), W("NOT")), Peg.Choice(K("NULL").Select(token => (Kind: SqlNullability.Null, token.Span)),
            K("NOT").Then(K("NULL")).Select(pair => (Kind: SqlNullability.NotNull, Span: Cover(pair.Left.Span, pair.Right.Span)))));
        var column = _lex.Identifier.Then(type).Then(nullable).Select(pair => new SqlColumnDefinition(pair.Left.Left,
            pair.Left.Right.Text.ToUpperInvariant() switch { "TEXT" => SqlDataType.Text, "DATETIME" => SqlDataType.DateTime,
                "DATETIMEZ" => SqlDataType.DateTimeZ, "DURATION" => SqlDataType.Duration, _ => SqlDataType.Int64 },
            pair.Right.HasValue ? pair.Right.Value.Kind : SqlNullability.Unspecified,
            Cover(pair.Left.Left.Span, pair.Right.HasValue ? pair.Right.Value.Span : pair.Left.Right.Span)));
        return K("CREATE").Before(K("TABLE")).Then(condition).Then(_lex.Identifier).Before(S("("))
            .Then(column.SeparatedBy(S(","), 1, 64)).Then(S(")")).Select(pair => (SqlStatement)new SqlCreateTableStatement(
                pair.Left.Left.Right, pair.Left.Left.Left.Right.HasValue, pair.Left.Right.ToImmutableArray(), Cover(pair.Left.Left.Left.Left.Span, pair.Right.Span)));
    }
    PegParser<SqlStatement> Drop() => K("DROP").Before(K("TABLE")).Then(OptionalWhen(W("IF"), K("IF").Before(K("EXISTS"))))
        .Then(_lex.Identifier).Select(pair => (SqlStatement)new SqlDropTableStatement(pair.Right, pair.Left.Right.HasValue, Cover(pair.Left.Left.Span, pair.Right.Span)));
}
