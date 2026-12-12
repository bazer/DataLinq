using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using DataLinq.ErrorHandling;
using DataLinq.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using ThrowAway;
using ThrowAway.Extensions;

namespace DataLinq.Core.Factories.Models;

public enum MetadataFromFileFactoryError
{
    CompilationError,
    TypeNotFound,
    FileNotFound,
    CouldNotLoadAssembly
}

public class MetadataFromFileFactoryOptions
{
    public Encoding FileEncoding { get; set; } = new UTF8Encoding(false);
    public bool RemoveInterfacePrefix { get; set; } = true;
    public bool IncludeExternalProjectEnums { get; set; } = true;
}

public class MetadataFromFileFactory
{
    private readonly MetadataFromFileFactoryOptions options;
    public Action<string>? Log { get; }

    public MetadataFromFileFactory(MetadataFromFileFactoryOptions options, Action<string>? log = null)
    {
        this.options = options;
        Log = log;
    }

    public Option<List<DatabaseDefinition>, IDLOptionFailure> ReadFiles(string csType, IEnumerable<string> srcPaths) => DLOptionFailure.CatchAll<List<DatabaseDefinition>>(() =>
    {
        var trees = new List<SyntaxTree>();
        var failures = new List<IDLOptionFailure>();
        var parsedFilePaths = new HashSet<string>(GetFilePathComparer());

        foreach (var path in srcPaths)
        {
            try
            {
                // Process directories
                if (Directory.Exists(path))
                {
                    var directoryInfo = new DirectoryInfo(path);
                    var files = directoryInfo.EnumerateFiles("*.cs", SearchOption.AllDirectories);

                    foreach (var fileInfo in files)
                    {
                        // Use FileInfo.FullName to get the correct case-preserved path
                        var fullPath = fileInfo.FullName;
                        if (!parsedFilePaths.Add(fullPath))
                            continue;

                        var sourceText = File.ReadAllText(fullPath, this.options.FileEncoding);

                        var syntaxTree = CSharpSyntaxTree.ParseText(
                            sourceText,
                            CSharpParseOptions.Default,
                            path: fullPath // Use the case-preserved file path
                        );

                        trees.Add(syntaxTree);
                        //Log?.Invoke($"Parsed file: {fullPath}");
                    }
                }
                // Process individual files
                else if (File.Exists(path))
                {
                    var fileInfo = new FileInfo(path);
                    var fullPath = fileInfo.FullName; // Get proper case
                    if (!parsedFilePaths.Add(fullPath))
                        continue;

                    var sourceText = File.ReadAllText(fullPath, this.options.FileEncoding);

                    var syntaxTree = CSharpSyntaxTree.ParseText(
                        sourceText,
                        CSharpParseOptions.Default,
                        path: fullPath // Use the case-preserved file path
                    );

                    trees.Add(syntaxTree);
                    //Log?.Invoke($"Parsed file: {fullPath}");
                }
                else
                {
                    failures.Add(DLOptionFailure.Fail(DLFailureType.FileNotFound, $"Path not found: {path}"));
                }
            }
            catch (Exception ex)
            {
                failures.Add(DLOptionFailure.Fail(DLFailureType.FileNotFound, $"Error processing path '{path}': {ex.Message}"));
            }
        }

        if (trees.Count == 0 && failures.Count != 0)
            return FailIfNeeded(failures);

        var externalEnumTrees = options.IncludeExternalProjectEnums
            ? ReadExternalProjectEnumSyntaxTrees(srcPaths, parsedFilePaths).ToList()
            : [];

        // A file containing only a global using will disappear from both declaration lists.
        // External enum context is not part of the supplied model files.
        var globalAliases = trees.SelectMany(tree => tree.GetCompilationUnitRoot().Usings)
            .Where(directive => directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && directive.Alias != null)
            .ToArray();
        // Only consult declarations when a name actually matches an alias. No
        // project, assembly references or external enum context are loaded here.
        var declarations = new Lazy<CSharpCompilation>(() => CSharpCompilation.Create("ModelFiles", trees));
        var modelSyntaxes = trees
            .Where(x => x.HasCompilationUnitRoot)
            .SelectMany(x => x.GetCompilationUnitRoot().DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Where(cls => cls.BaseList?.Types.Any(baseType =>
                    SyntaxParser.IsModelInterface(baseType.Type)) == true))
            .ToImmutableArray();
        var enumSyntaxes = trees
            .Concat(externalEnumTrees)
            .Where(x => x.HasCompilationUnitRoot)
            .SelectMany(x => x.GetCompilationUnitRoot().DescendantNodes().OfType<EnumDeclarationSyntax>())
            .ToImmutableArray();

        var factory = new MetadataFromModelsFactory(new MetadataFromInterfacesFactoryOptions
        {
            RemoveInterfacePrefix = options.RemoveInterfacePrefix,
            FileEncoding = options.FileEncoding,
            ValidateFileProperty = property => CheckAliases(property, globalAliases, declarations),
            AllowMissingTableModels = true
        }, Log);

        if (!factory
            .ReadSyntaxTrees(modelSyntaxes, enumSyntaxes)
            .Transpose()
            .TryUnwrap(out var models, out var modelFailures))
            failures.AddRange(modelFailures);

        if (failures.Count != 0)
            return FailIfNeeded(failures);

        return models;
        //return ReadSyntaxTrees(modelSyntaxes);
    });

    private static IDLOptionFailure? CheckAliases(PropertyDeclarationSyntax property,
        UsingDirectiveSyntax[] globalAliases, Lazy<CSharpCompilation> declarations)
    {
        var aliases = property.Ancestors().SelectMany(scope => scope switch
        {
            BaseNamespaceDeclarationSyntax ns => ns.Usings.AsEnumerable(),
            CompilationUnitSyntax unit => unit.Usings.AsEnumerable(),
            _ => Enumerable.Empty<UsingDirectiveSyntax>()
        }).Where(directive => directive.Alias != null).Concat(globalAliases).ToArray();
        if (aliases.Length == 0)
            return null;

        return Check(property.Type) ?? Check(SyntaxParser.GetDefaultValueExpression(property));

        IDLOptionFailure? Check(SyntaxNode? syntax)
        {
            if (syntax == null)
                return null;

            foreach (var identifier in syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                // In Namespace.Type and Type.Member only the left side can be an alias.
                if (identifier.Parent is QualifiedNameSyntax qualified && qualified.Right == identifier ||
                    identifier.Parent is AliasQualifiedNameSyntax aliasName && aliasName.Name == identifier ||
                    identifier.Parent is MemberAccessExpressionSyntax access && access.Name == identifier)
                    continue;

                var name = identifier.Identifier.ValueText;
                var alias = aliases.FirstOrDefault(directive => directive.Alias!.Name.Identifier.ValueText == name);
                if (alias == null)
                    continue;

                // A nested type or another nearer declaration can hide an import.
                // Keep the diagnostic for unbound targets outside the scanned files.
                var model = declarations.Value.GetSemanticModel(property.SyntaxTree);
                if (model.GetAliasInfo(identifier) == null &&
                    model.GetSymbolInfo(identifier).Symbol?.Locations.Any(location => location.IsInSource) == true)
                    continue;

                var owner = property.FirstAncestorOrSelf<TypeDeclarationSyntax>()!.Identifier.ValueText;
                var direct = DirectSpelling(syntax, identifier, alias);
                var guidance = direct == null ? "Write the default without aliases" : $"Use '{direct}' directly";
                return SyntaxParser.FailProperty(syntax, DLFailureType.InvalidModel,
                    $"Property '{owner}.{property.Identifier.ValueText}' uses alias '{name}'. " +
                    $"The file-based model reader cannot resolve C# aliases. {guidance} and regenerate.");
            }
            return null;
        }
    }

    private static string? DirectSpelling(SyntaxNode syntax, IdentifierNameSyntax identifier, UsingDirectiveSyntax alias)
    {
        // nameof(S) names the alias itself. Substituting its target changes the value.
        if (ResolvedPropertyAliases.GetNameOfInvocation(identifier) is { } invocation)
            return syntax == invocation ? SymbolDisplay.FormatLiteral(identifier.Identifier.ValueText, quote: true) : null;

        var direct = ResolvedPropertyAliases.Expand(syntax.ToString(), syntax, identifier, alias.NamespaceOrType.ToString());
        // The file reader recognizes nullable syntax and primitive casts by their C# spelling.
        if (syntax.Parent is PropertyDeclarationSyntax &&
            SyntaxFactory.ParseTypeName(direct) is QualifiedNameSyntax { Right: GenericNameSyntax nullable } type &&
            type.Left.ToString() is "System" or "global::System" &&
            nullable.Identifier.ValueText == "Nullable" && nullable.TypeArgumentList.Arguments.Count == 1)
            return KeywordOrTypeName(nullable.TypeArgumentList.Arguments[0]) + "?";

        if (identifier.Ancestors().OfType<CastExpressionSyntax>().Any())
        {
            if (SyntaxFactory.ParseExpression(direct) is not CastExpressionSyntax cast)
                return null;
            var literal = cast.WithType(SyntaxFactory.ParseTypeName(KeywordOrTypeName(cast.Type)));
            return SyntaxParser.TryParseLiteralAttributeValue(literal, out _) ? literal.ToString() : null;
        }

        return direct;
    }

    private static string KeywordOrTypeName(TypeSyntax type)
    {
        if (type is QualifiedNameSyntax { Right: IdentifierNameSyntax name } qualified &&
            qualified.Left.ToString() is "System" or "global::System")
        {
            var keyword = MetadataTypeConverter.GetKeywordName(name.Identifier.ValueText);
            if (keyword != name.Identifier.ValueText)
                return keyword;
        }
        return type.ToString();
    }

    private IEnumerable<SyntaxTree> ReadExternalProjectEnumSyntaxTrees(
        IEnumerable<string> srcPaths,
        HashSet<string> parsedFilePaths)
    {
        foreach (var projectRoot in FindProjectRoots(srcPaths))
        {
            foreach (var fileInfo in EnumerateProjectSourceFiles(projectRoot))
            {
                var fullPath = fileInfo.FullName;
                if (!parsedFilePaths.Add(fullPath))
                    continue;

                string sourceText;
                try
                {
                    sourceText = File.ReadAllText(fullPath, options.FileEncoding);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Log?.Invoke($"Warning: Could not read enum context file '{fullPath}': {exception.Message}");
                    continue;
                }

                if (!sourceText.Contains("enum", StringComparison.Ordinal))
                    continue;

                var syntaxTree = CSharpSyntaxTree.ParseText(
                    sourceText,
                    CSharpParseOptions.Default,
                    path: fullPath);

                if (syntaxTree.HasCompilationUnitRoot &&
                    syntaxTree.GetCompilationUnitRoot().DescendantNodes().OfType<EnumDeclarationSyntax>().Any())
                {
                    yield return syntaxTree;
                }
            }
        }
    }

    private static IEnumerable<DirectoryInfo> FindProjectRoots(IEnumerable<string> srcPaths)
    {
        var returnedRoots = new HashSet<string>(GetFilePathComparer());

        foreach (var path in srcPaths)
        {
            var directory = Directory.Exists(path)
                ? new DirectoryInfo(path)
                : new FileInfo(path).Directory;

            while (directory != null)
            {
                if (directory.EnumerateFiles("*.csproj").Any())
                {
                    if (returnedRoots.Add(directory.FullName))
                        yield return directory;

                    break;
                }

                directory = directory.Parent;
            }
        }
    }

    private static IEnumerable<FileInfo> EnumerateProjectSourceFiles(DirectoryInfo projectRoot)
    {
        return projectRoot
            .EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(static file => !IsBuildOutputPath(file));
    }

    private static bool IsBuildOutputPath(FileInfo file)
    {
        var directory = file.Directory;
        while (directory != null)
        {
            if (directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                directory.Name.Equals("obj", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            directory = directory.Parent;
        }

        return false;
    }

    private static StringComparer GetFilePathComparer() =>
        OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static IDLOptionFailure FailIfNeeded(IReadOnlyList<IDLOptionFailure> failures) =>
        failures.Count == 1
            ? failures[0]
            : DLOptionFailure.AggregateFail(failures);

    //private Option<DatabaseDefinition, IDLOptionFailure> ReadSyntaxTrees(ImmutableArray<TypeDeclarationSyntax> modelSyntaxes)
    //{
    //    var syntaxParser = new SyntaxParser(modelSyntaxes);

    //    // Identify classes implementing the interfaces of interest
    //    var dbType = modelSyntaxes
    //        .Where(cls => cls.BaseList?.Types
    //            .Any(baseType => baseType.ToString() == "IDatabaseModel") == true)
    //        .FirstOrDefault();

    //    var csType = dbType == null
    //        ? new CsTypeDeclaration("Unnamed", "Unnamed", ModelCsType.Class)
    //        : new CsTypeDeclaration(MetadataTypeConverter.RemoveInterfacePrefix(dbType.Identifier.Text), CsTypeDeclaration.GetNamespace(dbType), ModelCsType.Class);

    //    var database = new DatabaseDefinition(csType.Name, csType);

    //    if (!string.IsNullOrEmpty(dbType?.SyntaxTree.FilePath))
    //        database.SetCsFile(new CsFileDeclaration(dbType!.SyntaxTree.FilePath));

    //    var modelClasses = modelSyntaxes
    //        .Where(cls => cls.BaseList?.Types
    //            .Any(baseType => baseType.ToString().StartsWith("ITableModel") || baseType.ToString().StartsWith("IViewModel")) ?? true)
    //        .ToList();

    //    if (dbType != null)
    //    {
    //        if (!dbType.Members.OfType<PropertyDeclarationSyntax>()
    //            .Where(prop => prop.Type is GenericNameSyntax genericType && genericType.Identifier.Text == "DbRead")
    //            .Select(prop => syntaxParser.GetTableType(prop, modelClasses))
    //            .Transpose()
    //            .FlatMap(x => 
    //                x.Select(t => syntaxParser.ParseTableModel(database, t.classSyntax, t.csPropertyName))
    //                .Transpose())
    //            .TryUnwrap(out var models, out var modelFailures))
    //            return DLOptionFailure.AggregateFail(modelFailures);

    //        database.SetTableModels(models);


    //        if (!dbType.AttributeLists
    //            .SelectMany(attrList => attrList.Attributes)
    //            .Select(x => syntaxParser.ParseAttribute(x))
    //            .Transpose()
    //            .TryUnwrap(out var attributes, out var attrFailures))
    //            return DLOptionFailure.AggregateFail(attrFailures);

    //        database.SetAttributes(attributes);
    //        database.ParseAttributes();
    //    }
    //    else
    //    {
    //        if (!modelClasses
    //            .Select(cls => syntaxParser.ParseTableModel(database, cls, cls.Identifier.Text))
    //            .Transpose()
    //            .TryUnwrap(out var models, out var modelFailures))
    //            return DLOptionFailure.AggregateFail(modelFailures);

    //        database.SetTableModels(models);
    //    }

    //    var transformer = new MetadataTransformer(new MetadataTransformerOptions(options.RemoveInterfacePrefix));

    //    MetadataFactory.ParseIndices(database);
    //    MetadataFactory.ParseRelations(database);

    //    if (database.TableModels.Any(x => x.Model.CsType.Name == database.CsType.Name))
    //        database.SetCsType(database.CsType.MutateName($"{database.CsType.Name}Db"));

    //    return database;
    //}
}
