using System;
using System.Collections.Generic;
using System.Linq;
using DataLinq.Attributes;
using DataLinq.ErrorHandling;
using DataLinq.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DataLinq.Core.Factories.Models;

// Lives only for a regeneration plan. Never retain a Roslyn compilation in metadata.
internal sealed class FileTypeDeclarations
{
    private readonly Dictionary<TypeAttribute, (SemanticModel Model, AttributeSyntax Syntax)> originals =
        new(ReferenceEqualityComparer.Instance);

    internal void Record(SemanticModel model, AttributeSyntax syntax, TypeAttribute value) =>
        originals[value] = (model, syntax);

    internal static TypeAttribute? Resolve(SemanticModel model, AttributeSyntax syntax)
    {
        if (syntax.FirstAncestorOrSelf<PropertyDeclarationSyntax>() is not { } property ||
            model.GetDeclaredSymbol(property) is not IPropertySymbol symbol ||
            FileConstantValidation.GetError(model, syntax) != null)
            return null;

        var attribute = symbol.GetAttributes().FirstOrDefault(a =>
            a.ApplicationSyntaxReference?.SyntaxTree == syntax.SyntaxTree &&
            a.ApplicationSyntaxReference.Span == syntax.Span);
        return attribute != null && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
            model.Compilation.GetTypeByMetadataName(typeof(TypeAttribute).FullName!))
            ? TypeAttributeConstantResolver.Resolve(attribute) : null;
    }

    // Constructor binding is needed for named arguments and suffixed numbers
    // even when regeneration should still take the live schema's literals.
    internal static bool HasExpression(SemanticModel model, AttributeSyntax syntax)
    {
        foreach (var argument in syntax.ArgumentList!.Arguments)
        {
            if (argument.Expression is LiteralExpressionSyntax)
                continue;

            if (argument.Expression is MemberAccessExpressionSyntax member &&
                member.Expression.ToString() is "DatabaseType" or "DataLinq.DatabaseType" or "global::DataLinq.DatabaseType" &&
                model.GetSymbolInfo(member).Symbol is IFieldSymbol field &&
                SymbolEqualityComparer.Default.Equals(field.ContainingType,
                    model.Compilation.GetTypeByMetadataName(typeof(DatabaseType).FullName!)) &&
                !member.Expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                    .Any(name => model.GetAliasInfo(name) is { DeclaringSyntaxReferences.Length: > 0 }))
                continue;

            return true;
        }
        return false;
    }

    // Rebind against the exact replacement set. A partial class or imported helper
    // can survive in a separate file, while a declaration in a write target can vanish.
    internal IDLOptionFailure? Validate(DatabaseDefinition source, DatabaseDefinition merged,
        List<(string path, string contents)> files)
    {
        if (originals.Count == 0)
            return null;

        var compilation = originals.Values.First().Model.Compilation;
        var rendered = files.Select(file => CSharpSyntaxTree.ParseText(file.contents, path: file.path)).ToArray();
        var paths = files.Select(file => file.path).ToHashSet(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var proposed = compilation.RemoveSyntaxTrees(compilation.SyntaxTrees.Where(tree => paths.Contains(tree.FilePath)))
            .AddSyntaxTrees(rendered);
        var properties = rendered.SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>())
            .ToLookup(p => (CsTypeDeclarationSyntax.GetNamespace(p), p.FirstAncestorOrSelf<TypeDeclarationSyntax>()!.Identifier.ValueText,
                p.Identifier.ValueText));

        foreach (var table in source.TableModels)
        foreach (var property in table.Model.ValueProperties.Values)
        foreach (var type in property.Attributes.OfType<TypeAttribute>())
        {
            if (!originals.TryGetValue(type, out var original))
                continue;

            var destination = merged.TableModels.FirstOrDefault(t => t.Table.DbName == table.Table.DbName);
            if (destination != null && destination.Table.TryGetColumnByDbName(property.Column.DbName, out var column))
            {
                var owner = destination.Model.CsType;
                var matches = properties[(owner.Namespace, owner.Name.TrimStart('@'), column.ValueProperty.PropertyName.TrimStart('@'))]
                    .SelectMany(p => p.AttributeLists.SelectMany(list => list.Attributes))
                    .Where(a => a.ToString() == type.SourceDeclaration).ToArray();
                if (matches.Length == 1)
                {
                    var model = proposed.GetSemanticModel(matches[0].SyntaxTree);
                    if (Resolve(model, matches[0]) is { } result && result.DatabaseType == type.DatabaseType &&
                        result.Name == type.Name && result.Length == type.Length && result.Decimals == type.Decimals &&
                        result.Signed == type.Signed &&
                        Fields(model, matches[0]).SequenceEqual(Fields(original.Model, original.Syntax)))
                        continue;
                }
            }

            return SyntaxParser.FailProperty(original.Syntax, DLFailureType.InvalidModel,
                $"Cannot preserve [{original.Syntax}] on '{table.Model.CsType.Name}.{property.PropertyName}'. " +
                "Check the mapped column and move required constants and imports outside files being replaced.");
        }
        return null;
    }

    private static IEnumerable<string> Fields(SemanticModel model, AttributeSyntax syntax) =>
        syntax.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Select(name => model.GetSymbolInfo(name).Symbol).OfType<IFieldSymbol>()
            .Select(field => field.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat));
}
