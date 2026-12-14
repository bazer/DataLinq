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

    private static void AssertRegeneratedModelsCompile(ModelGeneratorFixture fixture, DatabaseDefinition database)
    {
        var files = Directory.EnumerateFiles(fixture.ModelDirectory, "*.cs").Select(path =>
            CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
        var generated = new GeneratorFileFactory(new GeneratorFileFactoryOptions())
            .CreateModelFiles(database).Select(file => CSharpSyntaxTree.ParseText(file.contents, path: file.path));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("RegeneratedModels", files.Concat(generated), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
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

        public void AddColumn(string definition)
        {
            using var sql = new SqliteConnection($"Data Source={Path.Combine(BasePath, "app.db")}");
            sql.Open();
            using var alter = new SqliteCommand($"ALTER TABLE account ADD COLUMN {definition}", sql);
            alter.ExecuteNonQuery();
        }

        public Option<DatabaseDefinition, IDLOptionFailure> Generate(bool readExistingModels, bool overwriteExistingModels = false)
        {
            var (generator, connection) = CreateGenerator(readExistingModels, overwriteExistingModels);
            return generator.CreateModels(connection, BasePath, "app.db");
        }

        public Option<GeneratedModelWritePlan, IDLOptionFailure> Plan()
        {
            var (generator, connection) = CreateGenerator(false, false);
            return generator.CreateModelWritePlan(connection, BasePath, "app.db");
        }

        private (ModelGenerator generator, DataLinqDatabaseConnection connection) CreateGenerator(bool readExistingModels, bool overwriteExistingModels)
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
