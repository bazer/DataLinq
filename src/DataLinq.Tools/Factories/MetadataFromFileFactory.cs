using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using DataLinq.Attributes;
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
    internal FileTypeDeclarations? TypeDeclarations { get; set; }
    public bool IncludeExternalProjectEnums { get; set; } = true;
}

public class MetadataFromFileFactory
{
    // Never load consumer binaries. Bundled hosts may have no assembly paths.
    private static readonly Lazy<MetadataReference[]> CoreReferences = new(() =>
        new[] { typeof(object).Assembly, System.Reflection.Assembly.Load("System.Runtime"), typeof(TypeAttribute).Assembly }
            .Select(a => a.Location).Where(File.Exists).Distinct()
            .Select(path => MetadataReference.CreateFromFile(path)).ToArray());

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

        var paths = srcPaths.ToArray();
        foreach (var path in paths)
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

        var externalTrees = options.IncludeExternalProjectEnums
            ? ReadExternalProjectSyntaxTrees(paths, parsedFilePaths).ToList()
            : [];

        // A file containing only a global using will disappear from both declaration lists.
        var globalAliases = trees.Concat(externalTrees).SelectMany(tree => tree.GetCompilationUnitRoot().Usings)
            .Where(directive => directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) && directive.Alias != null)
            .ToArray();
        // Bind only when a caller needs semantic information. Reuse models
        // across properties in one source tree, and discard them after this read.
        var declarations = new Lazy<CSharpCompilation>(() => CSharpCompilation.Create("ModelFiles", trees.Concat(externalTrees), CoreReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));
        var semanticModels = new Dictionary<SyntaxTree, SemanticModel>();
        SemanticModel GetModel(SyntaxTree tree)
        {
            if (!semanticModels.TryGetValue(tree, out var model))
                semanticModels[tree] = model = declarations.Value.GetSemanticModel(tree);
            return model;
        }

        var modelSyntaxes = trees
            .Where(x => x.HasCompilationUnitRoot)
            .SelectMany(x => x.GetCompilationUnitRoot().DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Where(cls => cls.BaseList?.Types.Any(baseType =>
                    SyntaxParser.IsModelInterface(baseType.Type)) == true))
            .ToImmutableArray();
        var enumSyntaxes = trees
            .Concat(externalTrees)
            .Where(x => x.HasCompilationUnitRoot)
            .SelectMany(x => x.GetCompilationUnitRoot().DescendantNodes().OfType<EnumDeclarationSyntax>())
            .ToImmutableArray();

        // A source type or alias called DatabaseType may supply a different
        // provider even when the member name looks like a built-in value.
        var providerShadow = new Lazy<bool>(() => trees.Concat(externalTrees).Any(tree =>
            tree.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
                .Any(type => type.Identifier.ValueText == nameof(DatabaseType))));

        var conditionalImports = new Lazy<bool>(() => trees.Concat(externalTrees).Any(tree =>
            tree.GetRoot().ContainsDirectives && tree.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Any(FileConstantValidation.DependsOnConditionalSource)));

        var factory = new MetadataFromModelsFactory(new MetadataFromInterfacesFactoryOptions
        {
            RemoveInterfacePrefix = options.RemoveInterfacePrefix,
            FileEncoding = options.FileEncoding,
            ResolveFileProperty = (property, type) => ResolveFileProperty(property, type, globalAliases, enumSyntaxes, declarations),
            GetFileSemanticModel = GetModel,
            TypeAttributeResolver = syntax =>
            {
                if (SyntaxParser.TryReadLiteralType(syntax) is { } literal &&
                    !NeedsProviderBinding(syntax, globalAliases, providerShadow) &&
                    !FileConstantValidation.DependsOnConditionalSource(syntax) &&
                    (!conditionalImports.Value || !FileConstantValidation.DependsOnConditionalSource(GetModel(syntax.SyntaxTree), syntax)))
                    return literal;

                var model = GetModel(syntax.SyntaxTree);
                var value = FileTypeDeclarations.Resolve(model, syntax);
                if (value != null && FileTypeDeclarations.HasExpression(model, syntax))
                {
                    value.SourceDeclaration = syntax.ToString();
                    options.TypeDeclarations?.Record(model, syntax, value);
                }
                return value;
            },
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

    private static bool NeedsProviderBinding(AttributeSyntax syntax, UsingDirectiveSyntax[] globals, Lazy<bool> providerShadow)
    {
        if (syntax.ArgumentList?.Arguments.FirstOrDefault()?.Expression is not MemberAccessExpressionSyntax member ||
            member.Expression.ToString().StartsWith("global::", StringComparison.Ordinal))
            return false;

        var receiver = member.Expression.GetFirstToken().ValueText;
        if (providerShadow.Value)
            return true;

        return globals.Concat(syntax.Ancestors().SelectMany(scope => scope switch
        {
            BaseNamespaceDeclarationSyntax ns => ns.Usings.AsEnumerable(),
            CompilationUnitSyntax unit => unit.Usings.AsEnumerable(),
            _ => Enumerable.Empty<UsingDirectiveSyntax>()
        })).Any(u => u.Alias?.Name.Identifier.ValueText == receiver);
    }

    private static Option<CsTypeDeclaration, IDLOptionFailure> ResolveFileProperty(
        PropertyDeclarationSyntax property, CsTypeDeclaration type, UsingDirectiveSyntax[] globalAliases,
        ImmutableArray<EnumDeclarationSyntax> enums, Lazy<CSharpCompilation> declarations)
    {
        if (CheckAliases(property, globalAliases, declarations) is { } failure)
            return failure;

        var syntax = property.Type is NullableTypeSyntax nullable ? nullable.ElementType : property.Type;
        // A previously qualified enum may now be spelled Byte or Int32. Do not
        // let the primitive name conversion erase its declaration on the next read.
        if (syntax is IdentifierNameSyntax simple && simple.Identifier.ValueText != type.Name &&
            declarations.Value.GetSemanticModel(property.SyntaxTree).GetSymbolInfo(syntax).Symbol is INamedTypeSymbol { TypeKind: TypeKind.Enum } named)
            return type.MutateName(named.Name);
        if (syntax is not (QualifiedNameSyntax or AliasQualifiedNameSyntax))
            return type;

        // The writer uses the simple name for both the declaration and the property.
        // Never shorten a qualified type just because its last identifier matches.
        var name = SyntaxParser.GetUnqualifiedTypeName(syntax).TrimStart('@');
        if (!enums.Any(e => e.Identifier.ValueText == name))
            return type;

        var model = declarations.Value.GetSemanticModel(property.SyntaxTree);
        if (model.GetSymbolInfo(syntax).Symbol is INamedTypeSymbol { TypeKind: TypeKind.Enum } symbol &&
            CanUseSimpleTypeName(model, syntax.SpanStart, symbol) &&
            symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is EnumDeclarationSyntax declaration &&
            (declaration.SyntaxTree != property.SyntaxTree ||
                declaration.Parent == property.Parent || declaration.Parent == property.Parent?.Parent))
            return type.MutateName(name);

        if (!enums.Any(e => e.SyntaxTree == property.SyntaxTree && e.Identifier.ValueText == name))
            return type;

        var owner = property.FirstAncestorOrSelf<TypeDeclarationSyntax>()!.Identifier.ValueText;
        return SyntaxParser.FailProperty(property.Type, DLFailureType.InvalidModel,
            $"Property '{owner}.{property.Identifier.ValueText}' uses '{syntax}'. The file-based model reader " +
            $"cannot safely preserve the enum '{name}' in this file. Resolve the type or move the enum to a separate file before regenerating.");
    }

    private static bool CanUseSimpleTypeName(SemanticModel model, int position, INamedTypeSymbol symbol)
    {
        var simple = SyntaxFactory.IdentifierName(symbol.Name);
        const SpeculativeBindingOption binding = SpeculativeBindingOption.BindAsTypeOrNamespace;
        // Alias imports disappear during regeneration, so they cannot supply the short name.
        return model.GetSpeculativeAliasInfo(position, simple, binding) == null &&
            SymbolEqualityComparer.Default.Equals(symbol, model.GetSpeculativeSymbolInfo(position, simple, binding).Symbol);
    }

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
                var direct = DirectSpelling(syntax, identifier, model);
                var part = syntax == property.Type ? "property type" : "default";
                var guidance = direct != null ? $"Use '{direct}' directly" : $"Write the {part} without aliases";
                return SyntaxParser.FailProperty(syntax, DLFailureType.InvalidModel,
                    $"Property '{owner}.{property.Identifier.ValueText}' uses alias '{name}'. " +
                    $"The file-based model reader cannot resolve C# aliases. {guidance} and regenerate.");
            }
            return null;
        }
    }

    private static string? DirectSpelling(SyntaxNode syntax, IdentifierNameSyntax identifier, SemanticModel model)
    {
        // nameof(S) names the alias itself. Substituting its target changes the value.
        if (ResolvedPropertyAliases.GetNameOfInvocation(identifier) is { } invocation)
            return syntax == invocation ? SymbolDisplay.FormatLiteral(identifier.Identifier.ValueText, quote: true) : null;

        if (syntax.Parent is PropertyDeclarationSyntax property)
        {
            if (model.GetDeclaredSymbol(property)?.Type is not { } type || ContainsUnresolvedType(type))
                return null;

            var underlying = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0] : type;

            // Temporal default validation and SQL formatting use the short CLR name.
            // Only recommend it if the edited property still binds to the same type.
            if (underlying is INamedTypeSymbol temporal &&
                temporal.Name is "DateOnly" or "TimeOnly" or "DateTime" or "DateTimeOffset" or "TimeSpan" &&
                SymbolEqualityComparer.Default.Equals(temporal, model.Compilation.GetTypeByMetadataName($"System.{temporal.Name}")))
                return CanUseSimpleTypeName(model, syntax.SpanStart, temporal)
                    ? type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                    : null;

            if (underlying is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumeration &&
                (!CanUseSimpleTypeName(model, syntax.SpanStart, enumeration) || !HasSupportedEnumNames(enumeration)))
                return null;

            // Bind the type in its original scope. The spelling in the using directive
            // may refer to a different namespace when copied to the property.
            var spelling = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat
                .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));
            return MetadataFactory.IsValidCSharpTypeReferenceName(spelling) ? spelling : null;
        }

        // A successful parse is insufficient: Convert.ToInt32 rounds where a C# cast truncates.
        if (syntax is CastExpressionSyntax cast && cast.Type.Span.Contains(identifier.Span) &&
            model.GetTypeInfo(cast.Type).Type is { } castType &&
            model.GetConstantValue(cast) is { HasValue: true, Value: { } original })
        {
            var literal = cast.WithType(SyntaxFactory.ParseTypeName(castType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
            return SyntaxParser.TryParseLiteralAttributeValue(literal, out var parsed) && original.Equals(parsed)
                ? literal.ToString() : null;
        }

        // Enum members have dedicated metadata support. Other member accesses
        // would be copied into SQL as unevaluated C# expressions.
        return syntax is MemberAccessExpressionSyntax member &&
            model.GetSymbolInfo(member).Symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } field &&
            HasSupportedEnumNames(field.ContainingType)
            ? $"{field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}.{member.Name}" : null;
    }

    // Regeneration writes the enum and all its members as unescaped identifiers.
    private static bool HasSupportedEnumNames(INamedTypeSymbol type) =>
        MetadataFactory.IsValidCSharpIdentifier(type.Name) &&
        type.GetMembers().OfType<IFieldSymbol>().Where(field => field.IsConst)
            .All(field => MetadataFactory.IsValidCSharpIdentifier(field.Name));

    // A wrapper can bind even when its element type is outside the scanned files.
    // Displaying an error symbol can lose global:: and select a different local type.
    private static bool ContainsUnresolvedType(ITypeSymbol type) => type switch
    {
        IErrorTypeSymbol => true,
        IArrayTypeSymbol array => ContainsUnresolvedType(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(ContainsUnresolvedType) ||
            named.ContainingType is { } container && ContainsUnresolvedType(container),
        _ => false
    };

    private IEnumerable<SyntaxTree> ReadExternalProjectSyntaxTrees(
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
                    Log?.Invoke($"Warning: Could not read source context file '{fullPath}': {exception.Message}");
                    continue;
                }

                if (!sourceText.Contains("enum", StringComparison.Ordinal) &&
                    !sourceText.Contains("const", StringComparison.Ordinal) &&
                    !sourceText.Contains("global", StringComparison.Ordinal))
                    continue;

                var syntaxTree = CSharpSyntaxTree.ParseText(
                    sourceText,
                    CSharpParseOptions.Default,
                    path: fullPath);

                var root = syntaxTree.GetCompilationUnitRoot();
                if (root.Usings.Any(u => u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)) ||
                    root.DescendantNodes().Any(node => node is EnumDeclarationSyntax ||
                        node is FieldDeclarationSyntax field && field.Modifiers.Any(SyntaxKind.ConstKeyword)))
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
        foreach (var file in projectRoot.EnumerateFiles("*.cs"))
            yield return file;

        foreach (var directory in projectRoot.EnumerateDirectories())
        {
            if (directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                directory.Name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                directory.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                directory.EnumerateFiles("*.csproj").Any())
                continue;

            foreach (var file in EnumerateProjectSourceFiles(directory))
                yield return file;
        }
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
