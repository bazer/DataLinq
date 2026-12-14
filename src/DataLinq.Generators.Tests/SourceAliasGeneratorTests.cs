using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DataLinq.Generators.Tests;

public sealed class SourceAliasGeneratorTests : GeneratorTestBase
{
    internal const string Imports = """
        using DataLinq;
        using DataLinq.Attributes;
        using DataLinq.Instances;
        using DataLinq.Interfaces;
        using DataLinq.Mutation;
        namespace AliasTests;

        """;

    internal static string Database(string additionalTables = "") => $$"""
        public partial class CustomerDb(DataSourceAccess source) : IDatabaseModel<CustomerDb>
        {
            public DbRead<Customer> Customers { get; } = new(source);
            {{additionalTables}}
        }
        """;

    internal static string Model(string properties, string name = "Customer") => $$"""
        [Table("{{name.ToLowerInvariant()}}s")]
        public abstract partial class {{name}}(IRowData row, IDataSourceAccess source)
            : Immutable<{{name}}, CustomerDb>(row, source), ITableModel<CustomerDb>
        {
            [PrimaryKey, Column("id")] public abstract int Id { get; }
            {{properties}}
        }
        """;

    [Test]
    public async Task FileLocalAliasesMatchDirectPropertyTypesAndNullability()
    {
        var customer = """
            #nullable disable
            using Text = System.String;
            using Bcl = System;
            using Maybe = System.Nullable<int>;

            """ + Imports + Model("""
            [Nullable, Column("name")] public abstract Text Name { get; }
            [Nullable, Column("direct")] public abstract string Direct { get; }
            [Nullable, Column("qualified")] public abstract Bcl.String Qualified { get; }
            [Nullable, Column("qualified_alias")] public abstract Bcl::String QualifiedAlias { get; }
            [Nullable, Column("maybe")] public abstract Maybe Optional { get; }
            [Nullable, Column("number")] public abstract int? Number { get; }
            """);
        var other = "using Text = System.Int32;\n" + Imports + Model("""
            [Column("amount")] public abstract Text Amount { get; }
            """, "Order");
        var db = Database("public DbRead<Order> Orders { get; } = new(source);");
        var compilation = Compile(Imports + db, customer, other);
        foreach (var (name, type, nullable) in new[]
        {
            ("Name", "string", true), ("Direct", "string", true), ("Qualified", "string", true),
            ("QualifiedAlias", "string", true), ("Optional", "int?", true), ("Number", "int?", true)
        })
            await AssertGeneratedProperty(compilation, "Customer", name, type, nullable);
        await AssertGeneratedProperty(compilation, "Order", "Amount", "int", false);
    }

    [Test]
    public async Task GlobalArrayAliasUsesTheNullableContextOfEachModel()
    {
        var db = Database("public DbRead<Order> Orders { get; } = new(source);");
        var compilation = Compile(Imports + db, """
            #nullable enable
            global using Texts = string?[];
            """, "#nullable disable\n" + Imports + Model("""
            [Nullable, Column("names")] public abstract Texts Names { get; }
            """), "#nullable enable\n" + Imports + Model("""
            [Column("labels")] public abstract Texts Labels { get; }
            """, "Order"));

        await AssertGeneratedProperty(compilation, "Customer", "Names", "string[]", true);
        await AssertGeneratedProperty(compilation, "Order", "Labels", "string?[]", false);
    }

    [Test]
    public async Task EnabledAnnotationsMatchDirectPropertyTypes()
    {
        var compilation = Compile(Imports + Database(), "#nullable enable\nusing Text = System.String;\n" + Imports + Model("""
            [Column("required")] public abstract Text Required { get; }
            [Column("required_direct")] public abstract string RequiredDirect { get; }
            [Nullable, Column("annotated")] public abstract Text? Annotated { get; }
            [Nullable, Column("annotated_direct")] public abstract string? AnnotatedDirect { get; }
            """));
        await AssertGeneratedProperty(compilation, "Customer", "Required", "string", false);
        await AssertGeneratedProperty(compilation, "Customer", "RequiredDirect", "string", false);
        await AssertGeneratedProperty(compilation, "Customer", "Annotated", "string?", true);
        await AssertGeneratedProperty(compilation, "Customer", "AnnotatedDirect", "string?", true);
    }

    [Test]
    public async Task AliasesInEnumTypesAndDefaultsCompileOutsideTheModelFile()
    {
        var compilation = Compile(Imports + Database(), """
            using S = AliasTests.AccountStatus;

            """ + Imports + Model("""
            [Column("status"), Default(S.Active)] public abstract S Status { get; }
            [Column("other"), Default(S.Active)] public abstract AccountStatus Other { get; }
            [Column("direct"), Default(AccountStatus.Active)] public abstract AccountStatus Direct { get; }
            [Column("alias_name"), Default(nameof(S))] public abstract string AliasName { get; }
            [Column("conditional"), Default(nameof(S) == "S" ? 1 : 2)] public abstract int Conditional { get; }
            """), "namespace AliasTests; public enum AccountStatus { Active = 7 }");
        foreach (var property in new[] { "Status", "Other", "Direct" })
            await AssertGeneratedProperty(compilation, "Customer", property, "AliasTests.AccountStatus", false);
        var code = string.Join("\n", compilation.SyntaxTrees.Select(tree => tree.ToString()));
        await Assert.That(code.Split("new global::DataLinq.Attributes.DefaultAttribute(7,").Length).IsEqualTo(4);
        await Assert.That(code).Contains("this.Status = global::AliasTests.AccountStatus.Active;");
        await Assert.That(code).Contains("this.Other = global::AliasTests.AccountStatus.Active;");
        await Assert.That(code).Contains("this.Direct = AccountStatus.Active;");
        await Assert.That(code).Contains("this.AliasName = \"S\";");
        await Assert.That(code).Contains("this.Conditional = \"S\" == \"S\" ? 1 : 2;");
        await Assert.That(code).Contains("new global::DataLinq.Attributes.DefaultAttribute(\"S\", \"nameof(S)\")");
    }

    [Test]
    public async Task RemovingAnAliasDoesNotSwitchToAnUnrelatedNestedEnum()
    {
        var compilation = Compile(Imports + Database(), "using S = AliasTests.Status;\n" + Imports + Model("""
            [Column("original"), Default(S.Active)] public abstract S Original { get; }
            [Column("regenerated"), Default(Status.Active)] public abstract Status Regenerated { get; }
            """), """
            namespace AliasTests;
            public class Another { public enum Status { Active = 99 } }
            public enum Status { Active = 7 }
            """);
        var metadata = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("CustomerDb.DataLinqMetadata.cs", StringComparison.Ordinal)).ToString();
        await Assert.That(metadata.Split("(\"Active\", 7)").Length).IsEqualTo(3);
        await Assert.That(metadata).DoesNotContain("(\"Active\", 99)");
    }

    [Test]
    public async Task QualifiedAndAliasedEnumsInsideGenericTypesKeepTheirMemberMetadata()
    {
        var compilation = Compile(Imports + Database(), "using S = Domain.Container<int>.Status;\n" + Imports + Model("""
            [Column("original")] public abstract S Original { get; }
            [Column("direct")] public abstract Domain.Container<int>.Status Direct { get; }
            """), """
            namespace Domain;
            public class Container { public enum Status { Active = 99 } }
            public class Container<T> { public enum Status { Active = 7 } }
            """);
        var metadata = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("CustomerDb.DataLinqMetadata.cs", StringComparison.Ordinal)).ToString();
        await Assert.That(metadata.Split("(\"Active\", 7)").Length).IsEqualTo(3);
        await Assert.That(metadata).DoesNotContain("(\"Active\", 99)");
    }

    [Test]
    public async Task RegeneratedEnumNameAndItsAliasRemainDistinctFromPrimitiveKeywords()
    {
        var compilation = Compile(Imports + Database(), "using S = AliasTests.Byte;\n" + Imports + Model("""
            [Nullable, Column("state")] public abstract Byte? State { get; }
            [Nullable, Column("aliased")] public abstract S? Aliased { get; }
            [Nullable, Column("number")] public abstract byte? Number { get; }
            """), "namespace AliasTests; public enum Byte { Active = 7 }");
        await AssertGeneratedProperty(compilation, "Customer", "State", "AliasTests.Byte?", true);
        await AssertGeneratedProperty(compilation, "Customer", "Aliased", "AliasTests.Byte?", true);
        await AssertGeneratedProperty(compilation, "Customer", "Number", "byte?", true);
    }

    [Test]
    public async Task AliasedTimestampDefaultsBindToFrameworkTypesWhenLocalTypesShareTheirNames()
    {
        var compilation = Compile(Imports + Database(), """
            using Stamp = System.DateTime;
            using Day = System.DateOnly;
            using Clock = System.TimeOnly;

            """ + Imports + Model("""
            [Column("stamp"), DefaultCurrentTimestamp] public abstract Stamp ChangedAt { get; }
            [Column("day"), DefaultCurrentTimestamp] public abstract Day ChangedOn { get; }
            [Column("clock"), DefaultCurrentTimestamp] public abstract Clock ChangedTime { get; }
            """), """
            namespace AliasTests;
            public struct DateTime { }
            public struct DateOnly { }
            public struct TimeOnly { }
            """);

        await AssertGeneratedProperty(compilation, "Customer", "ChangedAt", "System.DateTime", false);
        await AssertGeneratedProperty(compilation, "Customer", "ChangedOn", "System.DateOnly", false);
        await AssertGeneratedProperty(compilation, "Customer", "ChangedTime", "System.TimeOnly", false);
    }

    [Test]
    public async Task AliasedNonFiniteDefaultsUseNamedFloatingPointConstants()
    {
        var compilation = Compile(Imports + Database(), """
            using D = System.Double;
            using F = System.Single;

            """ + Imports + Model("""
            [Column("dn"), Default(D.NaN)] public abstract double DoubleNaN { get; }
            [Column("dp"), Default(D.PositiveInfinity)] public abstract double DoublePositive { get; }
            [Column("dm"), Default(D.NegativeInfinity)] public abstract double DoubleNegative { get; }
            [Column("fn"), Default(F.NaN)] public abstract float SingleNaN { get; }
            [Column("fp"), Default(F.PositiveInfinity)] public abstract float SinglePositive { get; }
            [Column("fm"), Default(F.NegativeInfinity)] public abstract float SingleNegative { get; }
            """));
        var metadata = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("CustomerDb.DataLinqMetadata.cs", StringComparison.Ordinal)).ToString();
        foreach (var (type, alias) in new[] { ("Double", "D"), ("Single", "F") })
        foreach (var member in new[] { "NaN", "PositiveInfinity", "NegativeInfinity" })
            await Assert.That(metadata).Contains($"DefaultAttribute(global::System.{type}.{member}, \"{alias}.{member}\")");
    }

    [Test]
    public async Task NestedTypesAndAliasedArrayElementsKeepTheirDeclarationShape()
    {
        var compilation = Compile(Imports + Database(), """
            using Status = Domain.Account.Status;
            using Text = System.String;
            using States = Domain;

            """ + Imports + Model("""
            [Column("state"), Default(States::Account.Status.Active)] public abstract Status State { get; }
            [Column("values")] public abstract Text?[] Values { get; }
            """), """
            namespace Domain;
            public class Account { public enum Status { Active = 2 } }
            """);
        await AssertGeneratedProperty(compilation, "Customer", "State", "Domain.Account.Status", false);
        await AssertGeneratedProperty(compilation, "Customer", "Values", "string?[]", false);
    }

    [Test]
    public async Task NavigationsBindAcrossNamespacesWithOnlyAliasImports()
    {
        var db = "using Accounts; using Sales;\n" + Imports + Database("public DbRead<Order> Orders { get; } = new(source);");
        var customer = """
            using AliasTests;
            using Children = DataLinq.Instances.IImmutableRelation<Sales.Order>;

            """ + Imports.Replace("namespace AliasTests;", "namespace Accounts;") + Model("""
            [Relation("orders", "customer_id", "FK_customer")] public abstract Children Orders { get; }
            """);
        var order = """
            using AliasTests;
            using Parent = Accounts.Customer;

            """ + Imports.Replace("namespace AliasTests;", "namespace Sales;") + Model("""
            [Nullable, Column("customer_id"), ForeignKey("customers", "id", "FK_customer")]
            public abstract int? CustomerId { get; }
            [Relation("customers", "id", "FK_customer")] public abstract Parent? Customer { get; }
            """, "Order");

        var compilation = Compile(db, customer, order);
        var orders = compilation.GetTypeByMetadataName("Accounts.ImmutableCustomer")!.GetMembers("Orders")
            .OfType<IPropertySymbol>().Single();
        await Assert.That(orders.Type.ToDisplayString()).IsEqualTo("DataLinq.Instances.IImmutableRelation<Sales.Order>");
        var reference = compilation.GetTypeByMetadataName("Sales.ImmutableOrder")!.GetMembers("CustomerAsync")
            .OfType<IMethodSymbol>().Single();
        await Assert.That(reference.ReturnType.ToDisplayString()).IsEqualTo("System.Threading.Tasks.ValueTask<Accounts.Customer?>");
    }

    private Compilation Compile(params string[] sources)
    {
        var (compilation, diagnostics, _) = RunGeneratorWithDiagnostics(sources.Select((source, i) =>
            CSharpSyntaxTree.ParseText(source, path: GeneratorTestPaths.TestModel($"Model{i}.cs"))).ToArray());
        ThrowOnErrors(compilation, diagnostics);
        return compilation;
    }

    internal static void ThrowOnErrors(Compilation compilation, IEnumerable<Diagnostic> diagnostics)
    {
        var errors = diagnostics.Concat(compilation.GetDiagnostics())
            .Where(d => d.Severity == DiagnosticSeverity.Error || d.Id == "CS8669").ToArray();
        if (errors.Length != 0)
            throw new InvalidOperationException(string.Join("\n", errors.Select(error => error.ToString())));
    }

    internal static async Task AssertGeneratedProperty(Compilation compilation, string model, string name, string type, bool nullable)
    {
        var property = compilation.GetTypeByMetadataName($"AliasTests.Immutable{model}")!.GetMembers(name).OfType<IPropertySymbol>().Single();
        await Assert.That(property.Type.ToDisplayString()).IsEqualTo(type);
        var metadata = compilation.SyntaxTrees.Single(t => t.FilePath.EndsWith("CustomerDb.DataLinqMetadata.cs", StringComparison.Ordinal)).ToString();
        var draft = metadata.Split("new global::DataLinq.Core.Factories.MetadataValuePropertyDraft(")
            .Single(part => part.TrimStart().StartsWith($"\"{name}\",", StringComparison.Ordinal));
        await Assert.That(draft).Contains($"CsNullable = {(nullable ? "true" : "false")},");
    }
}
