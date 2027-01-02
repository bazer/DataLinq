using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using DataLinq.Attributes;
using DataLinq.Core.Factories;
using DataLinq.Core.Factories.Models;
using DataLinq.ErrorHandling;
using DataLinq.MariaDB;
using DataLinq.Metadata;
using DataLinq.MySql;
using ThrowAway.Extensions;

namespace DataLinq.Tests.Unit.Core;

public class MetadataFromFileFactoryTests
{
    [Test]
    public async Task ReadFiles_FromDirectory_ReturnsExpectedDatabaseDefinition()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());

        var databaseDefinitions = factory.ReadFiles(
            fixture.DatabaseNameFromAttribute,
            [fixture.TempDirectory]).ValueOrException();

        await Assert.That(databaseDefinitions.Count).IsEqualTo(1);
        await Assert.That(databaseDefinitions[0].DbName).IsEqualTo(fixture.DatabaseNameFromAttribute);
        await Assert.That(databaseDefinitions[0].TableModels.Length).IsEqualTo(2);
        await Assert.That(databaseDefinitions[0].TableModels.First(x => x.Table.DbName == "users_file").Model.CsType.Name)
            .IsEqualTo("UserModelFromFile");
    }

    [Test]
    [Arguments("A = 999L, B")]
    [Arguments("A = Limits.Bad, Mid, B")]
    [Arguments("\n#if CUSTOM\nA = 333,\n#else\nA = 999,\n#endif\nB")]
    [Arguments("A = 999,\n#if CUSTOM\nMid,\n#endif\nB")]
    [Arguments("\n#if CUSTOM\nA,\n#endif\nB")]
    public async Task TypeConstants_ImplicitEnumChecksPredecessors(string members)
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("DatabaseType.MariaDB, \"varchar\", (int)Num.B");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Num.cs"), $"namespace ExternalEnumProject; enum Num {{ {members} }}");
        var result = new MetadataFromFileFactory(new()).ReadFiles("ExternalEnumDb", [fixture.ModelDirectory]);
        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(result.Failure.Value.Message).Contains("ExternalEnumRow.Reference");
    }

    [Test]
    public async Task TypeConstants_ImplicitEnumStopsAtLastInitializer()
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("DatabaseType.MariaDB, \"varchar\", (int)Num.B");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Num.cs"), """
            namespace ExternalEnumProject;
            enum Num { Bad = 999L, A = 998, Mid, B, Unrelated = 123L }
            """);
        var type = fixture.Read().TableModels.Single().Table.Columns.Single(c => c.DbName == "reference").DbTypes.Single();
        await Assert.That(type.Length).IsEqualTo((ulong?)1000);
    }

    [Test]
    [Arguments("using Which = First.Width;", "using Which = Second.Width;", "Which.Value")]
    [Arguments("using First;", "using Second;", "Width.Value")]
    [Arguments("using static First.Width;", "using static Second.Width;", "Value")]
    [Arguments("global using Which = First.Width;", "global using Which = Second.Width;", "Which.Value")]
    [Arguments("global using First;", "global using Second;", "Width.Value")]
    public async Task TypeConstants_ConditionalImportsFail(string alternate, string active, string length)
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType($"DatabaseType.MariaDB, \"varchar\", {length}");
        var row = Path.Combine(fixture.ModelDirectory, "ExternalEnumRow.cs");
        var source = File.ReadAllText(row).Replace("using First; using Second;", "");
        var imports = $"#if CUSTOM\n{alternate}\n#else\n{active}\n#endif\n";
        if (active.StartsWith("global ", StringComparison.Ordinal))
            File.WriteAllText(Path.Combine(fixture.ModelDirectory, "..", "Imports.cs"), imports);
        else
            source = imports + source;
        File.WriteAllText(row, source);

        var result = new MetadataFromFileFactory(new()).ReadFiles("ExternalEnumDb", [fixture.ModelDirectory]);
        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(result.Failure.Value.Message).Contains("Conditional compilation");
    }

    [Test]
    public async Task TypeConstants_ConditionalLiteralFailsButUnrelatedDirectivesAreIgnored()
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("DatabaseType.MariaDB, \"varchar\", 1000");
        var row = Path.Combine(fixture.ModelDirectory, "ExternalEnumRow.cs");
        var source = "#if CUSTOM\nusing Unused = First.Width;\n#else\nusing Unused = Second.Width;\n#endif\n" + File.ReadAllText(row);
        File.WriteAllText(row, source);
        await Assert.That(fixture.Read().TableModels.Length).IsEqualTo(1);

        const string attribute = "Type(DatabaseType.MariaDB, \"varchar\", 1000)";
        File.WriteAllText(row, source.Replace(attribute, $"\n#if CUSTOM\n{attribute.Replace("1000", "333")}\n#else\n{attribute}\n#endif\n"));
        var result = new MetadataFromFileFactory(new()).ReadFiles("ExternalEnumDb", [fixture.ModelDirectory]);
        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(result.Failure.Value.Message).Contains("Conditional compilation");
    }

    [Test]
    public async Task TypeConstants_QualifiedProviderCanBindToNestedSourceType()
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("DataLinq.DatabaseType.MariaDB, \"varchar\", 1000");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Providers.cs"), """
            namespace ExternalEnumProject;
            static class DataLinq
            {
                public static class DatabaseType
                {
                    public const global::DataLinq.DatabaseType MariaDB = global::DataLinq.DatabaseType.SQLite;
                }
            }
            """);
        var type = fixture.Read().TableModels.Single().Table.Columns.Single(c => c.DbName == "reference").DbTypes.Single();
        await Assert.That(type.DatabaseType).IsEqualTo(DatabaseType.SQLite);
    }

    [Test]
    [Arguments("Limits.Provider, Limits.Name, Limits.Length")]
    [Arguments("name: Limits.Name, length: Limits.Length, databaseType: Limits.Provider")]
    [Arguments("DatabaseType.MariaDB, \"varchar\", 500 * 2")]
    [Arguments("DatabaseType.MariaDB, \"varchar\", Local")]
    [Arguments("DatabaseType.MariaDB, \"varchar\", (int)Size.Large")]
    public async Task TypeConstants_SourceExpressionsReachSql(string arguments)
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType(arguments);
        var database = fixture.Read();
        var sql = new SqlFromMariaDBFactory().GetCreateTables(database, false).ValueOrException().Text;
        await Assert.That(sql).Contains("VARCHAR(1000)");
        await Assert.That(database.TableModels.Length).IsEqualTo(1);
    }

    [Test]
    public async Task TypeConstants_BindsShadowedProviderByValue()
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("DatabaseType.MariaDB, \"varchar\", 1000");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Providers.cs"), """
            namespace ExternalEnumProject;
            static class DatabaseType { public const DataLinq.DatabaseType MariaDB = DataLinq.DatabaseType.MySQL; }
            """);
        var type = fixture.Read().TableModels.Single().Table.Columns.Single(c => c.DbName == "reference").DbTypes.Single();
        await Assert.That(type.DatabaseType).IsEqualTo(DatabaseType.MySQL);
    }

    [Test]
    public async Task TypeConstants_BindsOverloadsAndRefreshesExternalEdits()
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("Limits.Provider, Limits.Name, Limits.Length, Limits.Scale, Limits.Signed",
            "Limits.Name, Limits.Length", "DatabaseType.MySQL, Limits.Name, Limits.Signed");
        foreach (var size in new[] { 1000, 2000 })
        {
            fixture.WriteLimits(size.ToString());
            var types = fixture.Read().TableModels.Single().Table.Columns.Single(c => c.DbName == "reference").DbTypes;
            var maria = types.Single(t => t.DatabaseType == DatabaseType.MariaDB);
            await Assert.That(maria.Length).IsEqualTo((ulong?)size);
            await Assert.That(maria.Decimals).IsEqualTo((uint?)2);
            await Assert.That(maria.Signed).IsFalse();
            await Assert.That(types.Single(t => t.DatabaseType == DatabaseType.Default).Length).IsEqualTo((ulong?)size);
            await Assert.That(types.Single(t => t.DatabaseType == DatabaseType.MySQL).Signed).IsFalse();
        }
    }

    [Test]
    [Arguments("1000L")]
    [Arguments("\n#if CUSTOM\n1000\n#else\n500\n#endif\n")]
    [Arguments("int.MaxValue + 1")]
    [Arguments("Length")]
    [Arguments("Missing.Value")]
    [Arguments("Bad")]
    public async Task TypeConstants_InvalidDependenciesFail(string initializer)
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType("DatabaseType.MariaDB, Limits.Name, Limits.Length");
        fixture.WriteLimits(initializer);
        var result = new MetadataFromFileFactory(new()).ReadFiles("ExternalEnumDb", [fixture.ModelDirectory]);
        await Assert.That(result.HasFailed).IsTrue();
        var issue = DataLinqDiagnosticIssue.FromFailure(result.Failure).Single();
        await Assert.That(issue.Message).Contains("ExternalEnumRow.Reference");
        await Assert.That(issue.SourceLocation!.Value.File.FullPath).IsEqualTo(Path.Combine(fixture.ModelDirectory, "ExternalEnumRow.cs"));
    }

    [Test]
    [Arguments("Other.MariaDB, \"varchar\", 1000")]
    [Arguments("DatabaseType.MariaDB, Other.Name, 1000")]
    [Arguments("DatabaseType.MariaDB, \"varchar\", -1")]
    [Arguments("DatabaseType.MariaDB, \"varchar\", 1000.0")]
    [Arguments("DatabaseType.MariaDB, \"varchar\", Width.Value")]
    public async Task TypeConstants_RejectsMissingAmbiguousAndInvalidArguments(string arguments)
    {
        using var fixture = new ExternalEnumProjectFixture();
        fixture.UseType(arguments);
        var result = new MetadataFromFileFactory(new()).ReadFiles("ExternalEnumDb", [fixture.ModelDirectory]);
        await Assert.That(result.HasFailed).IsTrue();
        var issue = DataLinqDiagnosticIssue.FromFailure(result.Failure).Single();
        await Assert.That(issue.Message).Contains("ExternalEnumRow.Reference");
        await Assert.That(issue.SourceLocation!.Value.File.FullPath).IsEqualTo(Path.Combine(fixture.ModelDirectory, "ExternalEnumRow.cs"));
    }

    [Test]
    public async Task ReadFiles_FromDuplicateDirectory_ParsesFilesOnce()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());

        var databaseDefinitions = factory.ReadFiles(
            fixture.DatabaseNameFromAttribute,
            [fixture.TempDirectory, fixture.TempDirectory]).ValueOrException();

        await Assert.That(databaseDefinitions.Count).IsEqualTo(1);
        await Assert.That(databaseDefinitions[0].DbName).IsEqualTo(fixture.DatabaseNameFromAttribute);
        await Assert.That(databaseDefinitions[0].TableModels.Length).IsEqualTo(2);
    }

    [Test]
    public async Task ReadFiles_FromOverlappingDirectoryAndFile_ParsesFileOnce()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());

        var databaseDefinitions = factory.ReadFiles(
            fixture.DatabaseNameFromAttribute,
            [fixture.TempDirectory, fixture.DbFilePath]).ValueOrException();

        await Assert.That(databaseDefinitions.Count).IsEqualTo(1);
        await Assert.That(databaseDefinitions[0].DbName).IsEqualTo(fixture.DatabaseNameFromAttribute);
        await Assert.That(databaseDefinitions[0].TableModels.Length).IsEqualTo(2);
    }

    [Test]
    public async Task ReadFiles_FromExplicitFiles_ReturnsExpectedDatabaseDefinition()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());

        var databaseDefinitions = factory.ReadFiles(
            fixture.DatabaseNameFromAttribute,
            [fixture.UserFilePath, fixture.DbFilePath]).ValueOrException();

        await Assert.That(databaseDefinitions.Count).IsEqualTo(1);
        await Assert.That(databaseDefinitions[0].DbName).IsEqualTo(fixture.DatabaseNameFromAttribute);
        await Assert.That(databaseDefinitions[0].TableModels.Length).IsEqualTo(2);
    }

    [Test]
    public async Task ReadFiles_InvalidPath_ReturnsFailure()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());
        var invalidPath = Path.Combine(fixture.TempDirectory, "non_existent_file.cs");

        var result = factory.ReadFiles("AnyDb", [invalidPath]);

        await Assert.That(result.HasValue).IsFalse();
        await Assert.That(result.Failure.Value).IsNotNull();
        await Assert.That(result.Failure.ToString()!).Contains("Path not found");
    }

    [Test]
    public async Task ReadFiles_InvalidPaths_ReturnsAllPathFailures()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());
        var firstInvalidPath = Path.Combine(fixture.TempDirectory, "missing-one.cs");
        var secondInvalidPath = Path.Combine(fixture.TempDirectory, "missing-two.cs");

        var result = factory.ReadFiles("AnyDb", [firstInvalidPath, secondInvalidPath]);

        await Assert.That(result.HasValue).IsFalse();
        var issues = DataLinqDiagnosticIssue.FromFailure(result.Failure);
        await Assert.That(issues.Count).IsEqualTo(2);
        await Assert.That(issues[0].Message).Contains("missing-one.cs");
        await Assert.That(issues[1].Message).Contains("missing-two.cs");
    }

    [Test]
    public async Task ReadFiles_RemoveInterfacePrefixEnabled_PreservesModelAndInterfaceNames()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions { RemoveInterfacePrefix = true });

        var databaseDefinitions = factory.ReadFiles(
            fixture.DatabaseNameFromAttribute,
            [fixture.TempDirectory]).ValueOrException();

        var userModel = databaseDefinitions[0].TableModels.First(x => x.Table.DbName == "users_file").Model;

        await Assert.That(userModel.CsType.Name).IsEqualTo("UserModelFromFile");
        await Assert.That(userModel.ModelInstanceInterface.HasValue).IsTrue();
        await Assert.That(userModel.ModelInstanceInterface!.Value.Name).IsEqualTo("IUserModelFromFile");
    }

    [Test]
    public async Task ReadFiles_RemoveInterfacePrefixDisabled_PreservesModelAndInterfaceNames()
    {
        using var fixture = new MetadataFromFileFactoryFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions { RemoveInterfacePrefix = false });

        var databaseDefinitions = factory.ReadFiles(
            fixture.DatabaseNameFromAttribute,
            [fixture.TempDirectory]).ValueOrException();

        var userModel = databaseDefinitions[0].TableModels.First(x => x.Table.DbName == "users_file").Model;

        await Assert.That(userModel.CsType.Name).IsEqualTo("UserModelFromFile");
        await Assert.That(userModel.ModelInstanceInterface.HasValue).IsTrue();
        await Assert.That(userModel.ModelInstanceInterface!.Value.Name).IsEqualTo("IUserModelFromFile");
    }

    [Test]
    public async Task ReadFiles_ModelDirectoryInsideProject_LoadsExternalEnumDeclarations()
    {
        using var fixture = new ExternalEnumProjectFixture();
        var factory = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions());

        var databaseDefinitions = factory.ReadFiles(
            "ExternalEnumDb",
            [fixture.ModelDirectory]).ValueOrException();

        var statusProperty = databaseDefinitions
            .Single()
            .TableModels.Single()
            .Model.ValueProperties["Status"];
        var defaultAttribute = (DefaultAttribute)statusProperty.GetDefaultAttribute()!;

        await Assert.That(statusProperty.EnumProperty.HasValue).IsTrue();
        await Assert.That(statusProperty.EnumProperty!.Value.CsEnumValues.Select(x => x.name).ToArray())
            .IsEquivalentTo(["Active", "Inactive"]);
        await Assert.That(statusProperty.EnumProperty!.Value.CsEnumValues.Select(x => x.value).ToArray())
            .IsEquivalentTo([1, 2]);
        await Assert.That(statusProperty.EnumProperty!.Value.DeclaredInModelFile).IsFalse();
        await Assert.That(defaultAttribute.Value).IsEqualTo(2);
        await Assert.That(defaultAttribute.CodeExpression).IsEqualTo("ExternalStatus.Inactive");
    }

    [Test]
    public async Task ReadFiles_UnqualifiedGuidDefaultUuid_UsesProviderSpecificToolingTypes()
    {
        using var fixture = new SourceGuidFileFixture(
            "[Type(DatabaseType.Default, \"uuid\")]");
        var database = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("source_guid", [fixture.TempDirectory])
            .ValueOrException()
            .Single();
        var column = database.TableModels.Single().Table.Columns.Single();
        var mySqlType = new SqlFromMySqlFactory().GetDbType(column);
        var mariaDbType = new SqlFromMariaDBFactory().GetDbType(column);

        await Assert.That(column.ProviderClrType).IsNull();
        await Assert.That(column.ProviderCsType.Name).IsEqualTo("Guid");
        await Assert.That(mySqlType.Name).IsEqualTo("binary");
        await Assert.That(mySqlType.Length).IsEqualTo(16UL);
        await Assert.That(mariaDbType.Name).IsEqualTo("uuid");
        await Assert.That(mariaDbType.Length).IsNull();
    }

    [Test]
    public async Task ReadFiles_UnqualifiedGuidBinaryType_IsAcceptedAsLegacyTransformPolicy()
    {
        using var fixture = new SourceGuidFileFixture(
            "[Type(DatabaseType.MySQL, \"binary\", 16)]");
        var source = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("source_guid", [fixture.TempDirectory])
            .ValueOrException()
            .Single();
        var destination = MetadataDefinitionSnapshot.Copy(source);
        var destinationColumn = destination.TableModels.Single().Table.Columns.Single();
        destinationColumn.SetScalarMappingCore(
            ColumnScalarMapping.Identity(new CsTypeDeclaration(typeof(Guid))));
        destinationColumn.SetUnresolvedGuidStorageProvidersCore(
            [DatabaseType.MySQL]);
        destination.Freeze();

        var transformed = new MetadataTransformer(new MetadataTransformerOptions())
            .TransformDatabaseSnapshot(source, destination);
        var transformedColumn = transformed.TableModels.Single().Table.Columns.Single();

        await Assert.That(transformedColumn.UnresolvedGuidStorageProviders).IsEmpty();
        await Assert.That(transformedColumn.ValueProperty.Attributes
            .OfType<GuidStorageUnresolvedAttribute>()).IsEmpty();
    }

    private sealed class MetadataFromFileFactoryFixture : IDisposable
    {
        public MetadataFromFileFactoryFixture()
        {
            TempDirectory = Path.Combine(Path.GetTempPath(), "DataLinqTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TempDirectory);

            File.WriteAllText(DbFilePath, DbModelCode, Encoding.UTF8);
            File.WriteAllText(UserFilePath, UserModelCode, Encoding.UTF8);
            File.WriteAllText(OrderFilePath, OrderModelCode, Encoding.UTF8);
        }

        public string TempDirectory { get; }
        public string UserFilePath => Path.Combine(TempDirectory, "UserModelFromFile.cs");
        public string OrderFilePath => Path.Combine(TempDirectory, "OrderModelFromFile.cs");
        public string DbFilePath => Path.Combine(TempDirectory, "DbModelFromFile.cs");
        public string DatabaseNameFromAttribute => "db_from_file";

        public void Dispose()
        {
            if (Directory.Exists(TempDirectory))
                Directory.Delete(TempDirectory, recursive: true);
        }

        private const string DbModelCode = """
using DataLinq.Attributes;
using DataLinq.Interfaces;
using DataLinq.Mutation;
using TestNamespace;

namespace TestDbNamespace;

[Database("db_from_file")]
public partial class DbModelFromFile : IDatabaseModel
{
    public DbModelFromFile(DataSourceAccess dsa) {}
    public DbRead<UserModelFromFile> Users { get; }
    public DbRead<OrderModelFromFile> Orders { get; }
}
""";

        private const string UserModelCode = """
using DataLinq.Attributes;
using DataLinq.Interfaces;
using DataLinq.Instances;
using DataLinq.Mutation;

namespace TestNamespace;

public partial interface IUserModelFromFile { }

[Table("users_file")]
[Interface<IUserModelFromFile>]
public abstract partial class UserModelFromFile(IRowData rowData, IDataSourceAccess dataSource) : Immutable<UserModelFromFile, DbModelFromFile>(rowData, dataSource), ITableModel<DbModelFromFile>
{
    [Column("id"), PrimaryKey] public abstract int Id { get; }
    [Column("name_from_file")] public abstract string Name { get; }
    [Relation("orders_file", "user_id", "FK_Order_User_File")] public abstract IImmutableRelation<OrderModelFromFile> Orders { get; }
}
""";

        private const string OrderModelCode = """
using DataLinq.Attributes;
using DataLinq.Interfaces;
using DataLinq.Instances;
using DataLinq.Mutation;

namespace TestNamespace;

public partial interface IOrderModelFromFile { }

[Table("orders_file")]
[Interface<IOrderModelFromFile>]
public abstract partial class OrderModelFromFile(IRowData rowData, IDataSourceAccess dataSource) : Immutable<OrderModelFromFile, DbModelFromFile>(rowData, dataSource), ITableModel<DbModelFromFile>
{
    [Column("order_id"), PrimaryKey] public abstract int OrderId { get; }
    [Column("user_id"), ForeignKey("users_file", "id", "FK_Order_User_File")] public abstract int UserId { get; }
    [Relation("users_file", "id", "FK_Order_User_File")] public abstract UserModelFromFile User { get; }
}
""";
    }

    private sealed class ExternalEnumProjectFixture : IDisposable
    {
        public ExternalEnumProjectFixture()
        {
            ProjectDirectory = Path.Combine(Path.GetTempPath(), "DataLinqExternalEnumTest_" + Guid.NewGuid().ToString("N"));
            ModelDirectory = Path.Combine(ProjectDirectory, "DataLinq");
            Directory.CreateDirectory(ModelDirectory);

            File.WriteAllText(Path.Combine(ProjectDirectory, "ExternalEnumTest.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />", Encoding.UTF8);
            File.WriteAllText(Path.Combine(ProjectDirectory, "ExternalStatus.cs"), ExternalEnumCode, Encoding.UTF8);
            File.WriteAllText(Path.Combine(ModelDirectory, "ExternalEnumDb.cs"), DbModelCode, Encoding.UTF8);
            File.WriteAllText(Path.Combine(ModelDirectory, "ExternalEnumRow.cs"), RowModelCode, Encoding.UTF8);
        }

        public DatabaseDefinition Read() =>
            new MetadataFromFileFactory(new()).ReadFiles("ExternalEnumDb", [ModelDirectory]).ValueOrException().Single();

        public void UseType(params string[] arguments)
        {
            var attributes = string.Join(", ", arguments.Select(argument => $"Type({argument})"));
            var row = RowModelCode.Replace("using DataLinq;", "using First; using Second; using DataLinq;")
                .Replace("[Column(\"status\"), Default(ExternalStatus.Inactive)]", $"public const int Local = 1000; [Column(\"reference\"), {attributes}]")
                .Replace("ExternalStatus Status", "string Reference");
            File.WriteAllText(Path.Combine(ModelDirectory, "ExternalEnumRow.cs"), row);
            WriteLimits("500 * 2");
            foreach (var folder in new[] { "bin", "obj", "Nested" })
            {
                var directory = Directory.CreateDirectory(Path.Combine(ProjectDirectory, folder)).FullName;
                if (folder == "Nested")
                    File.WriteAllText(Path.Combine(directory, "Other.csproj"), "<Project />");
                File.WriteAllText(Path.Combine(directory, "Other.cs"),
                    "namespace ExternalEnumProject; static class Other { public const string Name = \"text\"; public const DataLinq.DatabaseType MariaDB = DataLinq.DatabaseType.SQLite; }");
            }
        }

        public void WriteLimits(string expression) =>
            File.WriteAllText(Path.Combine(ProjectDirectory, "Limits.cs"), $$"""
                namespace ExternalEnumProject
                {
                    enum Size { Large = 1000 }
                    static class Limits
                    {
                        public const DataLinq.DatabaseType Provider = DataLinq.DatabaseType.MariaDB;
                        public const string Name = "var" + "char";
                        public const int Length = {{expression}};
                        public const int Bad = 1000L;
                        public const uint Scale = 2;
                        public const bool Signed = false;
                        public static Missing Unrelated() => default;
                    }
                    class Ignored : ITableModel<ExternalEnumDb> { }
                }
                namespace First { static class Width { public const int Value = 1000; } }
                namespace Second { static class Width { public const int Value = 2000; } }
                """);

        private string ProjectDirectory { get; }
        public string ModelDirectory { get; }

        public void Dispose()
        {
            if (Directory.Exists(ProjectDirectory))
                Directory.Delete(ProjectDirectory, recursive: true);
        }

        private const string ExternalEnumCode = """
namespace ExternalEnumProject;

public enum ExternalStatus
{
    Active = 1,
    Inactive = 2
}
""";

        private const string DbModelCode = """
using DataLinq;
using DataLinq.Attributes;
using DataLinq.Interfaces;
using DataLinq.Mutation;

namespace ExternalEnumProject;

[Database("external_enum")]
public partial class ExternalEnumDb : IDatabaseModel
{
    public ExternalEnumDb(DataSourceAccess dsa) {}
    public DbRead<ExternalEnumRow> Rows { get; }
}
""";

        private const string RowModelCode = """
using DataLinq;
using DataLinq.Attributes;
using DataLinq.Instances;
using DataLinq.Interfaces;
using DataLinq.Mutation;

namespace ExternalEnumProject;

[Table("rows")]
public abstract partial class ExternalEnumRow(IRowData rowData, IDataSourceAccess dataSource)
    : Immutable<ExternalEnumRow, ExternalEnumDb>(rowData, dataSource), ITableModel<ExternalEnumDb>
{
    [Column("id"), PrimaryKey]
    public abstract int Id { get; }

    [Column("status"), Default(ExternalStatus.Inactive)]
    public abstract ExternalStatus Status { get; }
}
""";
    }

    private sealed class SourceGuidFileFixture : IDisposable
    {
        public SourceGuidFileFixture(string typeAttribute)
        {
            TempDirectory = Path.Combine(
                Path.GetTempPath(),
                "DataLinqSourceGuidTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TempDirectory);
            File.WriteAllText(
                Path.Combine(TempDirectory, "SourceGuidModels.cs"),
                SourceCode.Replace("%TYPE_ATTRIBUTE%", typeAttribute),
                Encoding.UTF8);
        }

        public string TempDirectory { get; }

        public void Dispose()
        {
            if (Directory.Exists(TempDirectory))
                Directory.Delete(TempDirectory, recursive: true);
        }

        private const string SourceCode = """
using System;
using DataLinq;
using DataLinq.Attributes;
using DataLinq.Instances;
using DataLinq.Interfaces;
using DataLinq.Mutation;

namespace SourceGuidFileTest;

[Database("source_guid")]
public partial class SourceGuidDb : IDatabaseModel
{
    public SourceGuidDb(DataSourceAccess dataSource) {}
    public DbRead<SourceGuidRow> Rows { get; }
}

[Table("source_guid_rows")]
public abstract partial class SourceGuidRow(
    IRowData rowData,
    IDataSourceAccess dataSource)
    : Immutable<SourceGuidRow, SourceGuidDb>(rowData, dataSource),
      ITableModel<SourceGuidDb>
{
    [PrimaryKey]
    [Column("id")]
    %TYPE_ATTRIBUTE%
    public abstract Guid Id { get; }
}
""";
    }
}
