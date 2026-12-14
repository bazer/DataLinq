using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using DataLinq.Core.Factories;
using DataLinq.Core.Factories.Models;
using DataLinq.ErrorHandling;
using DataLinq.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using ThrowAway;
using ThrowAway.Extensions;

[assembly: InternalsVisibleTo("DataLinq.Generators.Tests")]

namespace DataLinq.SourceGenerators;

[Generator]
public sealed class ModelGenerator : IIncrementalGenerator
{
    private const string GeneratorName = "DataLinqSourceGenerator";
    private static readonly IGeneratorDatabaseValidator[] validators =
    [
        new DefaultValueCompatibilityValidator(),
        new AsyncNavigationCompatibilityValidator()
    ];
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        try
        {
            InitializeCore(context);
        }
        catch (Exception exception)
        {
            context.ReportInitializationException(exception, GeneratorName);
        }
    }

    private void InitializeCore(IncrementalGeneratorInitializationContext context)
    {
        ServiceGenerator.Initialize(context);
        IncrementalValuesProvider<ModelDeclarationInput> modelDeclarations = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => IsModelDeclaration(node),
                transform: static (syntaxContext, cancellationToken) => GetModelDeclaration(syntaxContext, cancellationToken))
            .WithComparer(ModelDeclarationInputComparer.Instance)
            .WithTrackingName(ModelGeneratorTrackingNames.ModelDeclarations);

        IncrementalValuesProvider<EnumDeclarationInput> enumDeclarations = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is EnumDeclarationSyntax,
                transform: static (syntaxContext, _) => GetEnumDeclaration(syntaxContext))
            .WithComparer(EnumDeclarationInputComparer.Instance)
            .WithTrackingName(ModelGeneratorTrackingNames.EnumDeclarations);

        IncrementalValueProvider<ImmutableArray<ModelDeclarationInput>> collectedClasses =
            modelDeclarations.Collect()
                .Select(static (declarations, _) => ModelGeneratorInput.NormalizeModelDeclarationOrder(declarations))
                .WithComparer(ModelDeclarationInputArrayComparer.Instance)
                .WithTrackingName(ModelGeneratorTrackingNames.CollectedModelDeclarations);

        IncrementalValueProvider<ImmutableArray<EnumDeclarationInput>> collectedEnums =
            enumDeclarations.Collect()
                .Select(static (declarations, _) => ModelGeneratorInput.NormalizeEnumDeclarationOrder(declarations))
                .WithComparer(EnumDeclarationInputArrayComparer.Instance)
                .WithTrackingName(ModelGeneratorTrackingNames.CollectedEnumDeclarations);

        var metadataResults = collectedClasses
            .Combine(collectedEnums)
            .Select(static (input, cancellationToken) => ReadMetadataSafely(input.Left, input.Right, cancellationToken))
            .WithTrackingName(ModelGeneratorTrackingNames.MetadataResults);

        var generatorInputs = context.CompilationProvider
            .Combine(metadataResults)
            .Select(static (input, _) => ModelGeneratorExecutionInput.Create(input.Left, input.Right))
            .WithTrackingName(ModelGeneratorTrackingNames.GeneratorInputs);

        var preparations = generatorInputs.Combine(collectedClasses).Combine(collectedEnums)
            .SelectMany(static (input, cancellationToken) => input.Left.Left.MetadataResults
                .Select(metadata => PrepareDatabase(metadata, input.Left.Left.Compilation,
                    input.Left.Left.UseNullableReferenceTypes, input.Left.Right, input.Right, cancellationToken))
                .ToImmutableArray())
            .WithTrackingName("DataLinq.SemanticPreparation");

        // Diagnostics use the current compilation even when source emission is cached.
        context.RegisterSourceOutputSafely(preparations, static (production, prepared) =>
        {
            foreach (var diagnostic in prepared.Diagnostics)
                production.ReportDiagnostic(diagnostic);
        }, GeneratorName);

        var sourceInputs = preparations.Where(static prepared => prepared.Emission is not null)
            .Select(static (prepared, _) => prepared.Emission!)
            .WithComparer(DatabaseEmissionInputComparer.Instance)
            .WithTrackingName("DataLinq.DatabaseSemanticInputs");
        var emissions = sourceInputs.Select(static (input, _) => new DatabaseEmissionOutput(input.Database,
                EmitGeneratedSources(input.Database, table => input.TableOptions[table], () => input.DatabaseOptions)))
            .WithTrackingName("DataLinq.DatabaseEmissions");

        context.RegisterSourceOutputSafely(emissions, static (production, emission) =>
        {
            foreach (var source in emission.Result.SourceFiles)
                production.AddSource(source.HintName, source.Contents);
        }, GeneratorName);
        context.RegisterSourceOutputSafely(emissions.Combine(context.CompilationProvider), static (production, input) =>
        {
            foreach (var failure in input.Left.Result.Failures)
                ReportGenerationFailureDiagnostic(failure.Exception, input.Left.Database, input.Right, production.ReportDiagnostic);
        }, GeneratorName);
    }

    private static bool IsModelDeclaration(SyntaxNode node)
    {
        return node is ClassDeclarationSyntax classDeclaration &&
               classDeclaration.BaseList?.Types.Any(t => SyntaxParser.IsModelInterface(t.Type)) == true;
    }

    private static ModelDeclarationInput GetModelDeclaration(GeneratorSyntaxContext context, System.Threading.CancellationToken cancellationToken) =>
        ModelDeclarationInput.Create((TypeDeclarationSyntax)context.Node, context.SemanticModel, cancellationToken);

    private static EnumDeclarationInput GetEnumDeclaration(GeneratorSyntaxContext context) =>
        EnumDeclarationInput.Create((EnumDeclarationSyntax)context.Node);

    private static ImmutableArray<Option<DatabaseDefinition, IDLOptionFailure>> ReadMetadataSafely(
        ImmutableArray<ModelDeclarationInput> declarations,
        ImmutableArray<EnumDeclarationInput> enumDeclarations,
        System.Threading.CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
                return [];

            var syntaxTrees = declarations.Select(static declaration => declaration.Syntax).ToImmutableArray();
            var enumSyntaxTrees = enumDeclarations.Select(static declaration => declaration.Syntax).ToImmutableArray();
            var typeAttributes = declarations.SelectMany(static declaration => declaration.TypeAttributes)
                .ToDictionary(static item => item.Key, static item => item.Value);
            var aliases = declarations.SelectMany(static declaration => declaration.Aliases)
                .ToDictionary(static item => item.Key, static item => item.Value);
            var metadataFactory = new MetadataFromModelsFactory(new MetadataFromInterfacesFactoryOptions
            {
                PropertyAliases = aliases,
                TypeAttributeResolver = attribute => typeAttributes.TryGetValue(attribute, out var value) ? value : null
            });
            return metadataFactory.ReadSyntaxTrees(syntaxTrees, enumSyntaxTrees).ToImmutableArray();
        }
        catch (Exception e)
        {
            return [DLOptionFailure.Fail(e)];
        }
    }

    private static PreparedDatabaseInput PrepareDatabase(Option<DatabaseDefinition, IDLOptionFailure> db,
        Compilation compilation, bool useNullableReferenceTypes,
        ImmutableArray<ModelDeclarationInput> declarations, ImmutableArray<EnumDeclarationInput> enums,
        System.Threading.CancellationToken cancellationToken)
    {
        var diagnostics = new List<Diagnostic>();
        if (db.HasFailed)
        {
            ReportFailureDiagnostics(db.Failure.Value, compilation, diagnostics.Add);
            return new PreparedDatabaseInput(null, diagnostics);
        }

        try
        {
            // Semantic facts can change in another partial file while the parsed
            // declaration stays cached. Resolve them on a mutable snapshot copy.
            var semanticMetadata = MetadataDefinitionSnapshot.Copy(db.Value);
            var cacheFailure = CacheAttributeMetadataResolver.Apply(semanticMetadata, compilation, cancellationToken);
            if (cacheFailure is not null)
            {
                ReportFailureDiagnostics(cacheFailure, compilation, diagnostics.Add);
                return new PreparedDatabaseInput(null, diagnostics);
            }
            var scalarMetadataResult = ScalarConverterMetadataResolver.Resolve(
                semanticMetadata,
                compilation,
                cancellationToken);
            if (!scalarMetadataResult.TryUnwrap(out var database, out var scalarMetadataFailure))
            {
                ReportFailureDiagnostics(scalarMetadataFailure, compilation, diagnostics.Add);
                return new PreparedDatabaseInput(null, diagnostics);
            }
            database.Freeze();

            var validationContext = new GeneratorValidationContext();
            foreach (var validator in validators)
                validator.Validate(database, compilation, cancellationToken, diagnostics.Add, validationContext);
            if (validationContext.StopGeneration)
                return new PreparedDatabaseInput(null, diagnostics);

            var resolvedEnumDefaultValues = ResolveEnumDefaultValues(database, compilation,
                cancellationToken, validationContext.SuppressedDefaultValueProperties);
            var runtimeValuePropertyTypeNames = ResolveRuntimeValuePropertyTypeNames(
                database,
                compilation,
                cancellationToken);
            var readSourceConstructorModelTypeNames = ResolveReadSourceConstructorModelTypeNames(
                database,
                compilation,
                cancellationToken);
            var supportsReadSourceDatabaseConstruction =
                SourceModelSyntaxResolver.HasExactDatabaseReadSourceConstructor(
                    database,
                    compilation,
                    cancellationToken);

            var propertyAliases = PropertyAliasResolver.BindToProperties(database, declarations);

            GeneratorFileFactoryOptions CreateOptions(bool nullableReferenceTypes) => new()
            {
                UseNullableReferenceTypes = nullableReferenceTypes,
                PropertyAliases = propertyAliases,
                RuntimeValuePropertyTypeNames = runtimeValuePropertyTypeNames,
                SuppressedDefaultValueProperties = validationContext.SuppressedDefaultValueProperties,
                ResolvedEnumDefaultValues = resolvedEnumDefaultValues,
                ReadSourceConstructorModelTypeNames = readSourceConstructorModelTypeNames,
                SupportsReadSourceDatabaseConstruction = supportsReadSourceDatabaseConstruction,
                AsyncNavigationOverrides = validationContext.AsyncNavigationOverrides,
            };

            var databaseNullableContext = ResolveDatabaseNullableReferenceTypes(database, compilation, useNullableReferenceTypes);
            var tableOptions = database.TableModels.Where(static table => !table.IsStub)
                .ToDictionary(table => table, table => CreateOptions(ResolveTableNullableReferenceTypes(table, compilation, databaseNullableContext)));
            var emission = new DatabaseEmissionInput(database, CreateOptions(databaseNullableContext), tableOptions,
                declarations, enums);
            return new PreparedDatabaseInput(emission, diagnostics);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            ReportGenerationFailureDiagnostic(e, db.Value, compilation, diagnostics.Add);
            return new PreparedDatabaseInput(null, diagnostics);
        }
    }

    internal static GeneratedDatabaseEmissionResult EmitGeneratedSources(
        DatabaseDefinition database,
        GeneratorFileFactoryOptions fileFactoryOptions)
        => EmitGeneratedSources(database, _ => fileFactoryOptions, () => fileFactoryOptions);

    private static IReadOnlyDictionary<ValueProperty, object> ResolveEnumDefaultValues(
        DatabaseDefinition database, Compilation compilation,
        System.Threading.CancellationToken cancellationToken,
        IReadOnlyCollection<ValueProperty> suppressedDefaults)
    {
        var values = new Dictionary<ValueProperty, object>();
        foreach (var property in database.TableModels.SelectMany(table => table.Model.ValueProperties.Values))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(property.GetDefaultAttribute()?.CodeExpression) ||
                suppressedDefaults.Contains(property) ||
                !SourceModelSyntaxResolver.TryGetDefaultExpressionContext(property, compilation, cancellationToken, out var context))
                continue;

            var type = context.PropertyType;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                type = nullable.TypeArguments[0];
            if (type.TypeKind != TypeKind.Enum)
                continue;

            // Roslyn returns the enum's underlying integral constant. Keep the source
            // expression separately for mutable initialization; it is not a metadata value.
            var constant = context.SemanticModel.GetConstantValue(context.ExpressionSyntax, cancellationToken);
            if (constant.HasValue && constant.Value is sbyte or byte or short or ushort or int or uint or long or ulong)
                values[property] = constant.Value;
        }
        return values;
    }

    private static IReadOnlyDictionary<ValueProperty, string> ResolveRuntimeValuePropertyTypeNames(
        DatabaseDefinition database,
        Compilation compilation,
        System.Threading.CancellationToken cancellationToken)
    {
        var runtimeTypeNames = new Dictionary<ValueProperty, string>();

        foreach (var property in database.TableModels
            .Where(static tableModel => !tableModel.IsStub)
            .SelectMany(static tableModel => tableModel.Model.ValueProperties.Values))
        {
            if (SourceModelSyntaxResolver.TryGetRuntimeTypeName(
                property,
                compilation,
                cancellationToken,
                out var runtimeTypeName))
                runtimeTypeNames[property] = runtimeTypeName;
        }

        return runtimeTypeNames;
    }

    private static IReadOnlyCollection<string> ResolveReadSourceConstructorModelTypeNames(
        DatabaseDefinition database,
        Compilation compilation,
        System.Threading.CancellationToken cancellationToken)
    {
        var modelTypeNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var model in database.TableModels
            .Where(static tableModel => !tableModel.IsStub)
            .Select(static tableModel => tableModel.Model))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (SourceModelSyntaxResolver.HasAccessibleReadSourceConstructor(
                model,
                compilation,
                cancellationToken))
            {
                modelTypeNames.Add(string.IsNullOrWhiteSpace(model.CsType.Namespace)
                    ? model.CsType.Name
                    : $"{model.CsType.Namespace}.{model.CsType.Name}");
            }
        }

        return modelTypeNames;
    }

    internal static GeneratedDatabaseEmissionResult EmitGeneratedSources(
        DatabaseDefinition database,
        Func<TableModel, GeneratorFileFactoryOptions> tableFileOptionsFactory,
        Func<GeneratorFileFactoryOptions> databaseFileOptionsFactory)
    {
        var sourceFiles = new List<GeneratedSourceFile>();
        var failures = new List<GeneratedDatabaseEmissionFailure>();
        var hasTableModel = false;

        foreach (var table in database.TableModels.Where(static tableModel => !tableModel.IsStub))
        {
            hasTableModel = true;
            try
            {
                var fileFactory = new GeneratorFileFactory(tableFileOptionsFactory(table));
                var (path, contents) = fileFactory.CreateModelFile(table);
                sourceFiles.Add(new GeneratedSourceFile($"{database.Name}/{path}", contents));
            }
            catch (Exception exception)
            {
                failures.Add(new GeneratedDatabaseEmissionFailure(exception));
            }
        }

        if (hasTableModel && failures.Count == 0)
        {
            try
            {
                var fileFactory = new GeneratorFileFactory(databaseFileOptionsFactory());
                var (path, contents) = fileFactory.CreateDatabaseMetadataBootstrapFile(database);
                sourceFiles.Add(new GeneratedSourceFile($"{database.Name}/{path}", contents));
            }
            catch (Exception exception)
            {
                failures.Add(new GeneratedDatabaseEmissionFailure(exception));
            }
        }

        return new GeneratedDatabaseEmissionResult(sourceFiles, failures);
    }

    private static bool ResolveDatabaseNullableReferenceTypes(
        DatabaseDefinition database,
        Compilation compilation,
        bool fallback)
    {
        if (TryResolveNullableReferenceTypes(database.GetSourceLocation(), compilation, out var enabled))
            return enabled;

        foreach (var table in database.TableModels.Where(static tableModel => !tableModel.IsStub))
        {
            if (TryResolveNullableReferenceTypes(table.Model.GetSourceLocation(), compilation, out enabled))
                return enabled;
        }

        return fallback;
    }

    private static bool ResolveTableNullableReferenceTypes(
        TableModel table,
        Compilation compilation,
        bool fallback)
    {
        if (TryResolveNullableReferenceTypes(table.Model.GetSourceLocation(), compilation, out var enabled))
            return enabled;

        return fallback;
    }

    private static bool TryResolveNullableReferenceTypes(
        SourceLocation? sourceLocation,
        Compilation compilation,
        out bool enabled)
    {
        enabled = false;
        if (!sourceLocation.HasValue)
            return false;

        var filePath = sourceLocation.Value.File.FullPath;
        var syntaxTree = compilation.SyntaxTrees.FirstOrDefault(x =>
            string.Equals(x.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

        if (syntaxTree == null)
            return false;

        var position = sourceLocation.Value.Span?.Start ?? 0;
        if (position < 0)
            position = 0;
        else
        {
            var textLength = syntaxTree.GetText().Length;
            if (position > textLength)
                position = textLength;
        }

        var nullableContext = compilation.GetSemanticModel(syntaxTree).GetNullableContext(position);
        enabled =
            (nullableContext & NullableContext.Enabled) == NullableContext.Enabled ||
            (nullableContext & NullableContext.AnnotationsEnabled) == NullableContext.AnnotationsEnabled;
        return true;
    }

    private static void ReportFailureDiagnostics(
        IDLOptionFailure failure,
        Compilation compilation,
        Action<Diagnostic> reportDiagnostic)
    {
        var issues = DataLinqDiagnosticIssue.FromFailure(failure);
        if (issues.Count == 0)
        {
            reportDiagnostic(Diagnostic.Create(
                GeneratorDiagnostics.MetadataGenerationFailed,
                ResolveSourceLocation(failure.GetMostRelevantSourceLocation(), compilation),
                $"{failure}"));
            return;
        }

        foreach (var issue in issues)
        {
            reportDiagnostic(Diagnostic.Create(
                GeneratorDiagnostics.MetadataGenerationFailed,
                ResolveSourceLocation(issue.SourceLocation, compilation),
                FormatDiagnosticIssueMessage(issue)));
        }
    }

    private static string FormatDiagnosticIssueMessage(DataLinqDiagnosticIssue issue)
    {
        var contextMessages = issue.ContextMessages
            .Where(static message => !string.IsNullOrWhiteSpace(message));

        var message = $"[{issue.FailureType}] {issue.Message}";
        return string.Join(
            "\n",
            contextMessages.Append(message));
    }

    private static void ReportGenerationFailureDiagnostic(
        Exception exception,
        DatabaseDefinition database,
        Compilation compilation,
        Action<Diagnostic> reportDiagnostic)
    {
        reportDiagnostic(Diagnostic.Create(
            GeneratorDiagnostics.ModelFileGenerationFailed,
            ResolveGenerationFailureLocation(exception, database, compilation),
            exception.Message));
    }

    private static Location ResolveGenerationFailureLocation(Exception exception, DatabaseDefinition database, Compilation compilation)
    {
        if (exception is ModelFileGenerationException modelFileGenerationException)
        {
            var modelLocation = modelFileGenerationException.GetSourceLocation();
            if (modelLocation.HasValue)
                return ResolveSourceLocation(modelLocation, compilation);
        }

        return ResolveSourceLocation(database.GetSourceLocation(), compilation);
    }

    private static Location ResolveSourceLocation(SourceLocation? sourceLocation, Compilation compilation)
    {
        if (!sourceLocation.HasValue)
            return Location.None;

        var filePath = sourceLocation.Value.File.FullPath;
        var syntaxTree = compilation.SyntaxTrees.FirstOrDefault(x =>
            string.Equals(x.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

        if (syntaxTree == null)
            return Location.None;

        if (!sourceLocation.Value.Span.HasValue)
            return syntaxTree.GetLocation(new TextSpan(0, 0));

        var span = sourceLocation.Value.Span.Value;
        return syntaxTree.GetLocation(new TextSpan(span.Start, span.Length));
    }
}

internal sealed class GeneratedDatabaseEmissionResult
{
    public GeneratedDatabaseEmissionResult(
        IReadOnlyList<GeneratedSourceFile> sourceFiles,
        IReadOnlyList<GeneratedDatabaseEmissionFailure> failures)
    {
        SourceFiles = sourceFiles;
        Failures = failures;
    }

    public IReadOnlyList<GeneratedSourceFile> SourceFiles { get; }
    public IReadOnlyList<GeneratedDatabaseEmissionFailure> Failures { get; }
}

internal readonly struct GeneratedSourceFile
{
    public GeneratedSourceFile(string hintName, string contents)
    {
        HintName = hintName;
        Contents = contents;
    }

    public string HintName { get; }
    public string Contents { get; }
}

internal sealed class GeneratedDatabaseEmissionFailure
{
    public GeneratedDatabaseEmissionFailure(Exception exception)
    {
        Exception = exception;
    }

    public Exception Exception { get; }
}
