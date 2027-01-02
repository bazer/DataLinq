using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DataLinq.Attributes;
using DataLinq.Core.Factories;
using DataLinq.Core.Factories.Models;
using DataLinq.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using ThrowAway.Extensions;

namespace DataLinq.Generators.Tests;

public class DecimalDefaultGenerationTests : GeneratorTestBase
{
    [Test]
    public async Task DecimalDefaultOnInt_FailsModelReadingAndGeneratorBeforeRounding()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            using DataLinq;
            using DataLinq.Attributes;
            using DataLinq.Instances;
            using DataLinq.Interfaces;
            using DataLinq.Mutation;
            namespace Billing;
            [Database("billing")]
            public partial class BillingDb(DataSourceAccess dataSource) : IDatabaseModel<BillingDb>
            {
                public DbRead<Invoice> Invoices { get; } = new(dataSource);
            }
            [Table("invoices")]
            public abstract partial class Invoice(IRowData rowData, IDataSourceAccess dataSource)
                : Immutable<Invoice, BillingDb>(rowData, dataSource), ITableModel<BillingDb>
            {
                [PrimaryKey, Column("id")]
                public abstract int Id { get; }

                [Column("amount"), DefaultDecimal("1.75")]
                public abstract int Amount { get; }
            }
            """, path: "Invoice.cs");

        var result = new MetadataFromModelsFactory(new MetadataFromInterfacesFactoryOptions())
            .ReadSyntaxTrees(tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().ToImmutableArray()).Single();
        await Assert.That(result.TryUnwrap(out _, out var failure)).IsFalse();
        const string message = "Decimal-valued defaults require a decimal or decimal? property";
        await Assert.That(failure.Message).Contains(message);
        await Assert.That(failure.Message).Contains("Invoice.Amount");

        var (_, diagnostics, generated) = RunGeneratorWithDiagnostics([tree]);
        await Assert.That(diagnostics.Any(x => x.Severity == DiagnosticSeverity.Error &&
            x.GetMessage().Contains(message) && x.GetMessage().Contains("Invoice.Amount"))).IsTrue();
        await Assert.That(string.Join("\n", generated)).DoesNotContain("this.Amount = 2;");
    }

    [Test]
    public async Task FixedDecimals_CompileAndRoundTripWithExactScaleUnderCommaCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sv-SE");
            var draft = new MetadataDatabaseDraft("billing", new CsTypeDeclaration("BillingDb", "Billing", ModelCsType.Class))
            {
                TableModels = [new MetadataTableModelDraft("Invoices",
                    new MetadataModelDraft(new CsTypeDeclaration("Invoice", "Billing", ModelCsType.Class))
                    {
                        ValueProperties = [
                            new MetadataValuePropertyDraft("Id", new CsTypeDeclaration(typeof(int)),
                                new MetadataColumnDraft("id") { PrimaryKey = true, DbTypes = [new DatabaseColumnType(DatabaseType.MariaDB, "int")] }),
                            Property("DigitalFakturaavgift", 10, 2, new DefaultAttribute(0.00m)),
                            Property("Amount", 29, 4, new DefaultDecimalAttribute("-1234567890123456789012345.6780")),
                            Property("Rate", 29, 28, new DefaultAttribute(0.0000000000000000000000000001m), nullable: true)
                        ]
                    }, new MetadataTableDraft("invoices"))]
            };
            var database = new MetadataDefinitionFactory().Build(draft).ValueOrException();
            var factory = new ModelFileFactory(new ModelFileFactoryOptions());
            var files = factory.CreateModelFiles(database).ToArray();
            var trees = files.Select(x => CSharpSyntaxTree.ParseText(x.contents, path: x.path)).ToArray();
            var (compilation, diagnostics, generated) = RunGeneratorWithDiagnostics(trees);
            await Assert.That(diagnostics.Concat(compilation.GetDiagnostics())
                .Where(x => x.Severity == DiagnosticSeverity.Error)).IsEmpty();

            var source = string.Join("\n", files.Select(x => x.contents));
            await Assert.That(source).Contains("decimal? Rate");
            var generatedCode = string.Join("\n", generated.Select(x => x.ToString()));
            var reparsed = new MetadataFromModelsFactory(new MetadataFromInterfacesFactoryOptions())
                .ReadSyntaxTrees(trees.SelectMany(x => x.GetRoot().DescendantNodes())
                    .OfType<TypeDeclarationSyntax>().ToImmutableArray()).Single().ValueOrException();
            var regenerated = string.Join("\n", factory.CreateModelFiles(reparsed).Select(x => x.contents));
            foreach (var (name, literal) in new[] {
                ("DigitalFakturaavgift", "0.00"),
                ("Amount", "-1234567890123456789012345.6780"),
                ("Rate", "0.0000000000000000000000000001") })
            {
                var expected = $"[DefaultDecimal(\"{literal}\")]";
                await Assert.That(source).Contains(expected);
                await Assert.That(regenerated).Contains(expected);
                await Assert.That(generatedCode).Contains($"this.{name} = {literal}M;");
                await Assert.That(generatedCode).Contains($"new global::DataLinq.Attributes.DefaultAttribute({literal}M)");
                var attribute = reparsed.TableModels.Single().Model.ValueProperties[name].GetDefaultAttribute()!;
                await Assert.That(attribute).IsTypeOf<DefaultAttribute>();
                await Assert.That(attribute.CodeExpression).IsNull();
                await Assert.That(((decimal)attribute.Value).ToString(CultureInfo.InvariantCulture)).IsEqualTo(literal);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static MetadataValuePropertyDraft Property(string name, uint precision, uint scale, DefaultAttribute attribute, bool nullable = false)
        => new(name, new CsTypeDeclaration(typeof(decimal)), new MetadataColumnDraft(name)
        { Nullable = nullable, DbTypes = [new DatabaseColumnType(DatabaseType.MariaDB, "decimal", precision, scale)] })
        { CsNullable = nullable, Attributes = [attribute] };
}
