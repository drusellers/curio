using ACM.Curio.Parsing;
using static ACM.Curio.Sql.SqlLexicon;

namespace ACM.Curio.Sql;

internal sealed partial class SqlGrammar
{
    PegParser<SqlPredicate> Predicate()
    {
        var comparison = Peg.Choice(new[] { "<=", ">=", "<>", "!=", "=", "<", ">" }.Select(S).ToArray());
        var binary = _lex.Scalar.Then(comparison).Then(_lex.Scalar).Select(pair => (SqlPredicate)new SqlComparisonPredicate(
            pair.Left.Left, pair.Left.Right.Text switch
            {
                "=" => SqlComparison.Equal, "!=" or "<>" => SqlComparison.NotEqual, "<" => SqlComparison.Less,
                "<=" => SqlComparison.LessOrEqual, ">" => SqlComparison.Greater, _ => SqlComparison.GreaterOrEqual,
            }, pair.Right, Cover(pair.Left.Left.Span, pair.Right.Span)));
        var nullTest = _lex.Scalar.Before(K("IS")).Then(OptionalWhen(W("NOT"), K("NOT"))).Then(K("NULL"))
            .Select(pair => (SqlPredicate)new SqlNullPredicate(pair.Left.Left, pair.Left.Right.HasValue, Cover(pair.Left.Left.Span, pair.Right.Span)));
        var truth = Peg.Choice(K("TRUE"), K("FALSE")).Select(token => (SqlPredicate)new SqlTruthPredicate(
            token.Text.Equals("TRUE", StringComparison.OrdinalIgnoreCase), token.Span));
        return Peg.Rule<SqlPredicate>("SQL predicate", self =>
        {
            var group = S("(").Then(self).Then(S(")")).Select(pair => (SqlPredicate)new SqlGroupedPredicate(pair.Left.Right, Cover(pair.Left.Left.Span, pair.Right.Span)));
            var atom = Peg.Choice(group, truth, nullTest, binary);
            var unary = K("NOT").ManyWhile(W("NOT"), max: 8).Then(atom).Select(pair =>
            {
                var value = pair.Right;
                foreach (var token in pair.Left.Reverse()) value = new SqlNotPredicate(value, Cover(token.Span, value.Span));
                return value;
            });
            var and = unary.SeparatedBy(K("AND"), 1, 32).Select(values => Fold(values, SqlLogicalOperator.And));
            return and.SeparatedBy(K("OR"), 1, 32).Select(values => Fold(values, SqlLogicalOperator.Or));
        });
    }
    static SqlPredicate Fold(IReadOnlyList<SqlPredicate> values, SqlLogicalOperator operation)
    {
        var value = values[0];
        for (var index = 1; index < values.Count; index++) value = new SqlLogicalPredicate(value, operation, values[index], Cover(value.Span, values[index].Span));
        return value;
    }
}
