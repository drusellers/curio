using System.Data.Common;
using ACM.Curio;
using ACM.Curio.Types;

// Test-only process host. No production CLI/environment switch enables these internal cut-points.
if (args.Length < 3) return 2;
var directory = args[0]; var point = args[1]; var mode = args[2];
var nth = args.Length > 3 ? int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 1;
var targetFilter = args.Length > 4 ? args[4] : null;
void Observe(string current, string? target)
{
    if (current == point && (targetFilter is null || target == targetFilter) && --nth == 0) Environment.Exit(91); // No managed finally/Dispose: model process death.
}
var connectionString = new DbConnectionStringBuilder { ["Data Source"] = directory }.ConnectionString;
if (mode == "seed")
{
    using var seeded = CurioConnection.Open(connectionString, 1);
    var seedItems = seeded.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("id", CurioColumnType.Int64)));
    seedItems.Insert(new CurioRecord(new CurioValue.Int64(1))); seeded.Indexes.Create("ids", seedItems.Definition.Id, "id");
    seeded.Catalog.CreateTable(new CurioTableSchema("old", new CurioColumn("id", CurioColumnType.Int64)));
    Console.WriteLine(CurioDurability.SynchronizationProfile); return 0;
}
if (mode == "verify")
{
    using var verified = CurioConnection.Open(connectionString, 1);
    if (((CurioValue.Int64)verified.OpenTable("items").Scan().Single().Record.Values[0]).Value != 7 ||
        verified.Indexes.Open("ids").Find(new CurioValue.Int64(7)).Count != 1 || verified.AuditOwnership().HasFindings)
        return 3;
    Console.WriteLine(CurioDurability.SynchronizationProfile); return 0;
}
if (mode == "recover")
{
    CurioTransactionDiagnostics.Observer = Observe;
    using var recovered = CurioConnection.Open(connectionString, 1);
    return 0;
}
using var connection = CurioConnection.Open(connectionString, 1);
CurioTransactionDiagnostics.Observer = Observe;
using var transaction = connection.BeginTransaction();
var items = transaction.Connection.OpenTable("items"); var id = items.Scan().Single().Id;
items.Update(id, new CurioRecord(new CurioValue.Int64(7)));
transaction.Connection.Catalog.DropTable("old");
var fresh = transaction.Connection.Catalog.CreateTable(new CurioTableSchema("fresh", new CurioColumn("id", CurioColumnType.Int64)));
fresh.Insert(new CurioRecord(new CurioValue.Int64(99)));
transaction.Commit();
return 0;
