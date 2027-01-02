using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DataLinq;
using DataLinq.Config;
using DataLinq.Core.Factories.Models;
using DataLinq.ErrorHandling;
using DataLinq.Metadata;
using DataLinq.SQLite;
using DataLinq.Tools;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Data.Sqlite;
using ThrowAway;
using ThrowAway.Extensions;

namespace DataLinq.Tests.Unit.Core;

public class ModelGeneratorModelDirectoryTests
{
    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task TypeConstants_RegenerateTwiceAndFresh(bool overwriteTypes)
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(Path.Combine(fixture.BasePath, "App.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(fixture.BasePath, "Limits.cs"),
            "namespace DataLinq.Tests.GeneratedModels; public abstract partial class Account { const int Max = 500 * 2; }");
        const string expression = "Type(length: Max, name: \"VARCHAR\", databaseType: DatabaseType.SQLite)";
        const string other = "Type(DatabaseType.MariaDB, \"varchar\", Max + 1)";
        var initial = File.ReadAllText(path);
        var textType = CSharpSyntaxTree.ParseText(initial).GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>()
            .Single(p => p.Identifier.ValueText == "DisplayName").AttributeLists.SelectMany(list => list.Attributes)
            .Single(a => a.Name.ToString() == "Type");
        File.WriteAllText(path, initial.Replace(textType.ToString(), $"{expression}, {other}"));
        for (var pass = 0; pass < 2; pass++)
        {
            var result = fixture.Generate(true, true, overwriteTypes);
            ThrowIfFailed(result);
            var contents = File.ReadAllText(path);
            await Assert.That(contents.Split(expression).Length).IsEqualTo(2);
            await Assert.That(contents.Split(other).Length).IsEqualTo(2);
            AssertRegeneratedModelsCompile(fixture, result.Value);
        }
        ThrowIfFailed(fixture.Generate(false, true));
        await Assert.That(File.ReadAllText(path)).DoesNotContain("Max");
    }

    [Test]
    [NotInParallel]
    [Arguments("length: 1000, name: \"VARCHAR\", databaseType: DatabaseType.SQLite")]
    [Arguments("DatabaseType.SQLite, \"VARCHAR\", 1000UL")]
    [Arguments("global::DataLinq.DatabaseType.SQLite, \"VARCHAR\", 1000U, 2U")]
    public async Task TypeConstants_SemanticallyBoundLiteralsFollowSchema(string arguments)
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var initial = File.ReadAllText(path);
        var textType = CSharpSyntaxTree.ParseText(initial).GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>()
            .Single(p => p.Identifier.ValueText == "DisplayName").AttributeLists.SelectMany(list => list.Attributes)
            .Single(a => a.Name.ToString() == "Type");
        File.WriteAllText(path, initial.Replace(textType.ToString(), $"Type({arguments})"));
        ThrowIfFailed(fixture.Generate(true, true));
        await Assert.That(File.ReadAllText(path)).IsEqualTo(initial);
    }

    [Test]
    [NotInParallel]
    [Arguments("", "const int Max = 1000;", "Max")]
    [Arguments("", "", "Missing.Max")]
    [Arguments("using Alias = DataLinq.Tests.GeneratedModels.Limits;", "", "Alias.Max")]
    [Arguments("using static DataLinq.Tests.GeneratedModels.Limits;", "", "Max")]
    public async Task TypeConstants_UnsafeRegenerationLeavesEveryFileUntouched(string import, string member, string expression)
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Limits.cs"),
            "namespace DataLinq.Tests.GeneratedModels; public static class Limits { public const int Max = 1000; }");
        File.WriteAllText(path, import + "\n" + File.ReadAllText(path)
            .Replace("[Column(\"display_name\")]", $"[Type(DatabaseType.MariaDB, \"varchar\", {expression}), Column(\"display_name\")]")
            .Replace("[PrimaryKey]", member + "\n[PrimaryKey]"));
        var before = Snapshot(fixture.ModelDirectory);
        var result = fixture.Generate(true, true);
        await Assert.That(result.HasFailed).IsTrue();
        var issue = DataLinqDiagnosticIssue.FromFailure(result.Failure).Single();
        await Assert.That(issue.Message).Contains("Account.DisplayName");
        await Assert.That(issue.SourceLocation!.Value.File.FullPath).IsEqualTo(path);
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_QualifiesAttributeEnumsShadowedByEnclosingAndPeerModels()
    {
        using var fixture = ModelGeneratorFixture.CreateWithSchema(
            """
            CREATE TABLE database_type (id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES database_type(id));
            CREATE TABLE account (id INTEGER PRIMARY KEY, owner_id INTEGER REFERENCES database_type(id));
            """);
        var initial = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(initial);
        foreach (var file in new[] { "DatabaseType.cs", "Account.cs" })
        {
            var source = File.ReadAllText(Path.Combine(fixture.ModelDirectory, file));
            await Assert.That(source).Contains("[Type(global::DataLinq.DatabaseType.SQLite,");
            await Assert.That(source).Contains("ReferentialAction.NoAction");
        }
        AssertRegeneratedModelsCompile(fixture, initial.Value);

        var snapshot = Snapshot(fixture.ModelDirectory);
        var regenerated = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(regenerated);
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(snapshot);
        AssertRegeneratedModelsCompile(fixture, regenerated.Value);
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_QualifiesAttributeEnumsShadowedByModelProperties()
    {
        using var fixture = ModelGeneratorFixture.CreateWithSchema(
            """
            CREATE TABLE account (
                id INTEGER PRIMARY KEY,
                database_type_id INTEGER REFERENCES account(id),
                referential_action_id INTEGER REFERENCES account(id),
                index_type TEXT
            );
            CREATE INDEX ix_account_type ON account(index_type);
            """);
        var initial = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(initial);
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(path);
        await Assert.That(source).Contains("[Type(global::DataLinq.DatabaseType.SQLite,");
        await Assert.That(source).Contains("global::DataLinq.Attributes.ReferentialAction.NoAction");
        await Assert.That(source).Contains("[Index(\"ix_account_type\", IndexCharacteristic.");
        await Assert.That(source).Contains("global::DataLinq.Attributes.IndexType.");
        AssertRegeneratedModelsCompile(fixture, initial.Value);

        var regenerated = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(regenerated);
        await Assert.That(File.ReadAllText(path)).IsEqualTo(source);
        AssertRegeneratedModelsCompile(fixture, regenerated.Value);
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_QualifiesCompositeIndexEnumsShadowedByNavigations()
    {
        using var fixture = ModelGeneratorFixture.CreateWithSchema(
            """
            CREATE TABLE account (
                id INTEGER PRIMARY KEY,
                index_type_id INTEGER REFERENCES account(id),
                index_characteristic_id INTEGER REFERENCES account(id)
            );
            CREATE INDEX ix_types ON account(index_type_id, index_characteristic_id);
            """);
        var initial = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(initial);
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(path);
        await Assert.That(source).Contains(
            "[Index(\"ix_types\", global::DataLinq.Attributes.IndexCharacteristic.Simple, global::DataLinq.Attributes.IndexType.BTREE,");
        AssertRegeneratedModelsCompile(fixture, initial.Value);

        var regenerated = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(regenerated);
        await Assert.That(File.ReadAllText(path)).IsEqualTo(source);
        AssertRegeneratedModelsCompile(fixture, regenerated.Value);
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_QualifiesCacheLimitEnumShadowedByPreservedDatabaseProperty()
    {
        using var fixture = ModelGeneratorFixture.Create();
        var initial = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(initial);
        var path = Path.Combine(fixture.ModelDirectory, "AppDb.cs");
        var property = initial.Value.TableModels.Single().CsPropertyName;
        var edited = File.ReadAllText(path)
            .Replace($"DbRead<Account> {property} ", "DbRead<Account> CacheLimitType ")
            .Replace("[Database(", "[CacheLimit(global::DataLinq.Attributes.CacheLimitType.Rows, 100)]\n[Database(");
        File.WriteAllText(path, edited);

        var regenerated = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(regenerated);
        var source = File.ReadAllText(path);
        await Assert.That(source).Contains("DbRead<Account> CacheLimitType ");
        await Assert.That(source).Contains("[CacheLimit(global::DataLinq.Attributes.CacheLimitType.Rows, 100)]");
        AssertRegeneratedModelsCompile(fixture, regenerated.Value);

        var repeated = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(repeated);
        await Assert.That(File.ReadAllText(path)).IsEqualTo(source);
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_ModelDirectoryMissing_WritesGeneratedFiles()
    {
        using var fixture = ModelGeneratorFixture.Create();

        var result = fixture.Generate(readExistingModels: true);

        ThrowIfFailed(result);
        await Assert.That(File.Exists(Path.Combine(fixture.ModelDirectory, "AppDb.cs"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(fixture.ModelDirectory, "Account.cs"))).IsTrue();
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_Fresh_IgnoresInvalidExistingModelFiles()
    {
        using var fixture = ModelGeneratorFixture.Create();
        Directory.CreateDirectory(fixture.ModelDirectory);
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Broken.cs"), "this is not valid csharp");

        var result = fixture.Generate(readExistingModels: false);

        ThrowIfFailed(result);
        await Assert.That(File.Exists(Path.Combine(fixture.ModelDirectory, "Account.cs"))).IsTrue();
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_ReadExistingModelFiles_FailsOnInvalidExistingModelFiles()
    {
        using var fixture = ModelGeneratorFixture.Create();
        Directory.CreateDirectory(fixture.ModelDirectory);
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Broken.cs"), "this is not valid csharp");

        var result = fixture.Generate(readExistingModels: true);

        await Assert.That(result.HasFailed).IsTrue();
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_ReadExistingModelFiles_PreservesSupportedNamesAndTypes()
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(readExistingModels: false));

        var databaseFile = Path.Combine(fixture.ModelDirectory, "AppDb.cs");
        File.WriteAllText(
            databaseFile,
            File.ReadAllText(databaseFile)
                .Replace("DbRead<Account>", "DbRead<AccountRecord>"));

        var accountFile = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(
            accountFile,
            File.ReadAllText(accountFile)
                .Replace("class Account(", "class AccountRecord(")
                .Replace("Immutable<Account,", "Immutable<AccountRecord,")
                .Replace("public abstract string DisplayName { get; }", "public abstract AccountDisplayName Name { get; }"));

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        var regeneratedPath = Path.Combine(fixture.ModelDirectory, "AccountRecord.cs");
        await Assert.That(File.Exists(regeneratedPath)).IsTrue();
        var regenerated = File.ReadAllText(regeneratedPath);
        await Assert.That(regenerated).Contains("public abstract partial class AccountRecord(");
        await Assert.That(regenerated).Contains("[Column(\"display_name\")]");
        await Assert.That(regenerated).Contains("public abstract AccountDisplayName Name { get; }");
    }

    [Test]
    [NotInParallel]
    [Arguments("using S = System.String;", "nameof(S)", "S", "\"S\"")]
    [Arguments("using Text = System.String;", "Text", "Text", "string")]
    [Arguments("using Bcl = System;", "Bcl.String", "Bcl", "string")]
    [Arguments("using Bcl = System;", "Bcl::String", "Bcl", "string")]
    [Arguments("global using Field = byte[];", "Field", "Field", "byte[]")]
    [Arguments("using Element = System.Byte;", "Element[]", "Element", "byte[]")]
    [Arguments("using S = DataLinq.Tests.GeneratedModels.AccountStatus;", "S.Active", "S", "global::DataLinq.Tests.GeneratedModels.AccountStatus.Active")]
    [Arguments("global using S = DataLinq.Tests.GeneratedModels.AccountStatus;", "S.Active", "S", "global::DataLinq.Tests.GeneratedModels.AccountStatus.Active")]
    public async Task ReadExistingAliasesFailAtTheUseBeforeOverwritingFiles(string import, string use, string alias, string target)
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(account);
        if (import.StartsWith("global ", StringComparison.Ordinal))
            File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Aliases.cs"), import);
        else
            source = import + Environment.NewLine + source;

        source = use switch
        {
            "S.Active" => AddEnumDefault(fixture, source, use),
            "nameof(S)" => source.Replace("[Column(\"display_name\")]", $"[Default({use}), Column(\"display_name\")]"),
            _ => source.Replace("string DisplayName", $"{use} DisplayName")
        };
        File.WriteAllText(account, source);
        var before = Snapshot(fixture.ModelDirectory);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
        var issue = DataLinqDiagnosticIssue.FromFailure(result.Failure).Single();
        await Assert.That(issue.FailureType).IsEqualTo(DLFailureType.InvalidModel);
        await Assert.That(issue.Message).Contains(use == "S.Active" ? "Account.Status" : "Account.DisplayName");
        await Assert.That(issue.Message).Contains($"alias '{alias}'");
        await Assert.That(issue.Message).Contains($"Use '{target}' directly");
        var location = issue.SourceLocation!.Value;
        await Assert.That(location.File.FullPath).IsEqualTo(account);
        var span = location.Span!.Value;
        await Assert.That(source.Substring(span.Start, span.Length)).IsEqualTo(use);
        await Assert.That(span.Start).IsEqualTo(source.LastIndexOf(use, StringComparison.Ordinal));
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SuggestedEnumEditPreservesDeclarationAndValueOnOverwrite(bool nested)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var target = nested ? "Account.Status" : "Status";
        const string declaration = "public enum Status { Active = 7 }";
        var source = $"using S = DataLinq.Tests.GeneratedModels.{target};\n" + File.ReadAllText(account)
            .Replace("int? DisplayName { get; }", "S? DisplayName { get; }" + (nested ? "\n" + declaration : ""));
        if (!nested)
            source = InsertInNamespace(source, declaration);
        File.WriteAllText(account, source);
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Other.cs"),
            "namespace DataLinq.Tests.GeneratedModels; public class Other { public enum Status { Active = 99 } }");

        await ApplySuggestion(fixture, account, "S?");
        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        var regenerated = File.ReadAllText(account);
        await Assert.That(regenerated).Contains("public enum Status");
        await Assert.That(regenerated).Contains("Active = 7");
        var property = result.Value.TableModels.Single().Model.ValueProperties["DisplayName"];
        await Assert.That(property.EnumProperty!.Value.DeclaredInClass).IsEqualTo(nested);
        await Assert.That(property.CsNullable).IsTrue();
        AssertRegeneratedModelsCompile(fixture, result.Value);
    }

    [Test]
    [NotInParallel]
    [Arguments(true, "_Parent", "Parent")]
    [Arguments(true, "_AccountRelation", "Parent")]
    [Arguments(false, "_Parent", "ParentRelation")]
    public async Task NestedEnumAllowsOnlyExistingNavigationToHideItWithABackingField(bool existing, string enumName, string navigation)
    {
        const string parent = "parent_id INTEGER REFERENCES account(id)";
        using var fixture = ModelGeneratorFixture.CreateWithColumns("status_code INTEGER" + (existing ? ", " + parent : ""));
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(account, File.ReadAllText(account).Replace("int? StatusCode { get; }",
            $"{enumName}? StatusCode {{ get; }}\npublic enum {enumName} {{ Active = 7 }}"));
        if (!existing)
            fixture.AddColumn(parent);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        var regenerated = File.ReadAllText(account);
        await Assert.That(regenerated).Contains($"public enum {enumName}");
        await Assert.That(regenerated).Contains($"Account? {navigation} {{ get; }}");
        await Assert.That(regenerated).Contains("IImmutableRelation<Account> AccountRelation { get; }");
        AssertRegeneratedModelsCompile(fixture, result.Value, checkHidingWarnings: true);
    }

    [Test]
    [NotInParallel]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task OverwriteDeclaresSharedEnumOnceAndKeepsBothColumnMappings(bool nested, bool useAlias)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("current_state INTEGER, previous_state INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var target = nested ? "DataLinq.Tests.GeneratedModels.Account.Status" : "DataLinq.Tests.GeneratedModels.Status";
        var previousType = useAlias ? "S" : target;
        const string declaration = "public enum Status { Active = 7 }";
        var source = File.ReadAllText(account)
            .Replace("int? CurrentState { get; }", "Status? CurrentState { get; }" + (nested ? "\n" + declaration : ""))
            .Replace("int? PreviousState", $"{previousType}? PreviousState");
        if (!nested)
            source = InsertInNamespace(source, declaration);
        if (useAlias)
            source = $"using S = {target};\n" + source;
        File.WriteAllText(account, source);
        if (useAlias)
            await ApplySuggestion(fixture, account, "S?");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        var regenerated = CSharpSyntaxTree.ParseText(File.ReadAllText(account)).GetRoot();
        var status = regenerated.DescendantNodes().OfType<EnumDeclarationSyntax>().Single();
        await Assert.That(status.Identifier.ValueText).IsEqualTo("Status");
        await Assert.That(status.Parent is ClassDeclarationSyntax).IsEqualTo(nested);
        await Assert.That(status.Members.Single().ToString()).IsEqualTo("Active = 7");

        var reread = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("AppDb", [fixture.ModelDirectory]).ValueOrException().Single();
        var properties = reread.TableModels.Single().Model.ValueProperties;
        foreach (var name in new[] { "CurrentState", "PreviousState" })
        {
            var property = properties[name];
            await Assert.That(property.CsType.Name).IsEqualTo("Status");
            await Assert.That(property.CsNullable).IsTrue();
            var metadata = property.EnumProperty!.Value;
            await Assert.That(metadata.DeclaredInModelFile).IsTrue();
            await Assert.That(metadata.DeclaredInClass).IsEqualTo(nested);
            await Assert.That(metadata.CsEnumValues.Single()).IsEqualTo(("Active", 7));
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OverwriteSplitsModelsSharingOneNamespaceEnumWithoutDuplicatingIt(bool useAlias)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("current_state INTEGER",
            "CREATE TABLE profile (id INTEGER PRIMARY KEY, previous_state INTEGER);");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var profile = Path.Combine(fixture.ModelDirectory, "Profile.cs");
        const string target = "DataLinq.Tests.GeneratedModels.Status";
        var profileClass = CSharpSyntaxTree.ParseText(File.ReadAllText(profile)).GetRoot()
            .DescendantNodes().OfType<ClassDeclarationSyntax>().Single().ToString()
            .Replace("int? PreviousState", useAlias ? "S? PreviousState" : $"{target}? PreviousState");
        var source = File.ReadAllText(account).Replace("int? CurrentState", "Status? CurrentState");
        source = InsertInNamespace(source, "public enum Status { Active = 7 }\n" + profileClass);
        File.Delete(profile);
        File.WriteAllText(account, useAlias ? $"using S = {target};\n" + source : source);
        if (useAlias)
            await ApplySuggestion(fixture, account, "S?");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        var firstWrite = Snapshot(fixture.ModelDirectory);
        var second = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(second);
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(firstWrite);
        foreach (var table in second.Value.TableModels)
        {
            var state = table.Model.ValueProperties.Values.Single(p => p.PropertyName.EndsWith("State", StringComparison.Ordinal));
            await Assert.That(state.CsNullable).IsTrue();
            await Assert.That(state.EnumProperty!.Value.CsEnumValues.Single()).IsEqualTo(("Active", 7));
        }
    }

    [Test]
    [NotInParallel]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task OverwriteKeepsSameNamedEnumsInTheirDeclaringScopes(bool useAlias, bool separateFile)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("current_state INTEGER",
            "CREATE TABLE profile (id INTEGER PRIMARY KEY, previous_state INTEGER);");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var profile = Path.Combine(fixture.ModelDirectory, "Profile.cs");
        var profileClass = CSharpSyntaxTree.ParseText(File.ReadAllText(profile)).GetRoot()
            .DescendantNodes().OfType<ClassDeclarationSyntax>().Single().ToString()
            .Replace("int? PreviousState { get; }", "Status? PreviousState { get; }\npublic enum Status { Active = 99 }");
        const string declaration = "public enum Status { Active = 7 }";
        const string modelNamespace = "DataLinq.Tests.GeneratedModels";
        var statusFile = separateFile ? Path.Combine(fixture.ModelDirectory, "Status.cs") : account;
        if (separateFile)
            File.WriteAllText(statusFile, $"namespace {modelNamespace}; {declaration}");
        var source = File.ReadAllText(account).Replace("int? CurrentState { get; }",
            "Status? CurrentState { get; }" + (separateFile ? "" : "\n" + declaration));
        File.Delete(profile);
        if (useAlias)
        {
            var target = separateFile ? "Status" : "Account.Status";
            source = $"using S = {modelNamespace}.{target};\n" + source.Replace("Status? CurrentState", "S? CurrentState");
        }
        File.WriteAllText(account, InsertInNamespace(source, profileClass));
        if (useAlias)
            await ApplySuggestion(fixture, account, "S?");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        await Assert.That(File.ReadAllText(statusFile)).Contains("Active = 7");
        await Assert.That(File.ReadAllText(profile)).Contains("Active = 99");
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SuggestedExternalEnumEditPreservesEnumMetadataAndSqlDefault(bool aliasType)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = "using S = DataLinq.Tests.GeneratedModels.Status;\n" + File.ReadAllText(account)
            .Replace("int? DisplayName", aliasType ? "S? DisplayName" : "Status? DisplayName")
            .Replace("[Column(\"display_name\")]", "[Default(S.Active), Column(\"display_name\")]");
        File.WriteAllText(account, source);
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Status.cs"),
            "namespace DataLinq.Tests.GeneratedModels; public enum Status { Active = 7 }");
        if (aliasType)
            await ApplySuggestion(fixture, account, "S?");
        await ApplySuggestion(fixture, account, "S.Active");

        var database = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("AppDb", [fixture.ModelDirectory]).ValueOrException().Single();
        var state = database.TableModels.Single().Model.ValueProperties["DisplayName"];
        await Assert.That(state.EnumProperty.HasValue).IsTrue();
        await Assert.That(new SqlFromSQLiteFactory().GetDefaultValue(state.Column)).IsEqualTo("7");
        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
    }

    [Test]
    [NotInParallel]
    public async Task SuggestedEnumEditsKeepTheOriginalNamespaceWhenShadowedAtTheProperty()
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = "using Catalog;\nusing S = Catalog.Status;\n" + File.ReadAllText(account)
            .Replace("int? DisplayName", "S? DisplayName")
            .Replace("[Column(\"display_name\")]", "[Default(S.Active), Column(\"display_name\")]");
        File.WriteAllText(account, source);
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Status.cs"), """
            namespace Catalog { public enum Status { Active = 7 } }
            namespace DataLinq.Tests.GeneratedModels.Catalog { public enum Status { Active = 99 } }
            """);
        await ApplySuggestion(fixture, account, "S?");
        await ApplySuggestion(fixture, account, "S.Active");

        var database = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("AppDb", [fixture.ModelDirectory]).ValueOrException().Single();
        var state = database.TableModels.Single().Model.ValueProperties["DisplayName"];
        await Assert.That(state.GetDefaultAttribute()!.Value).IsEqualTo(7);
        await Assert.That(state.CsType.Namespace).IsEqualTo("Catalog");
        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
    }

    [Test]
    [NotInParallel]
    [Arguments("using Text = System.String;", "Text?", "string?")]
    [Arguments("using Binary = System.Byte[];", "Binary?", "byte[]?")]
    public async Task SuggestedReferenceTypeKeepsNullableAnnotation(string import, string use, string expected)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "TEXT");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = import + "\n" + File.ReadAllText(account).Replace("string? DisplayName", $"{use} DisplayName");
        File.WriteAllText(account, source);
        var suggested = await ApplySuggestion(fixture, account, use);
        await Assert.That(suggested).IsEqualTo(expected);
    }

    [Test]
    [NotInParallel]
    [Arguments("DateTime", "DefaultCurrentTimestamp", "CURRENT_TIMESTAMP")]
    [Arguments("DateTimeOffset", "DefaultCurrentTimestamp", "CURRENT_TIMESTAMP")]
    [Arguments("DateOnly", "DefaultCurrentTimestamp", "CURRENT_DATE")]
    [Arguments("TimeOnly", "DefaultCurrentTimestamp", "CURRENT_TIME")]
    [Arguments("DateTime", "DefaultDateTime(\"1970-01-01T00:00:00.1234567\")", "1970-01-01 00:00:00.1234567")]
    [Arguments("DateTimeOffset", "DefaultDateTimeOffset(\"2020-02-03T04:05:06.7654321+05:30\")", "2020-02-03 04:05:06.7654321+05:30")]
    [Arguments("TimeSpan", "DefaultTimeSpan(\"-1.01:00:00.1234567\")", "-1.01:00:00.1234567")]
    public async Task SuggestedTemporalTypePreservesDefaults(string type, string attribute, string expected)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "TEXT");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = InsertInNamespace(File.ReadAllText(account), $"using T = {type};")
            .Replace("string? DisplayName", "T? DisplayName")
            .Replace("[Column(\"display_name\")]", $"[{attribute}, Column(\"display_name\")]");
        File.WriteAllText(account, source);
        var suggestion = await ApplySuggestion(fixture, account, "T?");

        var edited = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("AppDb", [fixture.ModelDirectory]).ValueOrException().Single();
        AssertRegeneratedModelsCompile(fixture, edited);
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = new SqlFromSQLiteFactory().GetCreateTables(edited, true).ValueOrException().Text;
        command.ExecuteNonQuery();
        if (attribute == "DefaultCurrentTimestamp")
            await Assert.That(command.CommandText).Contains($"DEFAULT {expected}");
        command.CommandText = "INSERT INTO account DEFAULT VALUES; SELECT display_name FROM account;";
        var stored = command.ExecuteScalar();
        await Assert.That(stored).IsTypeOf<string>();
        if (attribute != "DefaultCurrentTimestamp")
            await Assert.That(stored).IsEqualTo(expected);
        await Assert.That(suggestion).IsEqualTo(type + "?");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
    }

    [Test]
    [NotInParallel]
    [Arguments("System.DateTime", "T?", "public struct DateTime { }")]
    [Arguments("Catalog.Id", "T?", "namespace Catalog { public struct Id { } }")]
    [Arguments("Catalog.Id", "T[]", "namespace Catalog { public struct Id { } }")]
    [Arguments("Catalog.Id", "System.Collections.Generic.List<T>", "namespace Catalog { public struct Id { } }")]
    public async Task ShadowedOrUnresolvedAliasTargetDoesNotSuggestALocalNamesake(string target, string use, string local)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        // The global Catalog.Id is supplied by the consumer, outside the scanned files.
        // Roslyn can still describe the array, nullable or generic wrapper.
        var source = $"using T = global::{target};\n" + File.ReadAllText(account)
            .Replace("int? DisplayName", $"{use} DisplayName");
        File.WriteAllText(account, InsertInNamespace(source, local));
        var before = Snapshot(fixture.ModelDirectory);
        var rejected = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        await Assert.That(rejected.HasFailed).IsTrue();
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
        var issue = DataLinqDiagnosticIssue.FromFailure(rejected.Failure).Single();
        await Assert.That(issue.Message).Contains("Write the property type without aliases");
        await Assert.That(issue.Message).DoesNotContain("Use '");
    }

    [Test]
    [NotInParallel]
    [Arguments("string?[]", "T", "", null)]
    [Arguments("int?[]", "T?", "", null)]
    [Arguments("DataLinq.Tests.GeneratedModels.@enum", "T?", "public enum @enum { Active = 7 }", null)]
    [Arguments("DataLinq.Tests.GeneratedModels.Status", "T?", "public enum Status { @default = 7 }", null)]
    [Arguments("DataLinq.Tests.GeneratedModels.@enum", "@enum?", "public enum @enum { Active = 7 }", "T.Active")]
    [Arguments("DataLinq.Tests.GeneratedModels.Status", "Status?", "public enum Status { @default = 7 }", "T.@default")]
    public async Task UnsupportedAliasSpellingsAreNotSuggested(string target, string use, string declaration, string? expression)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = $"using T = {target};\n" + File.ReadAllText(account)
            .Replace("int? DisplayName", $"{use} DisplayName");
        if (expression != null)
            source = source.Replace("[Column(\"display_name\")]", $"[Default({expression}), Column(\"display_name\")]");
        File.WriteAllText(account, InsertInNamespace(source, declaration));
        var before = Snapshot(fixture.ModelDirectory);

        var rejected = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(rejected.HasFailed).IsTrue();
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
        var issue = DataLinqDiagnosticIssue.FromFailure(rejected.Failure).Single();
        var span = issue.SourceLocation!.Value.Span!.Value;
        await Assert.That(File.ReadAllText(account).Substring(span.Start, span.Length)).IsEqualTo(expression ?? use);
        await Assert.That(issue.Message).Contains("uses alias 'T'");
        await Assert.That(issue.Message).DoesNotContain("Use '");
    }

    [Test]
    [NotInParallel]
    public async Task SuggestedStringTypeKeepsQuotedSqlDefault()
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = "using Text = System.String;\n" + File.ReadAllText(account)
            .Replace("string DisplayName", "Text DisplayName")
            .Replace("[Column(\"display_name\")]", "[Default(\"Ada Lovelace\"), Column(\"display_name\")]");
        File.WriteAllText(account, source);
        await ApplySuggestion(fixture, account, "Text");
        var database = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("AppDb", [fixture.ModelDirectory]).ValueOrException().Single();
        var state = database.TableModels.Single().Model.ValueProperties["DisplayName"];
        await Assert.That(new SqlFromSQLiteFactory().GetDefaultValue(state.Column)).IsEqualTo("'Ada Lovelace'");
    }

    [Test]
    [NotInParallel]
    public async Task RepeatedOverwriteDoesNotTurnAUserEnumNamedByteIntoAPrimitive()
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = "using S = DataLinq.Tests.GeneratedModels.Byte;\n" + File.ReadAllText(account)
            .Replace("int? DisplayName", "S? DisplayName");
        File.WriteAllText(account, InsertInNamespace(source, "public enum Byte { Active = 7 }"));
        await ApplySuggestion(fixture, account, "S?");

        for (var pass = 0; pass < 2; pass++)
        {
            var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
            ThrowIfFailed(result);
            await Assert.That(File.ReadAllText(account)).Contains("public enum Byte");
            await Assert.That(result.Value.TableModels.Single().Model.ValueProperties["DisplayName"].EnumProperty.HasValue).IsTrue();
            AssertRegeneratedModelsCompile(fixture, result.Value);
        }
    }

    [Test]
    [NotInParallel]
    public async Task UnresolvedQualifiedTypeCannotOverwriteALocalEnumOfTheSameName()
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(account).Replace("int? DisplayName", "Other.Status? DisplayName");
        File.WriteAllText(account, InsertInNamespace(source, "public enum Status { Active = 7 }"));
        var before = Snapshot(fixture.ModelDirectory);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
        var issue = DataLinqDiagnosticIssue.FromFailure(result.Failure).Single();
        await Assert.That(issue.Message).Contains("Other.Status");
        await Assert.That(issue.Message).Contains("Account.DisplayName");
    }

    private static string InsertInNamespace(string source, string declaration) =>
        source.Insert(source.IndexOf('{') + 1, $"\n{declaration}\n");

    [Test]
    [NotInParallel]
    public async Task AmbiguousNullableAliasDoesNotSuggestFrameworkShorthand()
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = "using System;\nusing CustomTypes;\n" + File.ReadAllText(account).Replace("int? DisplayName", "Maybe DisplayName");
        File.WriteAllText(account, InsertInNamespace(source, "using Maybe = Nullable<int>;"));
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "CustomTypes.cs"),
            "namespace CustomTypes; public struct Nullable<T> { }");
        var before = Snapshot(fixture.ModelDirectory);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
        var issue = DataLinqDiagnosticIssue.FromFailure(result.Failure).Single();
        await Assert.That(issue.Message).Contains("Write the property type without aliases");
        await Assert.That(issue.Message).DoesNotContain("Use '");
    }

    [Test]
    [NotInParallel]
    [Arguments("(I)1.9")]
    [Arguments("I.MaxValue")]
    [Arguments("(I)(1 + 1)")]
    [Arguments("nameof(I) == \"I\" ? 1 : 2")]
    public async Task UnsupportedDefaultExpressionsOmitTheAliasSuggestion(string expression)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = "using I = System.Int32;\n" + File.ReadAllText(account)
            .Replace("[Column(\"display_name\")]", $"[Default({expression}), Column(\"display_name\")]");
        File.WriteAllText(account, source);
        var before = Snapshot(fixture.ModelDirectory);

        var rejected = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        await Assert.That(rejected.HasFailed).IsTrue();
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
        var issue = DataLinqDiagnosticIssue.FromFailure(rejected.Failure).Single();
        await Assert.That(issue.Message).Contains("Write the default without aliases");
        await Assert.That(issue.Message).DoesNotContain("Use '");
    }

    [Test]
    [NotInParallel]
    [Arguments("using Maybe = System.Nullable<int>;", "Maybe", "int?", false)]
    [Arguments("using Maybe = Nullable<int>;", "Maybe", "int?", true)]
    [Arguments("using Maybe = global::System.Nullable<System.Int32>;", "Maybe", "int?", false)]
    [Arguments("using I = System.Int32;", "(I)1", "(int)1", false)]
    [Arguments("using Bcl = System;", "(Bcl::Int32)1", "(int)1", false)]
    public async Task SuggestedAliasEditRegeneratesCompilesAndExecutes(string import, string use, string expected, bool insideNamespace)
    {
        using var fixture = ModelGeneratorFixture.Create(displayNameType: "INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(account);
        source = insideNamespace
            ? "using System;\n" + InsertInNamespace(source, import)
            : import + Environment.NewLine + source;
        var isCast = use.StartsWith('(');
        source = isCast
            ? source.Replace("[Column(\"display_name\")]", $"[Default({use}), Column(\"display_name\")]")
            : source.Replace("int? DisplayName", $"{use} DisplayName");
        File.WriteAllText(account, source);

        var suggestion = await ApplySuggestion(fixture, account, use);
        await Assert.That(suggestion).IsEqualTo(expected);

        // Read the edited model before regeneration takes primitive defaults from the database.
        var edited = new MetadataFromFileFactory(new MetadataFromFileFactoryOptions())
            .ReadFiles("AppDb", [fixture.ModelDirectory]).ValueOrException().Single();
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = new SqlFromSQLiteFactory().GetCreateTables(edited, true).ValueOrException().Text;
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO account DEFAULT VALUES; SELECT display_name FROM account;";
        var stored = command.ExecuteScalar();
        if (isCast)
            await Assert.That(stored).IsEqualTo(1L);
        else
            await Assert.That(stored).IsEqualTo(DBNull.Value);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
    }

    private static async Task<string> ApplySuggestion(ModelGeneratorFixture fixture, string account, string use)
    {
        var source = File.ReadAllText(account);
        var rejected = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        await Assert.That(rejected.HasFailed).IsTrue();
        var issue = DataLinqDiagnosticIssue.FromFailure(rejected.Failure).Single();
        var span = issue.SourceLocation!.Value.Span!.Value;
        await Assert.That(source.Substring(span.Start, span.Length)).IsEqualTo(use);
        await Assert.That(issue.Message).Contains("Use '");
        var suggestion = issue.Message.Split("Use '").Last().Split("' directly").First();
        File.WriteAllText(account, source.Remove(span.Start, span.Length).Insert(span.Start, suggestion));
        return suggestion;
    }

    [Test]
    [NotInParallel]
    [Arguments(false)]
    [Arguments(true)]
    public async Task NestedEnumShadowsFileAliasInPropertyAndDefault(bool separateFile)
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        const string nested = "public enum Status { Active = 1 }";
        var source = File.ReadAllText(account)
            .Replace("string DisplayName { get; }", "Status State { get; }" + (separateFile ? "" : "\n" + nested))
            .Replace("[Column(\"display_name\")]", "[Default(Status.Active), Column(\"display_name\")]");
        File.WriteAllText(account, "using Status = System.Int32;\n" + source);
        if (separateFile)
            File.WriteAllText(Path.Combine(fixture.ModelDirectory, "Account.Status.cs"),
                $"namespace DataLinq.Tests.GeneratedModels; public partial class Account {{ {nested} }}");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        var regenerated = File.ReadAllText(account);
        await Assert.That(regenerated.Contains("enum Status", StringComparison.Ordinal)).IsEqualTo(!separateFile);
        await Assert.That(regenerated).Contains("Status State");
        await Assert.That(regenerated).Contains("Default(Status.Active)");
    }

    [Test]
    [NotInParallel]
    public async Task DirectDefaultRegeneratesAndCompilesWithUnusedAndOutOfScopeAliases()
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = AddEnumDefault(fixture, File.ReadAllText(account), "AccountStatus.Active");
        File.WriteAllText(account, "using Unused = System.String;\nusing Active = System.Int32;\n" + source +
            "\nnamespace Other { using AccountStatus = System.String; }");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        var regenerated = File.ReadAllText(account);
        await Assert.That(regenerated).Contains("Default(AccountStatus.Active)");
        await Assert.That(regenerated).DoesNotContain("using System.String;");
        AssertRegeneratedModelsCompile(fixture, result.Value);
    }

    [Test]
    [NotInParallel]
    [Arguments("AccountRelation", "AccountRelation.Active", "Parent", "AccountRelation2")]
    [Arguments("Parent", "Parent.Active", "ParentRelation", "AccountRelation")]
    [Arguments("Parent", "(Parent.Active)", "ParentRelation", "AccountRelation")]
    [Arguments("AccountRelation", "AccountRelation /* keep */.Active", "Parent", "AccountRelation2")]
    [Arguments("Status", "Tests.GeneratedModels.Status.Active", "TestsRelation", "AccountRelation")]
    [Arguments("ParentAsync", "ParentAsync.Active", "ParentRelation", "AccountRelation")]
    [Arguments("DataLinqRelation_Parent", "DataLinqRelation_Parent.Active", "ParentRelation", "AccountRelation")]
    [Arguments("Parent", "global::DataLinq.Tests.GeneratedModels.Parent.Active", "Parent", "AccountRelation")]
    [Arguments("Parent", "", "Parent", "AccountRelation")]
    public async Task NewSelfReferenceAvoidsShadowingUnqualifiedEnumDefaults(
        string enumName, string expression, string parent, string reverse)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("code INTEGER");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, enumName + ".cs"),
            $"namespace DataLinq.Tests.GeneratedModels; public enum {enumName} {{ Active = 7 }}");
        var source = File.ReadAllText(account).Replace("int? Code", $"{enumName}? Code");
        if (expression.Length != 0)
            source = source.Replace("[Column(\"code\")]", $"[Default({expression}), Column(\"code\")]");
        File.WriteAllText(account, source);
        var column = enumName == "Status" ? "tests_id" : "parent_id";
        fixture.AddColumn($"{column} INTEGER REFERENCES account(id)");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        var regenerated = File.ReadAllText(account);
        await Assert.That(regenerated).Contains($"{enumName}? Code {{ get; }}");
        if (expression.Length != 0)
            await Assert.That(regenerated).Contains($"Default({expression})");
        await Assert.That(regenerated).Contains($"Account? {parent} {{ get; }}");
        await Assert.That(regenerated).Contains($"IImmutableRelation<Account> {reverse} {{ get; }}");
        AssertRegeneratedModelsCompile(fixture, result.Value);

        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        await Assert.That(File.ReadAllText(account)).IsEqualTo(regenerated);
    }

    [Test]
    [NotInParallel]
    [Arguments(7, "AccountRelation.Active", "AccountRelation2")]
    [Arguments(8, "(AccountRelation)8", "AccountRelation")]
    public async Task NewSelfReferenceRespectsSynthesizedEnumDefault(
        int value, string expression, string reverse)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("code INTEGER");
        var account = MigrateAccountWithEnumDefault(fixture, value);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        var regenerated = File.ReadAllText(account);
        await Assert.That(regenerated).Contains($"[Default({expression})]");
        await Assert.That(regenerated).Contains($"IImmutableRelation<Account> {reverse} {{ get; }}");
        AssertRegeneratedModelsCompile(fixture, result.Value);

        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        await Assert.That(File.ReadAllText(account)).IsEqualTo(regenerated);
    }

    [Test]
    [NotInParallel]
    public async Task PreservedSelfReferenceShadowingNewEnumDefaultFailsBeforeWriting()
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("code INTEGER, parent_id INTEGER REFERENCES account(id)");
        MigrateAccountWithEnumDefault(fixture, 7);
        var before = Snapshot(fixture.ModelDirectory);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.TryUnwrap(out _, out var failure)).IsFalse();
        await Assert.That(failure.Message).Contains("Account.AccountRelation");
        await Assert.That(failure.Message).Contains("enum used in a default");
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
    }

    private static string MigrateAccountWithEnumDefault(ModelGeneratorFixture fixture, int value)
    {
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "AccountRelation.cs"),
            "namespace DataLinq.Tests.GeneratedModels; public enum AccountRelation { Active = 7 }");
        File.WriteAllText(account, File.ReadAllText(account).Replace("int? Code", "AccountRelation? Code"));

        using var connection = new SqliteConnection($"Data Source={Path.Combine(fixture.BasePath, "app.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            DROP TABLE account;
            CREATE TABLE "account" (
                "id" INTEGER PRIMARY KEY AUTOINCREMENT,
                code INTEGER DEFAULT {value},
                parent_id INTEGER REFERENCES account(id)
            );
            """;
        command.ExecuteNonQuery();
        return account;
    }

    private static void AssertRegeneratedModelsCompile(ModelGeneratorFixture fixture, DatabaseDefinition database, bool checkHidingWarnings = false)
    {
        var files = Directory.EnumerateFiles(fixture.BasePath, "*.cs", SearchOption.AllDirectories).Select(path =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
        var generated = new GeneratorFileFactory(new GeneratorFileFactoryOptions())
            .CreateModelFiles(database).Select(file => CSharpSyntaxTree.ParseText(file.contents, path: file.path));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("RegeneratedModels", files.Concat(generated), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error
            || (checkHidingWarnings && d.Id is "CS0108" or "CS0109")).ToArray();
        if (errors.Length != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors.Select(error => error.ToString())));
    }

    private static string AddEnumDefault(ModelGeneratorFixture fixture, string source, string expression)
    {
        File.WriteAllText(Path.Combine(fixture.ModelDirectory, "AccountStatus.cs"),
            "namespace DataLinq.Tests.GeneratedModels; public enum AccountStatus { Active = 1 }");
        return source.Replace("string DisplayName", "AccountStatus Status")
            .Replace("[Column(\"display_name\")]", $"[Default({expression}), Column(\"display_name\")]");
    }

    private static string Snapshot(string directory) => string.Join("\n", Directory
        .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.Ordinal)
        .Select(path => $"{path} {Convert.ToBase64String(File.ReadAllBytes(path))}"));

    [Test]
    [NotInParallel] // The existing fixture initializes process-global provider registries.
    public async Task CreateModels_OverwriteDisabledRejectsMixedPlanAndPreservesHandEditedFile()
    {
        using var fixture = ModelGeneratorFixture.Create();
        Directory.CreateDirectory(fixture.ModelDirectory);
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(account, "hand-edited content");

        var plan = fixture.Plan();
        await Assert.That(plan.HasFailed).IsTrue();
        var result = fixture.Generate(readExistingModels: false);
        await Assert.That(result.HasFailed).IsTrue();
        await Assert.That(File.ReadAllText(account)).IsEqualTo("hand-edited content");
        await Assert.That(File.Exists(Path.Combine(fixture.ModelDirectory, "AppDb.cs"))).IsFalse();

        ThrowIfFailed(fixture.Generate(readExistingModels: false, overwriteExistingModels: true));
        await Assert.That(File.ReadAllText(account)).Contains("class Account");
        await Assert.That(File.Exists(Path.Combine(fixture.ModelDirectory, "AppDb.cs"))).IsTrue();
    }

    [Test]
    [NotInParallel] // The existing fixture initializes process-global provider registries.
    public async Task GeneratedPlan_RejectsDestinationCreatedAfterPlanning()
    {
        using var fixture = ModelGeneratorFixture.Create();
        var plan = fixture.Plan();
        if (plan.HasFailed)
            throw new InvalidOperationException(plan.Failure.ToString());
        await Assert.That(plan.Value.OverwriteExistingModels).IsFalse();
        Directory.CreateDirectory(fixture.ModelDirectory);
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(account, "created after planning");

        var write = plan.Value.Write();
        await Assert.That(write.HasFailed).IsTrue();
        await Assert.That(File.ReadAllText(account)).IsEqualTo("created after planning");
        await Assert.That(File.Exists(Path.Combine(fixture.ModelDirectory, "AppDb.cs"))).IsFalse();
    }

    [Test]
    [NotInParallel]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    [Arguments(false, true)]
    public async Task CreateModels_SelfReference_UsesSafeNameAndPreservesItOnRegeneration(bool capitalize, bool rename)
    {
        using var fixture = ModelGeneratorFixture.CreateWithSchema(
            """
            CREATE TABLE forsandelser (
                ForsandelseID INTEGER NOT NULL PRIMARY KEY,
                GammalFK INTEGER NULL,
                FOREIGN KEY (GammalFK) REFERENCES forsandelser(ForsandelseID)
            );
            """, capitalize);
        var result = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(result);
        var modelName = capitalize ? "Forsandelser" : "forsandelser";
        var propertyName = modelName + "Relation";
        var modelPath = Path.Combine(fixture.ModelDirectory, modelName + ".cs");
        var declaration = $"IImmutableRelation<{modelName}> {propertyName} {{ get; }}";
        var contents = File.ReadAllText(modelPath);
        await Assert.That(contents).Contains(declaration);
        await Assert.That(fixture.Logs.Any(message => message.Contains("enclosing model type") && message.Contains(propertyName))).IsTrue();

        if (rename)
        {
            propertyName = "Children";
            File.WriteAllText(modelPath, contents.Replace(declaration, $"IImmutableRelation<{modelName}> Children {{ get; }}"));
        }
        fixture.Logs.Clear();
        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        var regenerated = File.ReadAllText(modelPath);
        await Assert.That(regenerated).Contains($"IImmutableRelation<{modelName}> {propertyName} {{ get; }}");
        await Assert.That(regenerated).Contains("[Relation(\"forsandelser\", \"GammalFK\", \"0\")]");
        await Assert.That(fixture.Logs.Any(message => message.Contains("would generate relation property"))).IsFalse();
        if (!rename)
            await Assert.That(regenerated).IsEqualTo(contents);
    }

    [Test]
    [NotInParallel]
    [Arguments("Account")]
    [Arguments("ImmutableAccount")]
    public async Task CreateModels_InvalidPreservedNavigationReportsConflictBeforeWriting(string invalidName)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("parent_id INTEGER REFERENCES account(id)");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(path);
        File.WriteAllText(path, source.Replace(" AccountRelation { get; }", $" {invalidName} {{ get; }}"));
        var before = Snapshot(fixture.ModelDirectory);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.TryUnwrap(out _, out var failure)).IsFalse();
        await Assert.That(failure.FailureType).IsEqualTo(DLFailureType.InvalidModel);
        await Assert.That(failure.Message).Contains($"Account.{invalidName}");
        await Assert.That(failure.Message).Contains("enclosing");
        await Assert.That(failure.Message).Contains("[Relation]");
        await Assert.That(failure.GetMostRelevantSourceLocation()?.File.Name).IsEqualTo("Account.cs");
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_NewScalarConflictingWithPreservedNavigationMethodFailsBeforeWriting()
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("parent_id INTEGER REFERENCES account(id)");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var before = Snapshot(fixture.ModelDirectory);
        fixture.AddColumn("parent_async TEXT");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.TryUnwrap(out _, out var failure)).IsFalse();
        await Assert.That(failure.Message).Contains("Account.Parent");
        await Assert.That(failure.Message).Contains("ParentAsync");
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
    }

    [Test]
    [NotInParallel]
    [Arguments("get_Parent", "", "get_ParentRelation_2", "generated getter 'get_Parent'")]
    [Arguments("Node", ", get_NodeRelation TEXT", "NodeRelation2", "enclosing model type 'Node'")]
    [Arguments("Node", ", get_DataLinqRelation_Parent TEXT", "NodeRelation", "relation handle getter 'get_DataLinqRelation_Parent'")]
    public async Task CreateModels_AccessorConflictsCompileAndRegenerate(
        string model, string extraColumn, string reverse, string warning)
    {
        using var fixture = ModelGeneratorFixture.CreateWithSchema(
            $"CREATE TABLE {model}(id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES {model}(id){extraColumn});",
            capitalize: false);
        var result = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        var path = Path.Combine(fixture.ModelDirectory, model + ".cs");
        var contents = File.ReadAllText(path);
        await Assert.That(contents).Contains($"IImmutableRelation<{model}> {reverse} {{ get; }}");
        await Assert.That(fixture.Logs.Count(message => message.Contains(warning))).IsEqualTo(1);

        fixture.Logs.Clear();
        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        await Assert.That(File.ReadAllText(path)).IsEqualTo(contents);
        await Assert.That(fixture.Logs.Any(message => message.Contains("would generate relation property"))).IsFalse();
    }

    [Test]
    [NotInParallel]
    [Arguments("get_NodeRelation", "generated getter")]
    [Arguments("set_NodeRelation", "reserved setter name")]
    [Arguments("get_DataLinqRelation_NodeRelation", "relation handle getter")]
    [Arguments("set_DataLinqRelation_NodeRelation", "relation handle setter")]
    public async Task CreateModels_NewScalarConflictingWithPreservedAccessorFailsBeforeWriting(string column, string kind)
    {
        using var fixture = ModelGeneratorFixture.CreateWithSchema(
            "CREATE TABLE Node(id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES Node(id));", capitalize: false);
        var initial = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(initial);
        AssertRegeneratedModelsCompile(fixture, initial.Value);
        var before = Snapshot(fixture.ModelDirectory);
        fixture.AddColumn(column + " TEXT", "Node");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.TryUnwrap(out _, out var failure)).IsFalse();
        await Assert.That(failure.FailureType).IsEqualTo(DLFailureType.InvalidModel);
        await Assert.That(failure.Message).Contains("Node.NodeRelation");
        await Assert.That(failure.Message).Contains($"{kind} '{column}'");
        await Assert.That(failure.GetMostRelevantSourceLocation()?.File.Name).IsEqualTo("Node.cs");
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
    }

    [Test]
    [NotInParallel]
    [Arguments("get_Id", "value property getter")]
    [Arguments("set_Id", "reserved setter name")]
    [Arguments("get_DataLinqColumn_Id", "column handle getter")]
    [Arguments("set_DataLinqColumn_Id", "column handle setter")]
    [Arguments("get_DataLinqModel", "generated model member getter")]
    [Arguments("get_Parent", "relation property getter")]
    [Arguments("get_DataLinqRelation_Parent", "relation handle getter")]
    public async Task CreateModels_PreservedNavigationCannotOccupyAccessorName(string name, string kind)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("parent_id INTEGER REFERENCES account(id)");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(path, File.ReadAllText(path).Replace(" AccountRelation { get; }", $" {name} {{ get; }}"));
        var before = Snapshot(fixture.ModelDirectory);

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        await Assert.That(result.TryUnwrap(out _, out var failure)).IsFalse();
        await Assert.That(failure.Message).Contains(name);
        await Assert.That(failure.Message).Contains(kind);
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(before);
    }

    [Test]
    [NotInParallel]
    [Arguments("get_Parent", "ParentAsync")]
    [Arguments("get_DataLinqColumnIndex_Id", "get_DataLinqGeneratedModel")]
    public async Task CreateModels_PreservesAsyncOverloadsAndNamesWithoutAccessors(string reference, string collection)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("parent_id INTEGER REFERENCES account(id)");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        File.WriteAllText(path, File.ReadAllText(path)
            .Replace(" Parent { get; }", $" {reference} {{ get; }}")
            .Replace(" AccountRelation { get; }", $" {collection} {{ get; }}"));

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        await Assert.That(result.Value.TableModels.Single().Model.RelationProperties.Keys)
            .IsEquivalentTo(new[] { reference, collection });
    }

    [Test]
    [NotInParallel]
    [Arguments(false, "AccountRelation")]
    [Arguments(true, "AccountRelation2")]
    public async Task CreateModels_InferredNavigationIsAllocatedOnlyAfterMergingScalars(bool addColumn, string expectedName)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("parent_id INTEGER REFERENCES account(id)");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
        var reverse = root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
            .Single(p => p.Identifier.ValueText == "AccountRelation");
        File.WriteAllText(path, root.RemoveNode(reverse, SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString());
        if (addColumn)
            fixture.AddColumn("account_relation TEXT");
        fixture.Logs.Clear();

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);

        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        var contents = File.ReadAllText(path);
        await Assert.That(contents).Contains($"IImmutableRelation<Account> {expectedName} {{ get; }}");
        await Assert.That(fixture.Logs.Count(message => message.Contains($"'Account.{expectedName}' instead"))).IsEqualTo(1);
        fixture.Logs.Clear();
        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        await Assert.That(File.ReadAllText(path)).IsEqualTo(contents);
        await Assert.That(fixture.Logs.Any(message => message.Contains("would generate relation property"))).IsFalse();
    }

    [Test]
    [NotInParallel]
    [Arguments("Client", "DisplayName", "Parent", "AccountRelation")]
    [Arguments("Account", "_AccountRelation", "Parent", "AccountRelation2")]
    [Arguments("Account", "_Parent", "ParentRelation", "AccountRelation")]
    [Arguments("Account", "DataLinqRelation_AccountRelation", "Parent", "AccountRelation2")]
    [Arguments("AccountRelation", "DisplayName", "Parent", "Account")]
    [Arguments("AccountRelation", "Account", "Parent", "AccountRelation2")]
    [Arguments("Account", "AccountRelation", "Parent", "AccountRelation2")]
    [Arguments("Parent", "DisplayName", "ParentRelation", "AccountRelation")]
    [Arguments("Account", "ParentAsync", "ParentRelation", "AccountRelation")]
    public async Task CreateModels_NewSelfReferenceRespectsPreservedNames(
        string modelName, string scalarName, string parentName, string reverseName)
    {
        using var fixture = ModelGeneratorFixture.Create();
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var db = Path.Combine(fixture.ModelDirectory, "AppDb.cs");
        File.WriteAllText(db, File.ReadAllText(db).Replace("DbRead<Account>", $"DbRead<{modelName}>"));
        var original = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var model = Path.Combine(fixture.ModelDirectory, modelName + ".cs");
        var source = File.ReadAllText(original)
            .Replace("class Account(", $"class {modelName}(")
            .Replace("Immutable<Account,", $"Immutable<{modelName},")
            .Replace("string DisplayName", $"string {scalarName}");
        if (original != model)
            File.Move(original, model);
        File.WriteAllText(model, source);
        fixture.AddColumn("parent_id INTEGER REFERENCES account(id)");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        var contents = File.ReadAllText(model);
        await Assert.That(contents).Contains($"string {scalarName} {{ get; }}");
        await Assert.That(contents).Contains($"{modelName}? {parentName} {{ get; }}");
        await Assert.That(contents).Contains($"IImmutableRelation<{modelName}> {reverseName} {{ get; }}");
        if (parentName != "Parent")
            await Assert.That(fixture.Logs.Any(message => message.Contains($"'{modelName}.{parentName}' instead"))).IsTrue();
        if (scalarName == "_Parent")
            await Assert.That(fixture.Logs.Any(message => message.Contains("generated backing field '_Parent'"))).IsTrue();
        var reverseWarnings = fixture.Logs.Where(message => message.Contains($"would generate relation property '{modelName}.Account'")).ToArray();
        await Assert.That(reverseWarnings.Length).IsEqualTo(reverseName == "Account" ? 0 : 1);
        if (reverseName != "Account")
        {
            await Assert.That(reverseWarnings.Single()).Contains($"'{modelName}.{reverseName}' instead");
            if (modelName == "Client")
                await Assert.That(reverseWarnings.Single()).Contains("enclosing model type 'Account'");
        }
        fixture.Logs.Clear();
        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        await Assert.That(File.ReadAllText(model)).IsEqualTo(contents);
        await Assert.That(fixture.Logs.Any(message => message.Contains("would generate relation property"))).IsFalse();
    }

    [Test]
    [NotInParallel]
    public async Task CreateModels_BothSelfReferenceFallbacksReportTheirFinalNamesOnce()
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("account_id INTEGER REFERENCES account(id)");
        var result = fixture.Generate(readExistingModels: false);
        ThrowIfFailed(result);
        var warnings = fixture.Logs.Where(message => message.Contains("enclosing model type")).ToArray();
        await Assert.That(warnings.Length).IsEqualTo(2);
        foreach (var name in new[] { "AccountRelation", "AccountRelation_2" })
            await Assert.That(warnings.Any(message => message.Contains($"'Account.{name}' instead"))).IsTrue();

        fixture.Logs.Clear();
        ThrowIfFailed(fixture.Generate(readExistingModels: true, overwriteExistingModels: true));
        await Assert.That(fixture.Logs.Any(message => message.Contains("would generate relation property"))).IsFalse();
    }

    [Test]
    [NotInParallel]
    [Arguments("0", "1")]
    [Arguments("fk_parent", "fk_parent")]
    public async Task CreateModels_AddedSelfReferenceKeepsDistinctSqliteConstraints(string originalName, string expectedName)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("parent_id INTEGER REFERENCES account(id)");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var path = Path.Combine(fixture.ModelDirectory, "Account.cs");
        if (originalName != "0")
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"0\"", $"\"{originalName}\""));
        fixture.AddColumn("backup_id INTEGER REFERENCES account(id)");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        var contents = File.ReadAllText(path);

        var reread = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(reread);
        await Assert.That(File.ReadAllText(path)).IsEqualTo(contents);
        var properties = reread.Value.TableModels.Single().Model.RelationProperties;
        await Assert.That(properties.Count).IsEqualTo(4);
        foreach (var name in new[] { "Parent", "AccountRelation" })
        {
            var relation = properties[name].RelationPart.Relation;
            await Assert.That(relation.ForeignKey.ColumnIndex.Columns.Single().DbName).IsEqualTo("parent_id");
            await Assert.That(relation.ConstraintName).IsEqualTo(expectedName);
        }
        await Assert.That(properties["Backup"].RelationPart.Relation.ConstraintName).IsEqualTo("0");
    }

    [Test]
    [NotInParallel]
    [Arguments(true)]
    [Arguments(false)]
    public async Task CreateModels_QualifiesForeignKeyActionsAcrossModelsSharingANamespaceEnum(bool separateFile)
    {
        using var fixture = ModelGeneratorFixture.CreateWithColumns("code INTEGER", "CREATE TABLE child (id INTEGER PRIMARY KEY);");
        ThrowIfFailed(fixture.Generate(readExistingModels: false));
        var account = Path.Combine(fixture.ModelDirectory, "Account.cs");
        var source = File.ReadAllText(account).Replace("int? Code", "ReferentialAction? Code");
        const string declaration = "public enum ReferentialAction { Active = 7 }";
        if (separateFile)
            File.WriteAllText(Path.Combine(fixture.ModelDirectory, "ReferentialAction.cs"),
                $"namespace DataLinq.Tests.GeneratedModels; {declaration}");
        else
            source = InsertInNamespace(source, declaration);
        File.WriteAllText(account, source);
        fixture.AddColumn("parent_id INTEGER REFERENCES account(id)");
        fixture.AddColumn("owner_id INTEGER REFERENCES account(id)", "child");

        var result = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(result);
        AssertRegeneratedModelsCompile(fixture, result.Value);
        await Assert.That(File.ReadAllText(account)).Contains("ReferentialAction? Code");
        foreach (var path in new[] { account, Path.Combine(fixture.ModelDirectory, "Child.cs") })
            await Assert.That(File.ReadAllText(path)).Contains("global::DataLinq.Attributes.ReferentialAction.NoAction");

        var snapshot = Snapshot(fixture.ModelDirectory);
        var reread = fixture.Generate(readExistingModels: true, overwriteExistingModels: true);
        ThrowIfFailed(reread);
        await Assert.That(Snapshot(fixture.ModelDirectory)).IsEqualTo(snapshot);
    }

    private static void ThrowIfFailed(Option<DatabaseDefinition, IDLOptionFailure> result)
    {
        if (result.HasFailed)
            throw new InvalidOperationException(result.Failure.ToString());
    }

    private sealed class ModelGeneratorFixture : IDisposable
    {
        private ModelGeneratorFixture(string basePath, bool capitalize)
        {
            BasePath = basePath;
            ModelDirectory = Path.Combine(basePath, "Models");
            Capitalize = capitalize;
        }

        public string BasePath { get; }
        public string ModelDirectory { get; }
        public bool Capitalize { get; }
        public List<string> Logs { get; } = [];

        public static ModelGeneratorFixture Create(string displayNameType = "TEXT NOT NULL") =>
            CreateWithColumns($"\"display_name\" {displayNameType}");

        public static ModelGeneratorFixture CreateWithColumns(string columns, string additionalTables = "") =>
            CreateWithSchema(
                $"""
                CREATE TABLE "account" (
                    "id" INTEGER PRIMARY KEY AUTOINCREMENT,
                    {columns}
                );
                {additionalTables}
                """);

        public static ModelGeneratorFixture CreateWithSchema(string schema, bool capitalize = true)
        {
            SQLiteProvider.RegisterProvider();

            var basePath = Path.Combine(Path.GetTempPath(), $"datalinq-model-generator-{Guid.NewGuid():N}");
            Directory.CreateDirectory(basePath);

            var databasePath = Path.Combine(basePath, "app.db");
            using var connection = new SqliteConnection($"Data Source={databasePath}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = schema;
            command.ExecuteNonQuery();

            return new ModelGeneratorFixture(basePath, capitalize);
        }

        public void AddColumn(string definition, string table = "account")
        {
            using var sql = new SqliteConnection($"Data Source={Path.Combine(BasePath, "app.db")}");
            sql.Open();
            using var alter = new SqliteCommand($"ALTER TABLE {table} ADD COLUMN {definition}", sql);
            alter.ExecuteNonQuery();
        }

        public Option<DatabaseDefinition, IDLOptionFailure> Generate(bool readExistingModels, bool overwriteExistingModels = false, bool overwriteTypes = false)
        {
            var (generator, connection) = CreateGenerator(readExistingModels, overwriteExistingModels, overwriteTypes);
            return generator.CreateModels(connection, BasePath, "app.db");
        }

        public Option<GeneratedModelWritePlan, IDLOptionFailure> Plan()
        {
            var (generator, connection) = CreateGenerator(false, false);
            return generator.CreateModelWritePlan(connection, BasePath, "app.db");
        }

        private (ModelGenerator generator, DataLinqDatabaseConnection connection) CreateGenerator(bool readExistingModels, bool overwriteExistingModels, bool overwriteTypes = false)
        {
            var config = new DataLinqConfig(
                BasePath,
                new ConfigFile
                {
                    Databases =
                    [
                        new ConfigFileDatabase
                        {
                            Name = "app_db",
                            CsType = "AppDb",
                            Namespace = "DataLinq.Tests.GeneratedModels",
                            SourceDirectories = ["ignored-source-models"],
                            ModelDirectory = "Models",
                            CapitalizeNames = Capitalize,
                            FileEncoding = "UTF-8",
                            Connections =
                            [
                                new ConfigFileDatabaseConnection
                                {
                                    Type = "SQLite",
                                    DataSourceName = "app.db",
                                    ConnectionString = "Data Source=app.db"
                                }
                            ]
                        }
                    ]
                });

            var connection = config.GetConnection("app_db", DatabaseType.SQLite).Value.connection;
            return (new ModelGenerator(
                Logs.Add,
                new ModelGeneratorOptions
                {
                    OverwritePropertyTypes = overwriteTypes,
                    ReadSourceModels = readExistingModels,
                    OverwriteExistingModels = overwriteExistingModels,
                    CapitalizeNames = Capitalize
                }), connection);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(BasePath))
                    Directory.Delete(BasePath, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
