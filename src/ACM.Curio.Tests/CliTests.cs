using System.Text.Json;
using ACM.Curio.Cli;

namespace ACM.Curio.Tests;

[TestFixture]
public class CliTests
{
    string _directory = "";
    string PrimaryPath => Path.Combine(_directory, "primary.dat");

    [SetUp]
    public void Setup() => _directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"curio-cli-{Guid.NewGuid():N}; with spaces");

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    (int Code, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CliApplication.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    JsonDocument Success(params string[] command)
    {
        var result = Run([_directory, .. command]);
        Assert.That(result.Code, Is.Zero, result.Error);
        Assert.That(result.Error, Is.Empty);
        return JsonDocument.Parse(result.Output);
    }

    [Test]
    public void HelpRequiresNoDatabaseAndDoesNotCreateOne()
    {
        foreach (var args in new[] { Array.Empty<string>(), new[] { "--help" }, new[] { "-h" }, new[] { "help" } })
        {
            var result = Run(args);
            Assert.That(result.Code, Is.Zero);
            Assert.That(result.Output, Does.Contain("slot update"));
            Assert.That(result.Error, Is.Empty);
        }
        Assert.That(Directory.Exists(_directory), Is.False);
    }

    [Test]
    public void InitInfoAppendInspectAndDumpExposePhysicalLayout()
    {
        using var init = Success("init");
        Assert.That(init.RootElement.GetProperty("pageCount").GetUInt32(), Is.Zero);
        Assert.That(init.RootElement.GetProperty("directory").GetString(), Is.EqualTo(_directory));
        using var appended = Success("page", "append");
        Assert.That(appended.RootElement.GetProperty("page").GetUInt32(), Is.Zero);
        Assert.That(appended.RootElement.GetProperty("formatVersion").GetInt32(), Is.EqualTo(2));
        Assert.That(appended.RootElement.GetProperty("freeBytes").GetInt32(), Is.EqualTo(4076));
        using var second = Success("page", "append");
        Assert.That(second.RootElement.GetProperty("page").GetInt32(), Is.EqualTo(1));
        using var info = Success("info");
        Assert.That(info.RootElement.GetProperty("byteLength").GetInt32(), Is.EqualTo(8192));
        using var inspected = Success("page", "inspect", "1");
        Assert.That(inspected.RootElement.GetProperty("byteOffset").GetInt64(), Is.EqualTo(4096));
        var dump = Run(_directory, "page", "dump", "0");
        Assert.That(dump.Code, Is.Zero, dump.Error);
        var lines = dump.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.That(lines.Length, Is.EqualTo(256));
        Assert.That(lines[0], Does.StartWith("0000: 435552300002"));
        Assert.That(lines[^1], Does.StartWith("0ff0: "));
        var decoded = lines.SelectMany(line => Convert.FromHexString(line[6..])).ToArray();
        Assert.That(decoded, Is.EqualTo(File.ReadAllBytes(PrimaryPath)[..4096]));
    }

    [Test]
    public void SeparateInvocationsPersistTextBinaryUpdatesDeletesAndStableIds()
    {
        using var appended = Success("page", "append");
        using var inserted = Success("slot", "insert", "0", "--text", "hello café 👋 ; $(not a shell command)");
        Assert.That(inserted.RootElement.GetProperty("slot").GetInt32(), Is.Zero);
        using var read = Success("slot", "read", "0", "0");
        Assert.That(read.RootElement.GetProperty("text").GetString(), Is.EqualTo("hello café 👋 ; $(not a shell command)"));
        using var binary = Success("slot", "insert", "0", "--hex", "00FF80");
        Assert.That(binary.RootElement.GetProperty("hex").GetString(), Is.EqualTo("00ff80"));
        Assert.That(binary.RootElement.GetProperty("text").ValueKind, Is.EqualTo(JsonValueKind.Null));
        using var updated = Success("slot", "update", "0", "0", "--text", "replacement");
        Assert.That(updated.RootElement.GetProperty("text").GetString(), Is.EqualTo("replacement"));
        using var hexUpdate = Success("slot", "update", "0", "1", "--hex", "616263");
        Assert.That(hexUpdate.RootElement.GetProperty("text").GetString(), Is.EqualTo("abc"));
        using var deleted = Success("slot", "delete", "0", "0");
        Assert.That(deleted.RootElement.GetProperty("deleted").GetBoolean(), Is.True);
        var failedRead = Run(_directory, "slot", "read", "0", "0");
        Assert.That(failedRead.Code, Is.EqualTo(1));
        Assert.That(failedRead.Output, Is.Empty);
        Assert.That(failedRead.Error, Does.Contain("deleted"));
        using var next = Success("slot", "insert", "0", "--text", "");
        Assert.That(next.RootElement.GetProperty("slot").GetInt32(), Is.EqualTo(2));
        using var inspected = Success("page", "inspect", "0");
        Assert.That(inspected.RootElement.GetProperty("slots")[0].GetProperty("deleted").GetBoolean(), Is.True);
        Assert.That(inspected.RootElement.GetProperty("slots")[2].GetProperty("length").GetInt32(), Is.Zero);
        using var survivor = Success("slot", "read", "0", "1");
        Assert.That(survivor.RootElement.GetProperty("hex").GetString(), Is.EqualTo("616263"));
    }

    [Test]
    public void EmptyHexIsAValidLiveRecord()
    {
        using var appended = Success("page", "append");
        using var inserted = Success("slot", "insert", "0", "--hex", "");
        Assert.That(inserted.RootElement.GetProperty("length").GetInt32(), Is.Zero);
        Assert.That(inserted.RootElement.GetProperty("text").GetString(), Is.Empty);
    }

    [TestCase("slot insert 0 --hex xyz")]
    [TestCase("slot insert 0 --hex abc")]
    [TestCase("slot insert 0 --hex 0x00")]
    [TestCase("slot insert 0 --bad value")]
    [TestCase("slot insert 0 --text")]
    [TestCase("slot insert 0 --text a --hex 00")]
    [TestCase("slot read 0 65536")]
    [TestCase("slot read 0 -1")]
    [TestCase("slot update 0 0 --hex zz")]
    [TestCase("page inspect -1")]
    [TestCase("page inspect 4294967296")]
    [TestCase("page inspect +1")]
    [TestCase("page append extra")]
    [TestCase("page")]
    [TestCase("info extra")]
    [TestCase("unknown")]
    public void InvalidSyntaxIsRejectedBeforeCreatingDatabase(string command)
    {
        var result = Run([_directory, .. command.Split(' ')]);
        Assert.That(result.Code, Is.EqualTo(2));
        Assert.That(result.Output, Is.Empty);
        Assert.That(result.Error, Does.Contain("Error:"));
        Assert.That(Directory.Exists(_directory), Is.False);
    }

    [Test]
    public void MissingDirectoryArgumentDoesNotTreatCommandAsAPath()
    {
        var result = Run("info");
        Assert.That(result.Code, Is.EqualTo(2));
        Assert.That(result.Output, Is.Empty);
    }

    [Test]
    public void StorageAndCapacityErrorsReturnFailureWithoutChangingStoredBytes()
    {
        using var appended = Success("page", "append");
        using var inserted = Success("slot", "insert", "0", "--text", "keep");
        var before = File.ReadAllBytes(PrimaryPath);
        foreach (var command in new[]
        {
            new[] { "slot", "insert", "0", "--hex", new string('f', 8192) },
            new[] { "slot", "update", "0", "0", "--text", new string('x', 4096) },
            new[] { "slot", "delete", "0", "1" },
            new[] { "slot", "read", "0", "1" },
            new[] { "page", "inspect", "1" },
        })
        {
            var result = Run([_directory, .. command]);
            Assert.That(result.Code, Is.EqualTo(1));
            Assert.That(result.Output, Is.Empty);
            Assert.That(result.Error, Does.StartWith("Error:"));
            Assert.That(File.ReadAllBytes(PrimaryPath), Is.EqualTo(before));
        }
    }

    [Test]
    public void TypedRecordCommandsPreserveTypesPrecisionAndPersistence()
    {
        using var appended = Success("page", "append");
        using var inserted = Success("record", "insert", "0", "null", "int64:-9223372036854775808", "text:hello café 👋", "text:", "text:null");
        var values = inserted.RootElement.GetProperty("values");
        Assert.That(values[0].GetProperty("type").GetString(), Is.EqualTo("null"));
        Assert.That(values[0].GetProperty("value").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(values[1].GetProperty("type").GetString(), Is.EqualTo("int64"));
        Assert.That(values[1].GetProperty("value").GetString(), Is.EqualTo("-9223372036854775808"));
        Assert.That(values[2].GetProperty("value").GetString(), Is.EqualTo("hello café 👋"));
        Assert.That(values[3].GetProperty("value").GetString(), Is.Empty);
        Assert.That(values[4].GetProperty("value").GetString(), Is.EqualTo("null"));
        using var read = Success("record", "read", "0", "0");
        Assert.That(read.RootElement.GetProperty("hex").GetString(), Is.EqualTo(inserted.RootElement.GetProperty("hex").GetString()));
        using var raw = Success("slot", "read", "0", "0");
        Assert.That(raw.RootElement.GetProperty("hex").GetString(), Is.EqualTo(inserted.RootElement.GetProperty("hex").GetString()));
        using var updated = Success("record", "update", "0", "0", "int64:9223372036854775807");
        Assert.That(updated.RootElement.GetProperty("values")[0].GetProperty("value").GetString(), Is.EqualTo("9223372036854775807"));
        using var changedRead = Success("record", "read", "0", "0");
        Assert.That(changedRead.RootElement.GetProperty("values").GetArrayLength(), Is.EqualTo(1));
        using var deleted = Success("record", "delete", "0", "0");
        var before = File.ReadAllBytes(PrimaryPath);
        var result = Run(_directory, "record", "read", "0", "0");
        Assert.That(result.Code, Is.EqualTo(1));
        Assert.That(result.Output, Is.Empty);
        Assert.That(File.ReadAllBytes(PrimaryPath), Is.EqualTo(before));
        using var next = Success("record", "insert", "0");
        Assert.That(next.RootElement.GetProperty("slot").GetInt32(), Is.EqualTo(1));
        Assert.That(next.RootElement.GetProperty("values").GetArrayLength(), Is.Zero);
        using var emptyUpdate = Success("record", "update", "0", "1");
        Assert.That(emptyUpdate.RootElement.GetProperty("values").GetArrayLength(), Is.Zero);
    }

    [TestCase("int64:9223372036854775808")]
    [TestCase("int64:-9223372036854775809")]
    [TestCase("int64:1.0")]
    [TestCase("int64:1e2")]
    [TestCase("int64: 1")]
    [TestCase("int64:")]
    [TestCase("true")]
    [TestCase("text")]
    [TestCase("null:value")]
    [TestCase("float:1.5")]
    public void InvalidTypedFieldsAreUsageErrorsBeforeOpeningStorage(string value)
    {
        var result = Run(_directory, "record", "insert", "0", value);
        Assert.That(result.Code, Is.EqualTo(2));
        Assert.That(result.Output, Is.Empty);
        Assert.That(Directory.Exists(_directory), Is.False);
    }

    [Test]
    public void TypedLimitsAndInvalidUnicodeAreUsageErrorsWithoutCreatingStorage()
    {
        foreach (var value in new[] { "text:" + new string('x', 4063), "text:\ud800" })
        {
            var result = Run(_directory, "record", "insert", "0", value);
            Assert.That(result.Code, Is.EqualTo(2));
            Assert.That(result.Output, Is.Empty);
            Assert.That(Directory.Exists(_directory), Is.False);
        }
    }

    [Test]
    public void TypedInsertCapacityFailureDoesNotChangeStoredPage()
    {
        using var appended = Success("page", "append");
        using var inserted = Success("slot", "insert", "0", "--hex", new string('a', 4072 * 2));
        var before = File.ReadAllBytes(PrimaryPath);
        var result = Run(_directory, "record", "insert", "0", "null");
        Assert.That(result.Code, Is.EqualTo(1));
        Assert.That(result.Output, Is.Empty);
        Assert.That(File.ReadAllBytes(PrimaryPath), Is.EqualTo(before));
    }

    [Test]
    public void TypedReadRejectsRawRecordsWithoutChangingFileOrPrintingPartialJson()
    {
        using var appended = Success("page", "append");
        using var inserted = Success("slot", "insert", "0", "--text", "raw bytes");
        var before = File.ReadAllBytes(PrimaryPath);
        var read = Run(_directory, "record", "read", "0", "0");
        Assert.That(read.Code, Is.EqualTo(1));
        Assert.That(read.Output, Is.Empty);
        Assert.That(read.Error, Does.Contain("record"));
        Assert.That(File.ReadAllBytes(PrimaryPath), Is.EqualTo(before));
    }

    [Test]
    public void MalformedFilesAndExclusiveAccessAreReportedWithoutStackTraces()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(PrimaryPath, [42]);
        var malformed = Run(_directory, "page", "inspect", "0");
        Assert.That(malformed.Code, Is.EqualTo(1));
        Assert.That(malformed.Output, Is.Empty);
        Assert.That(malformed.Error, Does.Not.Contain(" at "));
        File.WriteAllBytes(PrimaryPath, []);
        using (CurioDirectory.Open(_directory).OpenPrimaryFile())
        {
            var locked = Run(_directory, "info");
            Assert.That(locked.Code, Is.EqualTo(1));
            Assert.That(locked.Output, Is.Empty);
        }
        using var info = Success("info");
        Assert.That(info.RootElement.GetProperty("pageCount").GetInt32(), Is.Zero);
    }
}
