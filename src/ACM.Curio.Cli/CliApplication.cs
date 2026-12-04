using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ACM.Curio.Cli.Documentation;

using ACM.Curio.Types;

namespace ACM.Curio.Cli;

public static class CliApplication
{
    const string Help = """
        Curio low-level database CLI

        Usage: mise cli <directory> <command> [arguments]
               mise cli docs --serve [--port 7070]
               mise cli sql parse "<one SQL statement>"

          docs --serve                      Serve docs and SQL parse/demo-explain playground on localhost
          sql parse "<statement>"           Inspect SQL AST; never open/modify a database

          sql execute "<SELECT>" [--explain] Execute SELECT, including inner/left joins (requires directory)
              [--param name typed-value]... Bind bare parameter names (e.g. --param id int64:1)
              [--buffer-rows n] [--buffer-bytes n]  Per-buffer budgets; require SQL JOIN or ORDER BY

          sql insert "<INSERT VALUES>" [--param name typed-value]... [--explain]
                                            Explicit non-transactional writes; explain never inserts

          sql update "<UPDATE>" [--param name typed-value]... [--all] [--explain]
              [--buffer-rows n] [--buffer-bytes n]  Capture budget; no WHERE requires --all to write

          sql delete "<DELETE>" [--param name typed-value]... [--all] [--explain]
              [--buffer-rows n] [--buffer-bytes n]  ID capture budget; no WHERE requires --all to delete

          sql create "<CREATE TABLE>" [--explain]
                                            Explicit non-transactional DDL; omitted nullability is NULL

          sql drop "<DROP TABLE>" [--explain]
                                            Retire table/index IDs; delete only registered owned files

          audit [--max-files n] [--max-pages n] [--max-definitions n]
                                            Read-only existing DB ownership audit; never bootstrap/repair

          check-heap <table> [--max-pages n] [--max-slots n] [--max-bytes n] [--max-issues n]
                                            Read-only bounded heap/schema validation; no index checks

          sql transaction "<write SQL>"... [--all]
                                            Bounded isolated batch; page-delta redo and checkpoint
                                            macOS/Linux sync profiles; no hardware power-loss certificate

          init                              Open/create a database; show info
          info                              Show directory, page count, byte length
          page append                       Append an empty page
          page inspect <page>               Show header, free space, and slots
          page dump <page>                  Hex dump all 4096 page bytes
          slot insert <page> --text <text>  Insert UTF-8 bytes (including empty text)
          slot insert <page> --hex <hex>    Insert bytes from contiguous hex pairs
          slot read <page> <slot>           Show record bytes as hex and UTF-8, if valid
          slot update <page> <slot> --text <text>
          slot update <page> <slot> --hex <hex>
          slot delete <page> <slot>         Delete a record; preserve its slot ID
          record insert <page> [values...]   Encode and insert a typed record
          record read <page> <slot>          Decode a typed record
          record update <page> <slot> [values...]
          record delete <page> <slot>        Delete a typed record's slot
          catalog                           Show persisted table definitions
          table list                        List tables
          table create <name> <column:type[?]>...
          table describe <name>             Show schema and table ID
          table insert <name> [values...]    Insert a schema-validated row
          table scan <name>                 Scan live rows across table pages
          table read <name> <page> <slot>
          table update <name> <page> <slot> [values...]
          table delete <name> <page> <slot>
          table inspect <name> <page>        Inspect a table's page layout
          cache stats                       New connection's cache counters
          cache demo <page> <reads>          Repeated primary reads; show hits/misses
          index list
          index create <name> <table> <column>
          index inspect <name>
          index find <name> <typed-value>
          index range <name> <lower|*> <upper|*>  Inclusive bounds; quote '*'
          index rebuild <table>             Repair/rebuild every index on that table
          query <table> [--where column op value] [--select source[:alias],...]
              [--literal alias value] [--limit n] [--explain]
              [--index name [--lower value|*] [--upper value|*]]
              [--join inner|left table left-column right-column]
              [--order-by column[:asc|desc[:first|last]],...]
              [--buffer-rows n] [--buffer-bytes n]

        Query operators: eq/ne/lt/le/gt/ge/is-null/is-not-null. Repeat --where for AND.
        Comparisons with null are unknown (filtered out); use is-null explicitly.
        Index ranges omit null keys; quote '*' for unbounded endpoints.
        Joins qualify columns as left.name/right.name. Select before sorting by aliases.
        Sort defaults: asc, nulls last, stable ties. Buffers: 10000 rows / 16777216 bytes.
        Query pipeline: scan -> join -> filters -> projection -> sort -> limit.
        SQL pipeline: scans -> inner/left joins -> filters -> sort -> projection -> limit.
        SQL joins: distinct source aliases, unambiguous bare input columns, left-to-right ON scope.
        SQL ORDER BY: bare output names win over inputs; qualified names use inputs.
        SQL LIMIT: unsigned literal/non-null int64 parameter in 0..2147483647. See SQL-SELECT.md.

        Typed values: null, int64:<signed decimal>, text:<text>, datetime:<ISO local>,
                      datetimez:<ISO with Z/offset>, duration:<[-][d.]hh:mm:ss[.fffffff]>.
        Example: mise cli ./data/demo record insert 0 null int64:42 'text:hello world'
        No values means an empty row. int64 output uses decimal strings for precision.

        Page and slot IDs are zero-based decimal integers.
        Database commands except audit/check-heap open/create the directory and primary file, then close it.
        sql parse never opens a database. Docs Explain uses only an isolated temporary demo catalog.
        Successful mutations write and flush before returning. Standalone INSERT/UPDATE/DELETE/CREATE TABLE/DROP TABLE are non-transactional (sql transaction is explicit):
        inspect completed/uncertain effects before retrying; no rollback. No concurrent connections.
        Output is JSON except help and page dump. Errors go to stderr.
        Exit codes: 0 success, 1 storage/operation error (or audit findings/incomplete), 2 invalid command/input.
        Use 'mise cli help' for this message (--help also works when running directly).
        """;

    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static int Run(string[] args, TextWriter output, TextWriter error) =>
        RunAsync(args, output, error).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h" or "help"))
        {
            output.WriteLine(Help);
            return 0;
        }

        if (args[0] == "sql")
            return SqlCommands.Run(args[1..], output, error, cancellationToken);

        if (args[0] == "docs")
            return await RunDocsAsync(args[1..], output, error, cancellationToken);

        if (args.Length > 1 && args[1] == "check-heap")
            return HeapIntegrityCommands.Run(args, output, error);

        if (args.Length > 1 && args[1] == "audit")
            return OwnershipAuditCommands.Run(args, output, error);

        Request request;
        try
        {
            // Parse everything, including payload bytes, before any filesystem changes.
            request = Parse(args);
        }
        catch (UsageException ex)
        {
            error.WriteLine($"Error: {ex.Message}");
            error.WriteLine("Run 'mise cli help' for usage.");
            return 2;
        }

        try
        {
            var connectionString = new DbConnectionStringBuilder { ["Data Source"] = request.Directory }.ConnectionString;
            using var connection = CurioConnection.Open(connectionString);
            try
            {
                Execute(connection, request, output);
                return 0;
            }
            catch (CurioTransactionException ex)
            {
                Json(error, new { error = new { kind = "transactionFailure", ex.Message, ex.Phase, ex.FailedBarrier, ex.CleanupBarrier, ex.CommitDecisionRecorded,
                    recoveryRequired = ex.RecoveryRequired || connection.RecoveryRequired,
                    rollbackPerformed = !ex.CommitDecisionRecorded && !ex.RecoveryRequired,
                    cause = ex.InnerException?.Message, cleanupFailure = ex.CleanupFailure?.Message } });
                return 1;
            }
            catch (SqlTransactionFailure ex)
            {
                Json(error, new { error = new { kind = "transactionFailure", ex.Message, ex.Phase, ex.PrimaryCause, ex.FailedBarrier, ex.CleanupBarrier, ex.CommitDecisionRecorded,
                    rollbackPerformed = !ex.CommitDecisionRecorded && !ex.RecoveryRequired, ex.RecoveryRequired,
                    cleanupFailure = ex.CleanupFailure?.Message } });
                return 1;
            }
            catch (ACM.Curio.Sql.Execution.SqlDropTableException ex)
            {
                SqlDropTableCommands.ReportFailure(error, ex);
                return 1;
            }
            catch (ACM.Curio.Sql.Execution.SqlCreateTableException ex)
            {
                SqlCreateTableCommands.ReportFailure(error, ex);
                return 1;
            }
            catch (ACM.Curio.Sql.Execution.SqlDeleteException ex)
            {
                SqlDeleteCommands.ReportFailure(error, ex);
                return 1;
            }
            catch (ACM.Curio.Sql.Execution.SqlUpdateException ex)
            {
                SqlUpdateCommands.ReportFailure(error, ex);
                return 1;
            }
            catch (ACM.Curio.Sql.Execution.SqlInsertException ex)
            {
                // Report acknowledged/uncertain effects before disposal, which may itself retry
                // dirty writeback or fail. A cleanup error must not hide the primary effects report.
                SqlInsertCommands.ReportFailure(error, ex);
                return 1;
            }
        }
        catch (Exception ex) when (ex is CurioException or ACM.Curio.Sql.Execution.SqlBindingException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    static async Task<int> RunDocsAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        const string usage = "Usage: curio docs --serve [--port 7070] (or: mise cli docs --serve)";
        if (args.Length == 0 || (args.Length == 1 && args[0] is "--help" or "-h"))
        {
            output.WriteLine(usage);
            return 0;
        }
        var port = DocsServer.DefaultPort;
        if (args[0] != "--serve" ||
            (args.Length != 1 && (args.Length != 3 || args[1] != "--port" ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)))
        {
            error.WriteLine("Error: expected docs --serve with an optional --port from 1 to 65535.");
            error.WriteLine(usage);
            return 2;
        }
        try
        {
            await DocsServer.RunAsync(port, output, cancellationToken);
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error.WriteLine($"Error: unable to serve documentation: {ex.Message}");
            return 1;
        }
    }

    static Request Parse(string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[0]))
            throw new UsageException("A database directory and command are required.");
        var directory = args[0];
        if (args[1] is "table" or "catalog" or "index" or "cache" or "query" or "sql")
        {
            try
            {
                var action = args[1] switch
                {
                    "index" => IndexCommands.Parse(args, TypedData),
                    "cache" => CacheCommands.Parse(args),
                    "query" => QueryCommands.Parse(args, TypedData),
                    "sql" => args.Length > 2 && args[2] == "transaction" ? SqlTransactionCommands.Parse(args) :
                        args.Length > 2 && args[2] == "insert" ? SqlInsertCommands.Parse(args, TypedData) :
                        args.Length > 2 && args[2] == "update" ? SqlUpdateCommands.Parse(args, TypedData) :
                        args.Length > 2 && args[2] == "delete" ? SqlDeleteCommands.Parse(args, TypedData) :
                        args.Length > 2 && args[2] == "create" ? SqlCreateTableCommands.Parse(args) :
                        args.Length > 2 && args[2] == "drop" ? SqlDropTableCommands.Parse(args) : SqlSelectCommands.Parse(args, TypedData),
                    _ => TableCommands.Parse(args, TypedData),
                };
                return new Request(directory, args[1], DatabaseAction: action);
            }
            catch (CurioException ex) { throw new UsageException(ex.Message); }
        }
        if (args[1] is "init" or "info" && args.Length == 2)
            return new Request(directory, "info");
        if (args[1] == "page" && args.Length >= 3)
        {
            if (args[2] == "append" && args.Length == 3) return new Request(directory, "append");
            if (args[2] is "inspect" or "dump" && args.Length == 4)
                return new Request(directory, args[2], Page(args[3]));
        }
        if (args[1] == "record" && args.Length >= 4)
        {
            var page = Page(args[3]);
            if (args[2] == "insert")
                return new Request(directory, "record-insert", page, Data: TypedData(args[4..]));
            if (args[2] is "read" or "delete" && args.Length == 5)
                return new Request(directory, args[2] == "read" ? "record-read" : "delete", page, Slot(args[4]));
            if (args[2] == "update" && args.Length >= 5)
                return new Request(directory, "record-update", page, Slot(args[4]), TypedData(args[5..]));
        }
        if (args[1] == "slot" && args.Length >= 4)
        {
            var page = Page(args[3]);
            if (args[2] == "insert" && args.Length == 6)
                return new Request(directory, "insert", page, Data: Data(args[4], args[5]));
            if (args[2] is "read" or "delete" && args.Length == 5)
                return new Request(directory, args[2], page, Slot(args[4]));
            if (args[2] == "update" && args.Length == 7)
                return new Request(directory, "update", page, Slot(args[4]), Data(args[5], args[6]));
        }
        throw new UsageException("Unknown command or incorrect arguments.");
    }

    static uint Page(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var page)
        ? page : throw new UsageException("Page ID must be a zero-based unsigned 32-bit decimal integer.");

    static ushort Slot(string value) => ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var slot)
        ? slot : throw new UsageException("Slot ID must be a zero-based unsigned 16-bit decimal integer.");

    static byte[] Data(string option, string value)
    {
        try
        {
            return option switch
            {
                "--text" => Utf8.GetBytes(value),
                "--hex" => Convert.FromHexString(value),
                _ => throw new UsageException("Choose exactly one of --text or --hex for record bytes."),
            };
        }
        catch (FormatException)
        {
            throw new UsageException("Hex data must contain an even number of hexadecimal digits, without spaces or a prefix.");
        }
        catch (EncoderFallbackException)
        {
            throw new UsageException("Text must be valid Unicode.");
        }
    }

    static byte[] TypedData(string[] tokens)
    {
        var values = new CurioValue[tokens.Length];
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            values[index] = token switch
            {
                "null" => CurioValue.Null,
                _ when token.StartsWith("text:", StringComparison.Ordinal) => new CurioValue.Text(token[5..]),
                _ when token.StartsWith("int64:", StringComparison.Ordinal) &&
                    long.TryParse(token[6..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer) =>
                    new CurioValue.Int64(integer),
                _ when token.StartsWith("datetime:", StringComparison.Ordinal) || token.StartsWith("datetimez:", StringComparison.Ordinal) || token.StartsWith("duration:", StringComparison.Ordinal) => Temporal(token),
                _ => throw new UsageException("Typed values use null or type:value (int64/text/datetime/datetimez/duration). See TYPES.md."),
            };
        }
        try { return CurioRecordCodec.Encode(new CurioRecord(values)); }
        catch (CurioException ex) { throw new UsageException(ex.Message); }
    }

    static CurioValue Temporal(string token)
    {
        var separator = token.IndexOf(':');
        try { return CurioTemporal.Parse(token[..separator], token[(separator + 1)..]); }
        catch (CurioException ex) { throw new UsageException(ex.Message); }
    }

    static void Execute(CurioConnection connection, Request request, TextWriter output)
    {
        if (request.DatabaseAction is not null)
        {
            request.DatabaseAction(connection, output);
            return;
        }
        if (request.Command == "info")
        {
            Json(output, new { directory = connection.DirectoryPath, pageCount = connection.PageCount, byteLength = connection.Length });
            return;
        }
        if (request.Command == "append")
        {
            var appended = connection.Append();
            connection.Flush();
            Inspect(output, appended);
            return;
        }

        var page = connection.Read(request.Page);
        switch (request.Command)
        {
            case "inspect":
                Inspect(output, page);
                break;
            case "dump":
                for (var offset = 0; offset < CurioPage.PageSize; offset += 16)
                    output.WriteLine($"{offset:x4}: {Convert.ToHexStringLower(page.Mem.Span.Slice(offset, 16))}");
                break;
            case "read":
                Record(output, request.Page, request.Slot, page.ReadSlot(request.Slot));
                break;
            case "record-read":
                TypedRecord(output, request.Page, request.Slot, page.ReadSlot(request.Slot));
                break;
            case "insert":
            case "record-insert":
                var slot = page.WriteSlot(request.Data!);
                connection.Write(page);
                connection.Flush();
                if (request.Command == "record-insert") TypedRecord(output, request.Page, slot.Index, page.ReadSlot(slot.Index));
                else Record(output, request.Page, slot.Index, page.ReadSlot(slot.Index));
                break;
            case "update":
            case "record-update":
                page.UpdateSlot(request.Slot, request.Data!);
                connection.Write(page);
                connection.Flush();
                if (request.Command == "record-update") TypedRecord(output, request.Page, request.Slot, page.ReadSlot(request.Slot));
                else Record(output, request.Page, request.Slot, page.ReadSlot(request.Slot));
                break;
            case "delete":
                page.DeleteSlot(request.Slot);
                connection.Write(page);
                connection.Flush();
                Json(output, new { page = request.Page, slot = request.Slot, deleted = true });
                break;
        }
    }

    internal static void Inspect(TextWriter output, CurioPage page)
    {
        var metadata = page.SlotMeta;
        Json(output, new
        {
            page = (uint)page.PageNumber,
            byteOffset = (long)(uint)page.PageNumber * CurioPage.PageSize,
            pageSize = CurioPage.PageSize,
            formatVersion = (ushort)page.Header.FormatVersion,
            pageKind = (byte)page.Header.PageKind,
            slotCount = metadata.SlotCount,
            freeSpaceStart = metadata.FreeSpaceStart,
            freeSpaceEnd = metadata.FreeSpaceEnd,
            freeBytes = metadata.FreeSpace,
            slots = metadata.Entries.Select(entry => new
            {
                slot = entry.Index,
                deleted = entry.IsDeleted,
                offset = entry.RecordStartOffset,
                length = entry.RecordLength,
            }),
        });
    }

    static void Record(TextWriter output, uint page, ushort slot, ReadOnlyMemory<byte> data)
    {
        string? text;
        try { text = Utf8.GetString(data.Span); }
        catch (DecoderFallbackException) { text = null; }
        Json(output, new { page, slot, length = data.Length, hex = Convert.ToHexStringLower(data.Span), text });
    }

    static void TypedRecord(TextWriter output, uint page, ushort slot, ReadOnlyMemory<byte> encoded)
    {
        var record = CurioRecordCodec.Decode(encoded.Span);
        var values = FormatValues(record);
        Json(output, new { page, slot, recordVersion = CurioRecordCodec.Version, length = encoded.Length,
            hex = Convert.ToHexStringLower(encoded.Span), values });
    }

    internal static object[] FormatValues(CurioRecord record) => record.Values.Select<CurioValue, object>(value => value switch
        {
            CurioValue.NullValue => new { type = "null", value = (string?)null },
            CurioValue.Int64 integer => new { type = "int64", value = (string?)integer.Value.ToString(CultureInfo.InvariantCulture) },
            CurioValue.Text text => new { type = "text", value = (string?)text.Value },
            CurioValue.DateTimeValue local => new { type = "datetime", value = (string?)local.Value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", CultureInfo.InvariantCulture) },
            CurioValue.DateTimeZ zoned => new { type = "datetimez", value = (string?)zoned.Value.ToString("o", CultureInfo.InvariantCulture) },
            CurioValue.Duration duration => new { type = "duration", value = (string?)duration.Value.ToString("c", CultureInfo.InvariantCulture) },
            _ => throw new CurioException("Unsupported record value type."),
        }).ToArray();

    internal static void Json(TextWriter output, object value) => output.WriteLine(JsonSerializer.Serialize(value, JsonOptions));
    sealed record Request(string Directory, string Command, uint Page = 0, ushort Slot = 0, byte[]? Data = null,
        Action<CurioConnection, TextWriter>? DatabaseAction = null);
}
