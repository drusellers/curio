using System.Text.Json;
using System.Text.Json.Serialization;
using ACM.Curio.Parsing;

namespace ACM.Curio.Sql.Tests;

[TestFixture]
public class SqlGrammarTests
{
    static SqlStatement Parse(string text)
    {
        var result = SqlParser.Parse(text);
        Assert.That(result.Success, Is.True, result.Error?.ToString());
        return result.Value;
    }
    [TestCase("SELECT * FROM people", typeof(SqlSelectStatement))]
    [TestCase("select id, name as label from people p;", typeof(SqlSelectStatement))]
    [TestCase("SELECT p.*, NULL, 'Dru''s 👋', -9223372036854775808, +1, @id FROM people AS p", typeof(SqlSelectStatement))]
    [TestCase("SELECT id FROM t WHERE id=1 AND name!='x' OR NOT id IS NULL", typeof(SqlSelectStatement))]
    [TestCase("SELECT id FROM t WHERE NOT NOT (id <= @n OR TRUE) AND FALSE", typeof(SqlSelectStatement))]
    [TestCase("SELECT p.id FROM p JOIN q ON p.id=q.id INNER JOIN r ON q.id=r.id LEFT OUTER JOIN s ON r.id=s.id", typeof(SqlSelectStatement))]
    [TestCase("SELECT id FROM t ORDER BY id DESC NULLS FIRST, t.name ASC NULLS LAST LIMIT 0005;", typeof(SqlSelectStatement))]
    [TestCase("SELECT id FROM t LIMIT @limit", typeof(SqlSelectStatement))]
    [TestCase("SELECT id FROM t WHERE NULL = NULL", typeof(SqlSelectStatement))]
    [TestCase("SELECT id FROM t WHERE id<>1 AND id>=0 AND id>0 AND id<5", typeof(SqlSelectStatement))]
    [TestCase("/* lead */ SELECT/*a*/id-- line\r\nFROM t /* trailing */; -- end", typeof(SqlSelectStatement))]
    [TestCase("INSERT INTO t VALUES (1,'x',NULL,@p)", typeof(SqlInsertStatement))]
    [TestCase("INSERT INTO t (id, name) VALUES (1,'x'),(2,'y');", typeof(SqlInsertStatement))]
    [TestCase("UPDATE t SET name='new', value=@value WHERE id=1", typeof(SqlUpdateStatement))]
    [TestCase("UPDATE t SET id=-1", typeof(SqlUpdateStatement))]
    [TestCase("DELETE FROM t WHERE id IS NOT NULL", typeof(SqlDeleteStatement))]
    [TestCase("DELETE FROM t;", typeof(SqlDeleteStatement))]
    [TestCase("CREATE TABLE t (id BIGINT NOT NULL, name TEXT NULL)", typeof(SqlCreateTableStatement))]
    [TestCase("CREATE TABLE IF NOT EXISTS t (id INTEGER, n INT64, local DATETIME, instant DATETIMEZ, elapsed DURATION);", typeof(SqlCreateTableStatement))]
    [TestCase("DROP TABLE t", typeof(SqlDropTableStatement))]
    [TestCase("DROP TABLE IF EXISTS t;", typeof(SqlDropTableStatement))]
    public void BasicStatementCorpusIsAccepted(string text, Type type) => Assert.That(Parse(text).GetType(), Is.EqualTo(type));

    [TestCase("")]
    [TestCase("SELECT")]
    [TestCase("SELECT 1")]
    [TestCase("SELECT FROM t")]
    [TestCase("SELECT id, FROM t")]
    [TestCase("SELECT id, name, FROM t")]
    [TestCase("SELECT id AS FROM t")]
    [TestCase("SELECT * AS x FROM t")]
    [TestCase("SELECT t.* AS x FROM t")]
    [TestCase("SELECT a.b.c FROM t")]
    [TestCase("SELECT DISTINCT id FROM t")]
    [TestCase("SELECT count(*) FROM t")]
    [TestCase("SELECT id+1 FROM t")]
    [TestCase("SELECT TRUE FROM t")]
    [TestCase("SELECT 123abc FROM t")]
    [TestCase("SELECT id FROM t WHERE")]
    [TestCase("SELECT id FROM t WHERE id=")]
    [TestCase("SELECT id FROM t WHERE id=1 AND")]
    [TestCase("SELECT id FROM t WHERE id=1 OR")]
    [TestCase("SELECT id FROM t WHERE (id=1")]
    [TestCase("SELECT id FROM t WHERE id IS NOT")]
    [TestCase("SELECT id FROM t WHERE id=1=2")]
    [TestCase("SELECT id FROM t WHERE id IN (1)")]
    [TestCase("SELECT id FROM t JOIN")]
    [TestCase("SELECT id FROM t LEFT q ON t.id=q.id")]
    [TestCase("SELECT id FROM t JOIN q")]
    [TestCase("SELECT id FROM t RIGHT JOIN q ON t.id=q.id")]
    [TestCase("SELECT id FROM t ORDER")]
    [TestCase("SELECT id FROM t ORDER BY")]
    [TestCase("SELECT id FROM t ORDER BY id,")]
    [TestCase("SELECT id FROM t ORDER BY id NULLS")]
    [TestCase("SELECT id FROM t LIMIT")]
    [TestCase("SELECT id FROM t LIMIT -1")]
    [TestCase("SELECT id FROM t LIMIT '1'")]
    [TestCase("SELECT id FROM t LIMIT 1 OFFSET 1")]
    [TestCase("SELECT id FROM t; DELETE FROM t")]
    [TestCase("SELECT id FROM t;;")]
    [TestCase("SELECT \"id\" FROM t")]
    [TestCase("SELECT id FROM café")]
    [TestCase("SELECT 'unterminated FROM t")]
    [TestCase("SELECT id FROM t /* unterminated")]
    [TestCase("SELECT id FROM t /* nested /* x */ */")]
    [TestCase("INSERT t VALUES (1)")]
    [TestCase("INSERT INTO t VALUES ()")]
    [TestCase("INSERT INTO t () VALUES (1)")]
    [TestCase("INSERT INTO t VALUES (1,)")]
    [TestCase("INSERT INTO t VALUES (1),")]
    [TestCase("INSERT INTO t SELECT id FROM t")]
    [TestCase("UPDATE t SET")]
    [TestCase("UPDATE t SET id=")]
    [TestCase("UPDATE t SET id=1,")]
    [TestCase("UPDATE t SET id=id+1")]
    [TestCase("UPDATE t AS p SET id=1")]
    [TestCase("DELETE t")]
    [TestCase("DELETE FROM t RETURNING id")]
    [TestCase("CREATE TABLE t ()")]
    [TestCase("CREATE TABLE t (id)")]
    [TestCase("CREATE TABLE t (id CHAR(8))")]
    [TestCase("CREATE TABLE t (id VARCHAR(8))")]
    [TestCase("CREATE TABLE t (id BOOLEAN)")]
    [TestCase("CREATE TABLE t (id BIGINT PRIMARY KEY)")]
    [TestCase("CREATE TABLE t (id BIGINT,)")]
    [TestCase("CREATE TABLE IF EXISTS t (id BIGINT)")]
    [TestCase("DROP TABLE IF NOT EXISTS t")]
    [TestCase("DROP DATABASE t")]
    public void MalformedAndUnsupportedSyntaxIsRejected(string text)
    {
        var result = SqlParser.Parse(text);
        Assert.That(result.Success, Is.False, text); Assert.That(result.Error!.Expected, Is.Not.Empty);
        Assert.That(result.Error.Offset, Is.InRange(0, text.Length));
    }

    [Test]
    public void SelectAstHasAliasesJoinsParametersAndUnspecifiedSortPolicies()
    {
        var value = (SqlSelectStatement)Parse("SELECT p.id AS person, i.item FROM people p LEFT JOIN items i ON p.id=i.owner WHERE p.id>=@minimum ORDER BY person LIMIT @n");
        Assert.That(value.Items.Length, Is.EqualTo(2)); Assert.That(value.Items[0].Alias!.Text, Is.EqualTo("person"));
        Assert.That(value.From.Name.Text, Is.EqualTo("people")); Assert.That(value.From.Alias!.Text, Is.EqualTo("p"));
        Assert.That(value.Joins.Single().Kind, Is.EqualTo(SqlJoinKind.Left));
        var on = (SqlComparisonPredicate)value.Joins[0].On;
        Assert.That(((SqlColumnExpression)on.Left).Parts.Select(part => part.Text), Is.EqualTo(new[] { "p", "id" }));
        var condition = (SqlComparisonPredicate)value.Where!.Condition;
        Assert.That(condition.Operator, Is.EqualTo(SqlComparison.GreaterOrEqual));
        Assert.That(((SqlParameterExpression)condition.Right).Name.Text, Is.EqualTo("minimum"));
        Assert.That(value.OrderBy!.Terms[0].Direction, Is.Null); Assert.That(value.OrderBy.Terms[0].Nulls, Is.Null);
        Assert.That(((SqlParameterExpression)value.Limit!.Count).Name.Text, Is.EqualTo("n"));
    }

    [Test]
    public void NotAndOrPrecedenceAndLeftAssociativityAreExplicit()
    {
        var statement = (SqlSelectStatement)Parse("SELECT id FROM t WHERE NOT id=1 AND id=2 OR id=3 OR id=4");
        var outer = (SqlLogicalPredicate)statement.Where!.Condition;
        Assert.That(outer.Operator, Is.EqualTo(SqlLogicalOperator.Or));
        var inner = (SqlLogicalPredicate)outer.Left;
        Assert.That(inner.Operator, Is.EqualTo(SqlLogicalOperator.Or));
        var and = (SqlLogicalPredicate)inner.Left;
        Assert.That(and.Operator, Is.EqualTo(SqlLogicalOperator.And)); Assert.That(and.Left, Is.TypeOf<SqlNotPredicate>());
        var grouped = (SqlSelectStatement)Parse("SELECT id FROM t WHERE NOT (id=1 OR id=2)");
        Assert.That(((SqlNotPredicate)grouped.Where!.Condition).Operand, Is.TypeOf<SqlGroupedPredicate>());
    }

    [Test]
    public void DmlAndDdlAstsPreserveSyntaxWithoutDoingSemanticBinding()
    {
        var insert = (SqlInsertStatement)Parse("INSERT INTO missing (id, id) VALUES (99999999999999999999,'x'),(NULL)");
        Assert.That(insert.Columns.Select(name => name.Text), Is.EqualTo(new[] { "id", "id" }));
        Assert.That(((SqlIntegerExpression)insert.Rows[0].Values[0]).Text, Is.EqualTo("99999999999999999999"));
        Assert.That(insert.Rows[1].Values.Length, Is.EqualTo(1)); // Width/duplicate/type checks belong to the binder.
        var update = (SqlUpdateStatement)Parse("UPDATE t SET id=+0001, name=@name WHERE id=2");
        Assert.That(update.Assignments.Select(item => item.Column.Text), Is.EqualTo(new[] { "id", "name" }));
        Assert.That(((SqlIntegerExpression)update.Assignments[0].Value).Text, Is.EqualTo("+0001"));
        Assert.That(((SqlDeleteStatement)Parse("DELETE FROM t")).Where, Is.Null);
        var create = (SqlCreateTableStatement)Parse("CREATE TABLE IF NOT EXISTS t (id BIGINT NOT NULL, name TEXT NULL, elapsed DURATION)");
        Assert.That(create.IfNotExists, Is.True);
        Assert.That(create.Columns.Select(column => column.Nullability), Is.EqualTo(new[] { SqlNullability.NotNull, SqlNullability.Null, SqlNullability.Unspecified }));
        Assert.That(create.Columns[2].Type, Is.EqualTo(SqlDataType.Duration));
        Assert.That(((SqlDropTableStatement)Parse("DROP TABLE IF EXISTS missing")).IfExists, Is.True);
    }

    [Test]
    public void ExactSpansExcludeTriviaAndIncludeDelimitersAndOptionalSemicolon()
    {
        const string source = " \nSELECT /*x*/ p.id AS person, 'Dru''s 👋' FROM people AS p WHERE p.id = @n; -- tail";
        var value = (SqlSelectStatement)Parse(source);
        string Text(SqlNode node) => source.Substring(node.Span.Start, node.Span.Length);
        Assert.That(Text(value), Is.EqualTo(source[2..(source.IndexOf(';') + 1)]));
        Assert.That(Text(value.Items[0]), Is.EqualTo("p.id AS person"));
        Assert.That(Text(value.Items[0].Expression), Is.EqualTo("p.id"));
        Assert.That(Text(value.Items[0].Alias!), Is.EqualTo("person"));
        Assert.That(Text(value.Items[1].Expression), Is.EqualTo("'Dru''s 👋'"));
        Assert.That(((SqlStringExpression)value.Items[1].Expression).Value, Is.EqualTo("Dru's 👋"));
        Assert.That(Text(value.From), Is.EqualTo("people AS p"));
        Assert.That(Text(value.Where!), Is.EqualTo("WHERE p.id = @n"));
        var parameter = (SqlParameterExpression)((SqlComparisonPredicate)value.Where!.Condition).Right;
        Assert.That(Text(parameter), Is.EqualTo("@n")); Assert.That(Text(parameter.Name), Is.EqualTo("n"));
        Assert.That(value.Items[1].Span.Length, Is.EqualTo("'Dru''s 👋'".Length));
    }

    [Test]
    public void QuotedTextAndCommentsAreNotConfusedWithSyntax()
    {
        var select = (SqlSelectStatement)Parse("SELECT '/* not comment */;--still string', 'a\r\nb', '', '\\n', @select FROM t -- tail");
        Assert.That(((SqlStringExpression)select.Items[0].Expression).Value, Is.EqualTo("/* not comment */;--still string"));
        Assert.That(((SqlStringExpression)select.Items[1].Expression).Value, Is.EqualTo("a\r\nb"));
        Assert.That(((SqlStringExpression)select.Items[2].Expression).Value, Is.Empty);
        Assert.That(((SqlStringExpression)select.Items[3].Expression).Value, Is.EqualTo("\\n"));
        Assert.That(((SqlParameterExpression)select.Items[4].Expression).Name.Text, Is.EqualTo("select"));
        Assert.That(SqlParser.Parse("SELECT '\0' FROM t").Success, Is.False);
        Assert.That(SqlParser.Parse("SELECT '\ud800' FROM t").Success, Is.False);
        Assert.That(SqlParser.Parse("SELECT '\udc00' FROM t").Success, Is.False);
    }

    [TestCase("SELECT id FROM t WHERE")]
    [TestCase("SELECT id FROM t WHERE id=")]
    [TestCase("SELECT id FROM t WHERE id=1 AND")]
    [TestCase("SELECT id FROM t JOIN")]
    [TestCase("SELECT id FROM t ORDER BY id,")]
    [TestCase("SELECT id FROM t LIMIT")]
    [TestCase("INSERT INTO t VALUES (1,")]
    [TestCase("UPDATE t SET id=")]
    [TestCase("CREATE TABLE t (id BIGINT,")]
    [TestCase("SELECT id FROM t /* broken")]
    public void IntroducedClausesAndListSeparatorsReportMissingContentAtEof(string text)
    {
        var result = SqlParser.Parse(text);
        Assert.That(result.Success, Is.False); Assert.That(result.Error!.Offset, Is.EqualTo(text.Length), result.Error.ToString());
    }

    [Test]
    public void KeywordBoundariesCasingAndOrdinaryIdentifierNamesAreDistinct()
    {
        var s = (SqlSelectStatement)Parse("sElEcT selected, from_table FROM orders_table");
        Assert.That(((SqlColumnExpression)s.Items[0].Expression).Parts[0].Text, Is.EqualTo("selected"));
        Assert.That(s.From.Name.Text, Is.EqualTo("orders_table"));
        Assert.That(SqlParser.Parse("SELECTED id FROM t").Success, Is.False);
        Assert.That(SqlParser.Parse("SELECT id FROMt").Success, Is.False);
        Assert.That(SqlParser.Parse("SELECT id AS WHERE FROM t").Success, Is.False);
        Assert.That(SqlParser.Parse("SELECT " + new string('a', 64) + " FROM t").Success, Is.True);
        Assert.That(SqlParser.Parse("SELECT " + new string('a', 65) + " FROM t").Success, Is.False);
    }

    [Test]
    public void AstCanBeInspectedAsPolymorphicJsonWithoutIntegerPrecisionLoss()
    {
        SqlStatement value = Parse("INSERT INTO t VALUES (9223372036854775808, @n, NULL, 'x')");
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(value, options));
        Assert.That(json.RootElement.GetProperty("kind").GetString(), Is.EqualTo("insert"));
        var values = json.RootElement.GetProperty("Rows")[0].GetProperty("Values");
        Assert.That(values[0].GetProperty("Text").GetString(), Is.EqualTo("9223372036854775808"));
        Assert.That(values[1].GetProperty("kind").GetString(), Is.EqualTo("parameter"));
        Assert.That(values[2].GetProperty("kind").GetString(), Is.EqualTo("null"));
    }
}
