using System.Text.Json;
using DataLinq;
using DataLinq.Core.Factories;
using DataLinq.Memory;
using DataLinq.Metadata;
using DataLinq.MySql;
using DataLinq.Mutation;
using DataLinq.PackageConsumer;
using DataLinq.SQLite;
using DataLinq.Testing;

var memory = CaptureMemoryExecution();
var sqlite = CaptureSQLiteExecution();
var mySqlCompilationProbe = CaptureMySqlCompilationProbe();
using var fixture = SqliteTestDatabase<PackageConsumerDatabase>.Create();
var seeded = fixture.Seed(session => session.Insert(CreateRows()[0]));
var passed = memory.Passed && sqlite.Passed && mySqlCompilationProbe && fixture.Query().Rows.Single().Id == seeded.Id;

var result = new PackageConsumerExecutionResult(
    SchemaVersion: "v0.9.package-consumer-execution.v1",
    TargetFramework: GetTargetFramework(),
    Memory: memory,
    Sqlite: sqlite,
    MySqlCompilationProbe: mySqlCompilationProbe,
    Passed: passed);

Console.WriteLine(JsonSerializer.Serialize(
    result,
    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));

Environment.ExitCode = passed ? 0 : 1;

static MemoryExecutionResult CaptureMemoryExecution()
{
    try
    {
        var database = new MemoryDatabase<PackageConsumerDatabase>();
        database.Seed<PackageConsumerRow>(CreateRows());

        var found = database.Find<PackageConsumerRow>(17);
        var missing = database.Find<PackageConsumerRow>(999) is null;
        var queryIds = database.Query().Rows
            .Where(static row => row.GroupId == 7)
            .OrderBy(static row => row.Id)
            .Select(static row => row.Id)
            .ToArray();

        var passed =
            found?.Id == 17 &&
            missing &&
            queryIds.SequenceEqual([-5, 17]);

        return new MemoryExecutionResult(passed, found?.Id, missing, queryIds);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(
            $"Memory package-consumer execution failed: {exception.GetType().FullName}: {exception.Message}");
        return new MemoryExecutionResult(false, null, false, []);
    }
}

static SQLiteExecutionResult CaptureSQLiteExecution()
{
    try
    {
        var databaseName = $"package_consumer_{Guid.NewGuid():N}";
        var connectionString = $"Data Source={databaseName};Mode=Memory;Cache=Shared";

        SQLiteProvider.RegisterProvider();

        using var database = new SQLiteDatabase<PackageConsumerDatabase>(
            connectionString,
            databaseName);

        var createResult = PluginHook.CreateDatabaseFromMetadata(
            DatabaseType.SQLite,
            database.Provider.Metadata,
            databaseName,
            database.Provider.ConnectionString,
            foreignKeyRestrict: true);

        if (createResult.HasFailed)
            throw new InvalidOperationException(createResult.Failure.ToString());

        foreach (var row in CreateRows())
            database.Insert(row);

        var expectedGuid = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        var replacementGuid = Guid.Parse("fedcba98-7654-3210-89ab-cdef01234567");
        var matched = database.Query().Rows.Single(row => row.ExternalGuid == expectedGuid);
        var mutable = matched.Mutate();
        mutable.ExternalGuid = replacementGuid;
        mutable.OptionalExternalGuid = expectedGuid;
        _ = database.Update(mutable);

        var rowIds = database.Query().Rows
            .OrderBy(static row => row.Id)
            .Select(static row => row.Id)
            .ToArray();
        var physicalGuid = database.Provider.DatabaseAccess.ExecuteScalar<string>(
            "SELECT external_guid FROM package_consumer_rows WHERE id = 17");
        var physicalOptionalGuid = database.Provider.DatabaseAccess.ExecuteScalar<string>(
            "SELECT optional_external_guid FROM package_consumer_rows WHERE id = 17");

        return new SQLiteExecutionResult(
            rowIds.SequenceEqual([-5, 17, 42]) &&
            physicalGuid == replacementGuid.ToString("D") &&
            physicalOptionalGuid == expectedGuid.ToString("D"),
            rowIds);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(
            $"SQLite package-consumer execution failed: {exception.GetType().FullName}: {exception.Message}");
        return new SQLiteExecutionResult(false, []);
    }
}

static bool CaptureMySqlCompilationProbe()
{
    try
    {
        return typeof(MySqlDatabase<PackageConsumerDatabase>)
            .GetConstructor([typeof(string)]) is not null;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(
            $"MySQL package-consumer compilation probe failed: {exception.GetType().FullName}: {exception.Message}");
        return false;
    }
}

static MutablePackageConsumerRow[] CreateRows() =>
[
    new MutablePackageConsumerRow
    {
        Id = 17,
        GroupId = 7,
        Name = "seventeen",
        ExternalGuid = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"),
        OptionalExternalGuid = null
    },
    new MutablePackageConsumerRow
    {
        Id = -5,
        GroupId = 7,
        Name = "minus-five",
        ExternalGuid = Guid.Parse("11112233-4455-6677-8899-aabbccddeeff"),
        OptionalExternalGuid = Guid.Parse("21112233-4455-6677-8899-aabbccddeeff")
    },
    new MutablePackageConsumerRow
    {
        Id = 42,
        GroupId = 3,
        Name = "forty-two",
        ExternalGuid = Guid.Parse("31112233-4455-6677-8899-aabbccddeeff"),
        OptionalExternalGuid = null
    }
];

static string GetTargetFramework()
{
    var major = Environment.Version.Major;
    if (AppContext.TargetFrameworkName != $".NETCoreApp,Version=v{major}.0")
        throw new InvalidOperationException("The consumer did not run on its target runtime.");
    return $"net{major}.0";
}

internal sealed record PackageConsumerExecutionResult(
    string SchemaVersion,
    string TargetFramework,
    MemoryExecutionResult Memory,
    SQLiteExecutionResult Sqlite,
    bool MySqlCompilationProbe,
    bool Passed);

internal sealed record MemoryExecutionResult(
    bool Passed,
    int? FoundId,
    bool Missing,
    int[] QueryIds);

internal sealed record SQLiteExecutionResult(
    bool Passed,
    int[] RowIds);
