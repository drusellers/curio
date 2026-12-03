using System.Data.Common;
using ACM.Curio.Cli;
using System.Text.Json;

using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class TableTests
{
    string _directory = "";
    string ConnectionString => new DbConnectionStringBuilder { ["Data Source"] = _directory }.ConnectionString;
    string CatalogPath => Path.Combine(_directory, "catalog.dat");
    string HeapPath(uint id) => Path.Combine(_directory, $"table-{id:x8}.dat");
    static CurioTableSchema People(string name = "people") => new(name,
        new CurioColumn("id", CurioColumnType.Int64), new CurioColumn("name", CurioColumnType.Text, true));
    static CurioRecord Person(long id, string? name) => new(new CurioValue.Int64(id), name is null ? CurioValue.Null : new CurioValue.Text(name));

    [SetUp]
    public void Setup() => _directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-tables-{Guid.NewGuid():N}");
    [TearDown]
    public void TearDown() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [TestCase("")]
    [TestCase("1name")]
    [TestCase("bad name")]
    [TestCase("../escape")]
    [TestCase("café")]
    public void InvalidIdentifiersAreRejected(string name)
    {
        Assert.Throws<CurioException>(() => People(name));
        Assert.Throws<CurioException>(() => new CurioColumn(name, CurioColumnType.Text));
    }

    [Test]
    public void SchemasAreImmutableAndRejectInvalidDefinitions()
    {
        CurioColumn[] columns = [new("id", CurioColumnType.Int64)];
        var schema = new CurioTableSchema("valid_1", columns);
        columns[0] = new CurioColumn("changed", CurioColumnType.Text);
        Assert.That(schema.Columns[0].Name, Is.EqualTo("id"));
        Assert.Throws<CurioException>(() => new CurioTableSchema("empty"));
        Assert.Throws<CurioException>(() => new CurioTableSchema("duplicate", new CurioColumn("ID", CurioColumnType.Int64), new CurioColumn("id", CurioColumnType.Text)));
        Assert.Throws<CurioException>(() => new CurioColumn("name", (CurioColumnType)99));
        Assert.Throws<CurioException>(() => People(new string('a', 65)));
        Assert.Throws<ArgumentNullException>(() => new CurioTableSchema(null!, columns));
        Assert.Throws<ArgumentNullException>(() => new CurioTableSchema("test", [null!]));
    }

    [Test]
    public void SchemaValidatesCountTypesAndNullabilityWithoutCoercion()
    {
        var schema = People();
        schema.Validate(Person(long.MinValue, ""));
        schema.Validate(Person(long.MaxValue, null));
        Assert.Throws<CurioException>(() => schema.Validate(new CurioRecord()));
        Assert.Throws<CurioException>(() => schema.Validate(new CurioRecord(CurioValue.Null, CurioValue.Null)));
        Assert.Throws<CurioException>(() => schema.Validate(new CurioRecord(new CurioValue.Text("1"), new CurioValue.Text("name"))));
        Assert.Throws<CurioException>(() => schema.Validate(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Int64(2))));
        Assert.Throws<CurioException>(() => schema.Validate(Person(1, "\ud800")));
    }

    [Test]
    public void CatalogBootstrapsLazilyAndDoesNotChangePrimaryPages()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        var raw = connection.Append();
        raw.WriteSlot("raw"u8.ToArray()); connection.Write(raw); connection.Flush();
        var primaryBefore = connection.Read(0).Mem.ToArray();
        Assert.That(connection.Catalog.ListTables(), Is.Empty);
        Assert.That(File.Exists(CatalogPath), Is.False);
        var table = connection.Catalog.CreateTable(People());
        Assert.That(table.Definition.Id, Is.EqualTo(1));
        Assert.That(File.Exists(HeapPath(1)), Is.True);
        Assert.That(new FileInfo(HeapPath(1)).Length, Is.Zero);
        Assert.That(connection.Read(0).Mem.ToArray(), Is.EqualTo(primaryBefore));
        Assert.That(connection.PageCount, Is.EqualTo(1));
        using var catalog = CurioFile.Open(CatalogPath);
        var page = catalog.Read(0);
        var root = CurioRecordCodec.Decode(page.ReadSlot(0).Span);
        Assert.That(root.Values, Is.EqualTo(new CurioRecord(new CurioValue.Text("curio.catalog"), new CurioValue.Int64(1)).Values));
        var definition = CurioRecordCodec.Decode(page.ReadSlot(1).Span);
        Assert.That(definition.Values[0], Is.EqualTo(new CurioValue.Int64(1)));
        Assert.That(definition.Values[1], Is.EqualTo(new CurioValue.Text("people")));
    }

    [Test]
    public void SchemasAndRowsSurviveReopenUpdateDeleteAndASecondReopen()
    {
        CurioRecordId first, second;
        using (var connection = CurioConnection.Open(ConnectionString))
        {
            var table = connection.Catalog.CreateTable(People("People"));
            first = table.Insert(Person(1, "café 👋"));
            second = table.Insert(Person(2, null));
        }
        using (var connection = CurioConnection.Open(ConnectionString))
        {
            var table = connection.OpenTable("PEOPLE");
            Assert.That(table.Schema.Name, Is.EqualTo("People"));
            Assert.That(table.Schema.Columns[1].IsNullable, Is.True);
            Assert.That(table.Read(first).Values, Is.EqualTo(Person(1, "café 👋").Values));
            table.Update(first, Person(7, "updated"));
            table.Delete(second);
            Assert.That(table.Scan().Select(row => row.Id), Is.EqualTo(new[] { first }));
        }
        using var final = CurioConnection.Open(ConnectionString);
        var reopened = final.OpenTable("people");
        Assert.That(reopened.Read(first).Values, Is.EqualTo(Person(7, "updated").Values));
        Assert.Throws<CurioException>(() => reopened.Read(second));
        Assert.That(reopened.Insert(Person(8, "next")).Slot, Is.EqualTo(2));
    }

    [Test]
    public void TablesGrowAcrossPagesAndAreIsolatedByTableId()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        var left = connection.Catalog.CreateTable(People("left"));
        var right = connection.Catalog.CreateTable(People("right"));
        var ids = Enumerable.Range(0, 10).Select(index => left.Insert(Person(index, new string('x', 2000)))).ToArray();
        Assert.That(ids.Select(id => id.Page).Distinct().Count(), Is.GreaterThan(1));
        Assert.That(left.Scan().Select(row => row.Id), Is.EqualTo(ids));
        Assert.That(right.Scan(), Is.Empty);
        var other = right.Insert(Person(99, "other"));
        Assert.That(other.Page, Is.Zero);
        Assert.Throws<CurioException>(() => right.Read(ids[0]));
        Assert.Throws<CurioException>(() => left.Delete(other));
        left.Delete(ids[0]);
        var reusedSpace = left.Insert(Person(11, new string('y', 2000)));
        Assert.That(reusedSpace.Page, Is.EqualTo(ids[0].Page));
        Assert.That(reusedSpace.Slot, Is.GreaterThan(ids[0].Slot));
        Assert.That(right.Read(other).Values, Is.EqualTo(Person(99, "other").Values));
    }

    [Test]
    public void RejectedRowsAndGrowingUpdatesLeaveTheHeapUnchanged()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        var table = connection.Catalog.CreateTable(People());
        var id = table.Insert(Person(1, new string('x', 2000)));
        table.Insert(Person(2, new string('x', 2000)));
        var before = File.ReadAllBytes(HeapPath(1));
        Assert.Throws<CurioException>(() => table.Update(id, Person(1, new string('y', 3000))));
        Assert.Throws<CurioException>(() => table.Insert(new CurioRecord()));
        Assert.Throws<CurioException>(() => table.Insert(new CurioRecord(CurioValue.Null, CurioValue.Null)));
        Assert.Throws<CurioException>(() => table.Insert(Person(3, new string('x', 5000))));
        Assert.Throws<CurioException>(() => table.Delete(new CurioRecordId(1, 999, 0)));
        Assert.That(File.ReadAllBytes(HeapPath(1)), Is.EqualTo(before));
    }

    [Test]
    public void DuplicateAndOversizedDefinitionsDoNotChangeCatalogOrCreateHeaps()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        connection.Catalog.CreateTable(People());
        var before = File.ReadAllBytes(CatalogPath);
        Assert.Throws<CurioException>(() => connection.Catalog.CreateTable(People("PEOPLE")));
        var columns = Enumerable.Range(0, 64).Select(index => new CurioColumn("c" + index + new string('a', 60), CurioColumnType.Text)).ToArray();
        Assert.Throws<CurioException>(() => connection.Catalog.CreateTable(new CurioTableSchema("too_big", columns)));
        Assert.That(File.ReadAllBytes(CatalogPath), Is.EqualTo(before));
        Assert.That(File.Exists(HeapPath(2)), Is.False);
    }

    [Test]
    public void OrphanFileCollisionsAreNotTruncatedOrRegistered()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        connection.Catalog.CreateTable(People());
        File.WriteAllBytes(HeapPath(2), [42]);
        var catalogBefore = File.ReadAllBytes(CatalogPath);
        Assert.Throws<IOException>(() => connection.Catalog.CreateTable(People("second")));
        Assert.That(File.ReadAllBytes(HeapPath(2)), Is.EqualTo(new byte[] { 42 }));
        Assert.That(File.ReadAllBytes(CatalogPath), Is.EqualTo(catalogBefore));
        Assert.That(connection.Catalog.ListTables().Count, Is.EqualTo(1));
    }

    [Test]
    public void CatalogDefinitionsSpanPagesAndIdsRemainMonotonicAfterReopen()
    {
        using (var connection = CurioConnection.Open(ConnectionString))
            for (var index = 0; index < 90; index++) connection.Catalog.CreateTable(People("table_" + index));
        Assert.That(new FileInfo(CatalogPath).Length, Is.GreaterThan(CurioPage.PageSize));
        using var reopened = CurioConnection.Open(ConnectionString);
        Assert.That(reopened.Catalog.ListTables().Count, Is.EqualTo(90));
        Assert.That(reopened.Catalog.CreateTable(People("last")).Definition.Id, Is.EqualTo(91));
    }

    [Test]
    public void MissingCatalogAndMissingHeapAreNotSilentlyRecreated()
    {
        using (var connection = CurioConnection.Open(ConnectionString)) connection.Catalog.CreateTable(People());
        File.Delete(HeapPath(1));
        using (var connection = CurioConnection.Open(ConnectionString))
            Assert.Throws<CurioException>(() => connection.OpenTable("people"));
        Assert.That(File.Exists(HeapPath(1)), Is.False);
        File.WriteAllBytes(HeapPath(1), []);
        File.Delete(CatalogPath);
        using var reopened = CurioConnection.Open(ConnectionString);
        Assert.Throws<CurioException>(() => reopened.Catalog.ListTables());
        Assert.Throws<CurioException>(() => reopened.Catalog.CreateTable(People("new_table")));
        Assert.That(File.Exists(CatalogPath), Is.False);
    }

    [Test]
    public void EmptyCatalogIsCorruptNotAnInvitationToBootstrap()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        File.WriteAllBytes(CatalogPath, []);
        Assert.Throws<CurioException>(() => connection.Catalog.ListTables());
        Assert.Throws<CurioException>(() => connection.Catalog.CreateTable(People()));
        Assert.That(new FileInfo(CatalogPath).Length, Is.Zero);
    }

    [TestCase("root")]
    [TestCase("type")]
    [TestCase("nullable")]
    [TestCase("columns")]
    [TestCase("duplicate")]
    [TestCase("tombstone")]
    public void InvalidCatalogRecordsAreRejectedWithoutChangingFile(string corruption)
    {
        using var connection = CurioConnection.Open(ConnectionString);
        connection.Catalog.CreateTable(People());
        using (var catalog = CurioFile.Open(CatalogPath))
        {
            var page = catalog.Read(0);
            if (corruption == "root") page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("wrong"))));
            if (corruption is "type" or "nullable")
            {
                var values = CurioRecordCodec.Decode(page.ReadSlot(1).Span).Values.ToArray();
                values[corruption == "type" ? 4 : 5] = new CurioValue.Int64(99);
                page.UpdateSlot(1, CurioRecordCodec.Encode(new CurioRecord(values)));
            }
            if (corruption == "columns") page.UpdateSlot(1, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Int64(1), new CurioValue.Text("people"), new CurioValue.Int64(64))));
            if (corruption == "duplicate") page.WriteSlot(page.ReadSlot(1).ToArray());
            if (corruption == "tombstone") page.DeleteSlot(1);
            catalog.Write(page); catalog.Flush();
        }
        var before = File.ReadAllBytes(CatalogPath);
        connection.BufferPool.Clear(); // Fault injection bypassed the connection; discard clean cached copies.
        Assert.Throws<CurioException>(() => connection.Catalog.ListTables());
        Assert.That(File.ReadAllBytes(CatalogPath), Is.EqualTo(before));
    }

    [Test]
    public void PersistedRowsAreSchemaValidatedAndHandlesExpireWithConnection()
    {
        using var connection = CurioConnection.Open(ConnectionString);
        var table = connection.Catalog.CreateTable(People());
        var id = table.Insert(Person(1, "valid"));
        using (var heap = CurioFile.Open(HeapPath(1)))
        {
            var page = heap.Read(0);
            page.UpdateSlot(0, CurioRecordCodec.Encode(new CurioRecord(new CurioValue.Text("wrong shape"))));
            heap.Write(page); heap.Flush();
        }
        connection.BufferPool.Clear(); // Re-read the externally corrupted bytes, not the prior cached snapshot.
        Assert.Throws<CurioException>(() => table.Read(id));
        Assert.Throws<CurioException>(() => table.Scan());
        var before = File.ReadAllBytes(HeapPath(1));
        Assert.Throws<CurioException>(() => table.Update(id, Person(2, "no overwrite")));
        Assert.Throws<CurioException>(() => table.Delete(id));
        Assert.That(File.ReadAllBytes(HeapPath(1)), Is.EqualTo(before));
        connection.Dispose();
        Assert.Throws<ObjectDisposedException>(() => table.Scan());
        Assert.Throws<ObjectDisposedException>(() => connection.Catalog.ListTables());
    }

    (int Code, string Output, string Error) Cli(params string[] command)
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run([_directory, .. command], output, error);
        return (code, output.ToString(), error.ToString());
    }
    JsonDocument Success(params string[] command)
    {
        var result = Cli(command);
        Assert.That(result.Code, Is.Zero, result.Error);
        Assert.That(result.Error, Is.Empty);
        return JsonDocument.Parse(result.Output);
    }

    [Test]
    public void CliPersistsCatalogSchemasAndRowOperationsAcrossInvocations()
    {
        using var initial = Success("table", "list");
        Assert.That(initial.RootElement.GetArrayLength(), Is.Zero);
        using var created = Success("table", "create", "people", "id:int64", "name:text?");
        Assert.That(created.RootElement.GetProperty("tableId").GetInt32(), Is.EqualTo(1));
        using var catalog = Success("catalog");
        Assert.That(catalog.RootElement.GetProperty("tables").GetArrayLength(), Is.EqualTo(1));
        using var described = Success("table", "describe", "PEOPLE");
        Assert.That(described.RootElement.GetProperty("columns")[1].GetProperty("nullable").GetBoolean(), Is.True);
        using var inserted = Success("table", "insert", "people", "int64:9223372036854775807", "text:café 👋");
        Assert.That(inserted.RootElement.GetProperty("page").GetInt32(), Is.Zero);
        using var read = Success("table", "read", "people", "0", "0");
        Assert.That(read.RootElement.GetProperty("values")[0].GetProperty("value").GetString(), Is.EqualTo("9223372036854775807"));
        using var updated = Success("table", "update", "people", "0", "0", "int64:7", "null");
        using var scanned = Success("table", "scan", "people");
        Assert.That(scanned.RootElement.GetArrayLength(), Is.EqualTo(1));
        using var inspected = Success("table", "inspect", "people", "0");
        Assert.That(inspected.RootElement.GetProperty("slotCount").GetInt32(), Is.EqualTo(1));
        using var deleted = Success("table", "delete", "people", "0", "0");
        using var empty = Success("table", "scan", "people");
        Assert.That(empty.RootElement.GetArrayLength(), Is.Zero);
        var failure = Cli("table", "read", "people", "0", "0");
        Assert.That(failure.Code, Is.EqualTo(1));
        Assert.That(failure.Output, Is.Empty);
    }

    [Test]
    public void CliSchemaFailuresAndDuplicateTablesDoNotModifyStorage()
    {
        using var created = Success("table", "create", "people", "id:int64", "name:text?");
        using var inserted = Success("table", "insert", "people", "int64:1", "text:valid");
        var heapBefore = File.ReadAllBytes(HeapPath(1));
        var catalogBefore = File.ReadAllBytes(CatalogPath);
        foreach (var command in new[]
        {
            new[] { "table", "insert", "people", "text:1", "null" },
            new[] { "table", "insert", "people", "int64:1" },
            new[] { "table", "insert", "people", "null", "null" },
            new[] { "table", "update", "people", "0", "0", "text:wrong", "null" },
            new[] { "table", "create", "PEOPLE", "id:int64" },
        })
        {
            var result = Cli(command);
            Assert.That(result.Code, Is.EqualTo(1));
            Assert.That(result.Output, Is.Empty);
            Assert.That(File.ReadAllBytes(HeapPath(1)), Is.EqualTo(heapBefore));
            Assert.That(File.ReadAllBytes(CatalogPath), Is.EqualTo(catalogBefore));
        }
    }

    [TestCase("create people id:future_type")]
    [TestCase("create people id:int64 id:text")]
    [TestCase("create ../escape id:int64")]
    [TestCase("create people id:int64??")]
    [TestCase("read people -1 0")]
    [TestCase("read people 0 65536")]
    [TestCase("unknown")]
    public void CliSyntaxErrorsDoNotCreateDatabase(string command)
    {
        var result = Cli(["table", .. command.Split(' ')]);
        Assert.That(result.Code, Is.EqualTo(2));
        Assert.That(result.Output, Is.Empty);
        Assert.That(Directory.Exists(_directory), Is.False);
    }
}
