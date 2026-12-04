using System.Globalization;

using ACM.Curio.Types;

namespace ACM.Curio.Cli;

internal static class TableCommands
{
    internal static Action<CurioConnection, TextWriter> Parse(string[] args, Func<string[], byte[]> encode)
    {
        if (args[1] == "catalog" && args.Length == 2)
            return (connection, output) => CliApplication.Json(output, new
            {
                catalogVersion = connection.Catalog.StoredFormatVersion,
                tables = connection.Catalog.ListTables().Select(Definition),
            });
        if (args[1] != "table" || args.Length < 3) throw new UsageException("Invalid catalog/table command.");
        var command = args[2];
        if (command == "list" && args.Length == 3)
            return (connection, output) => CliApplication.Json(output, connection.Catalog.ListTables().Select(Definition));
        if (args.Length < 4) throw new UsageException("A table name is required.");
        var name = args[3];
        CurioTableSchema.ValidateName(name);
        if (command == "create" && args.Length >= 5)
        {
            var schema = new CurioTableSchema(name, args[4..].Select(Column).ToArray());
            return (connection, output) => CliApplication.Json(output, Definition(connection.Catalog.CreateTable(schema).Definition));
        }
        if (command == "describe" && args.Length == 4)
            return (connection, output) => CliApplication.Json(output, Definition(connection.OpenTable(name).Definition));
        if (command == "scan" && args.Length == 4)
            return (connection, output) => CliApplication.Json(output, connection.OpenTable(name).Scan().Select(Row));
        if (command == "insert")
        {
            var record = CurioRecordCodec.Decode(encode(args[4..]));
            return (connection, output) =>
            {
                var id = connection.OpenTable(name).Insert(record);
                CliApplication.Json(output, Row(new CurioTableRow(id, record)));
            };
        }
        if (command == "inspect" && args.Length == 5)
        {
            var page = Page(args[4]);
            return (connection, output) => CliApplication.Inspect(output, connection.OpenTable(name).ReadPage(page));
        }
        if (command is "read" or "delete" && args.Length == 6)
        {
            var page = Page(args[4]);
            var slot = Slot(args[5]);
            return (connection, output) =>
            {
                var table = connection.OpenTable(name);
                var id = new CurioRecordId(table.Definition.Id, page, slot);
                if (command == "read") CliApplication.Json(output, Row(new CurioTableRow(id, table.Read(id))));
                else
                {
                    table.Delete(id);
                    CliApplication.Json(output, new { tableId = id.TableId, page, slot, deleted = true });
                }
            };
        }
        if (command == "update" && args.Length >= 6)
        {
            var page = Page(args[4]);
            var slot = Slot(args[5]);
            var record = CurioRecordCodec.Decode(encode(args[6..]));
            return (connection, output) =>
            {
                var table = connection.OpenTable(name);
                var id = new CurioRecordId(table.Definition.Id, page, slot);
                table.Update(id, record);
                CliApplication.Json(output, Row(new CurioTableRow(id, record)));
            };
        }
        throw new UsageException("Unknown table command or incorrect arguments.");
    }

    static CurioColumn Column(string token)
    {
        var parts = token.Split(':');
        if (parts.Length != 2) throw new UsageException("Columns use name:int64 or name:text; append ? for nullable.");
        var nullable = parts[1].EndsWith('?');
        var type = (nullable ? parts[1][..^1] : parts[1]) switch
        {
            "int64" => CurioColumnType.Int64,
            "text" => CurioColumnType.Text,
            "datetime" => CurioColumnType.DateTime,
            "datetimez" => CurioColumnType.DateTimeZ,
            "duration" => CurioColumnType.Duration,
            _ => throw new UsageException("Unsupported declared column type."),
        };
        return new CurioColumn(parts[0], type, nullable);
    }

    static uint Page(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
        ? result : throw new UsageException("Invalid page ID.");
    static ushort Slot(string value) => ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
        ? result : throw new UsageException("Invalid slot ID.");

    static object Definition(CurioTableDefinition definition) => new
    {
        tableId = definition.Id,
        name = definition.Schema.Name,
        columns = definition.Schema.Columns.Select(column => new
        {
            name = column.Name,
            type = column.Type.ToString().ToLowerInvariant(),
            nullable = column.IsNullable,
        }),
    };

    internal static object Row(CurioTableRow row) => new
    {
        tableId = row.Id.TableId, page = row.Id.Page, slot = row.Id.Slot,
        values = CliApplication.FormatValues(row.Record),
    };
}

internal sealed class UsageException(string message) : Exception(message);
