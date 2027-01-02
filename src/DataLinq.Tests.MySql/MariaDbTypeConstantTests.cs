using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DataLinq.Core.Factories;
using DataLinq.Core.Factories.Models;
using DataLinq.MariaDB;
using DataLinq.TestInfrastructure;
using DataLinq.Tools;
using DataLinq.Validation;
using ThrowAway.Extensions;

namespace DataLinq.Tests.MySql;

public class MariaDbTypeConstantTests
{
    [Test]
    [Property(TestProviderAffinity.PropertyName, TestProviderAffinity.ServerFamily)]
    [MethodDataSource(typeof(TestProviderDataSources), nameof(TestProviderDataSources.MariaDbProviders))]
    public async Task ExternalLength_CreatesValidSchemaAndDetectsDrift(TestProviderDescriptor provider)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "App.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(root.FullName, "Limits.cs"),
                "namespace Example; public static class Limits { public const int Length = 500 * 2; }");
            var directory = root.CreateSubdirectory("Models").FullName;
            File.WriteAllText(Path.Combine(directory, "Records.cs"), """
                using DataLinq;
                using DataLinq.Attributes;
                using DataLinq.Interfaces;
                using DataLinq.Instances;
                using DataLinq.Mutation;
                namespace Example;

                [Database("records")]
                public partial class Records(DataSourceAccess source) : IDatabaseModel<Records>
                {
                    public DbRead<Entry> Entries { get; } = new(source);
                }

                [Table("entries")]
                public abstract partial class Entry(IRowData data, IDataSourceAccess source)
                    : Immutable<Entry, Records>(data, source), ITableModel<Records>
                {
                    [PrimaryKey, Column("id")]
                    public abstract int Id { get; }
                    [Type(DatabaseType.MariaDB, "varchar", Limits.Length), Column("reference")]
                    public abstract string Reference { get; }
                }
                """);
            var model = new MetadataFromFileFactory(new()).ReadFiles("Records", [directory]).ValueOrException().Single();
            var sql = new SqlFromMariaDBFactory().GetCreateTables(model, false).ValueOrException().Text;
            await Assert.That(sql).Contains("VARCHAR(1000)");

            using var schema = ServerSchemaDatabase.Create(provider, "type_constants", sql);
            var initial = schema.ParseDatabase("records", "Records", "Example");
            await Assert.That(initial.TableModels.Single().Table.Columns.Single(c => c.DbName == "reference")
                .GetDbTypeFor(DatabaseType.MariaDB)!.Length).IsEqualTo((ulong?)1000);
            await Assert.That(SchemaComparer.Compare(model, initial, DatabaseType.MariaDB)).IsEmpty();

            schema.ExecuteNonQuery("ALTER TABLE entries MODIFY COLUMN reference VARCHAR(2000) NOT NULL");
            var changed = schema.ParseDatabase("records", "Records", "Example");
            var differences = SchemaComparer.Compare(model, changed, DatabaseType.MariaDB);
            await Assert.That(differences.Single().Kind).IsEqualTo(SchemaDifferenceKind.ColumnTypeMismatch);
            await Assert.That(new SchemaDiffScriptGenerator().Generate(DatabaseType.MariaDB, differences)).Contains("REVIEW REQUIRED");

            for (var pass = 0; pass < 2; pass++)
            {
                var merged = new MetadataTransformer(new MetadataTransformerOptions(overwritePropertyTypes: true))
                    .TransformDatabaseSnapshot(model, changed);
                var files = new ModelFileFactory(new()).CreateModelFiles(merged).ToList();
                await Assert.That(string.Join("\n", files.Select(f => f.contents)).Split("Limits.Length").Length).IsEqualTo(2);
                foreach (var file in files)
                    File.WriteAllText(Path.Combine(directory, file.path), file.contents);
                model = new MetadataFromFileFactory(new()).ReadFiles("Records", [directory]).ValueOrException().Single();
            }

            // Reordered literal arguments still follow the live column on regeneration.
            var entry = Path.Combine(directory, "Entry.cs");
            File.WriteAllText(entry, File.ReadAllText(entry).Replace(
                "Type(DatabaseType.MariaDB, \"varchar\", Limits.Length)",
                "Type(length: 1000, name: \"varchar\", databaseType: DatabaseType.MariaDB)"));
            model = new MetadataFromFileFactory(new()).ReadFiles("Records", [directory]).ValueOrException().Single();
            var updated = new MetadataTransformer(new()).TransformDatabaseSnapshot(model, changed);
            foreach (var file in new ModelFileFactory(new()).CreateModelFiles(updated))
                File.WriteAllText(Path.Combine(directory, file.path), file.contents);
            var regenerated = new MetadataFromFileFactory(new()).ReadFiles("Records", [directory]).ValueOrException().Single();
            await Assert.That(SchemaComparer.Compare(regenerated, changed, DatabaseType.MariaDB)).IsEmpty();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
