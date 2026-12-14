using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DataLinq.Core.Factories;
using DataLinq.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DataLinq.SourceGenerators;

internal static class PropertyAliasResolver
{
    private static readonly SymbolDisplayFormat ModelFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly SymbolDisplayFormat AnnotatedDeclarationFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public static IReadOnlyDictionary<PropertyDeclarationSyntax, ResolvedPropertyAliases> Resolve(
        TypeDeclarationSyntax model, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        // A global alias can carry nested annotations from another file.
        // Emit them only when the model's nullable context allows them.
        var declarationFormat = (semanticModel.GetNullableContext(model.SpanStart) & NullableContext.AnnotationsEnabled) != 0
            ? AnnotatedDeclarationFormat
            : SymbolDisplayFormat.FullyQualifiedFormat;
        var result = new Dictionary<PropertyDeclarationSyntax, ResolvedPropertyAliases>();
        foreach (var property in model.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (!property.AttributeLists.SelectMany(list => list.Attributes).Any(SyntaxParser.IsModelPropertyAttribute))
                continue;

            var (defaultExpression, defaultValue) = ResolveDefault(property, semanticModel, cancellationToken);
            var syntax = property.Type is NullableTypeSyntax annotation ? annotation.ElementType : property.Type;
            var hasAlias = syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                .Any(id => GetAlias(id, semanticModel, cancellationToken) != null);
            // Regeneration can replace an alias with the simple enum name. Keep
            // its identity even when another model declares a namesake.
            var directEnum = !hasAlias && syntax is NameSyntax &&
                semanticModel.GetTypeInfo(syntax, cancellationToken).Type?.TypeKind == TypeKind.Enum;
            if ((!hasAlias && !directEnum) ||
                semanticModel.GetDeclaredSymbol(property, cancellationToken)?.Type is not { TypeKind: not TypeKind.Error } type)
            {
                if (defaultExpression != null)
                    result.Add(property, new(null, null, false, false, defaultExpression, defaultValue));
                continue;
            }

            var nullable = property.Type is NullableTypeSyntax;
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper)
            {
                type = wrapper.TypeArguments[0];
                nullable = true;
            }

            // Top-level nullability is emitted separately.
            var declaration = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(declarationFormat);
            var modelType = new CsTypeDeclaration(type.ToDisplayString(ModelFormat),
                type.ContainingNamespace?.ToDisplayString() ?? string.Empty, SourceModelSyntaxResolver.GetModelCsType(type));
            var enumIdentity = type.TypeKind == TypeKind.Enum &&
                type.OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is EnumDeclarationSyntax enumSyntax
                ? SyntaxParser.GetEnumDeclarationIdentity(enumSyntax) : null;
            result.Add(property, new(modelType, hasAlias || syntax is not IdentifierNameSyntax ? declaration : null,
                nullable, type.IsReferenceType, defaultExpression, defaultValue, enumIdentity));
        }
        return result;
    }

    public static IReadOnlyDictionary<ValueProperty, ResolvedPropertyAliases> BindToProperties(
        DatabaseDefinition database, IEnumerable<ModelDeclarationInput> declarations)
    {
        var propertyAliases = new Dictionary<ValueProperty, ResolvedPropertyAliases>();
        foreach (var declaration in declarations.Where(static declaration => declaration.Aliases.Count != 0))
        {
            var model = database.TableModels.FirstOrDefault(table =>
                table.Model.CsType.Namespace == declaration.Snapshot.Namespace &&
                table.Model.CsType.Name == declaration.Snapshot.Name)?.Model;
            if (model == null)
                continue;
            foreach (var item in declaration.Aliases)
                if (model.ValueProperties.TryGetValue(item.Key.Identifier.ValueText, out var property))
                    propertyAliases[property] = item.Value;
        }
        return propertyAliases;
    }

    private static IAliasSymbol? GetAlias(IdentifierNameSyntax id, SemanticModel model, CancellationToken token) =>
        id.Identifier.IsKind(SyntaxKind.GlobalKeyword) ? null : model.GetAliasInfo(id, token);

    private static (string? Expression, object? Value) ResolveDefault(
        PropertyDeclarationSyntax property, SemanticModel model, CancellationToken token)
    {
        var expression = SyntaxParser.GetDefaultValueExpression(property);
        if (expression == null)
            return default;

        object? constant = null;
        string? expanded = null;
        foreach (var id in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Reverse())
        {
            if (GetAlias(id, model, token) is not { Target: var target })
                continue;

            // SQL needs the value of the original expression. In particular,
            // expanding nameof(Alias) before evaluation changes its value.
            if (expanded == null && model.GetConstantValue(expression, token) is { HasValue: true } result)
            {
                constant = result.Value;
                if (constant is string value)
                    return (SymbolDisplay.FormatLiteral(value, quote: true), value);
            }

            // Apply replacements from the end so earlier source offsets remain valid.
            // A non-string default can still depend on the name of the alias itself.
            expanded ??= expression.ToString();
            if (ResolvedPropertyAliases.GetNameOfInvocation(id) is { } invocation &&
                model.GetConstantValue(invocation, token) is { HasValue: true, Value: string name })
                expanded = ResolvedPropertyAliases.Expand(expanded, expression, invocation, SymbolDisplay.FormatLiteral(name, quote: true));
            else
                expanded = ResolvedPropertyAliases.Expand(expanded, expression, id,
                    target.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }
        return (expanded, constant);
    }
}
