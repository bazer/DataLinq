using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DataLinq.Core.Factories.Models;

internal static class FileConstantValidation
{
    // Roslyn can supply a recovered constant even for an invalid conversion in
    // another file. Check only the declarations on which this expression depends.
    internal static string? GetError(SemanticModel model, SyntaxNode expression)
    {
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<SyntaxNode>();
        pending.Push(expression);
        while (pending.Count != 0)
        {
            var node = pending.Pop();
            var current = node.SyntaxTree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(node.SyntaxTree);
            if (DependsOnConditionalSource(current, node))
                return $"Conditional compilation affects '{node}' in {node.SyntaxTree.FilePath}.";
            if (current.GetDiagnostics(node.Span).FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is { } error)
                return error.ToString();

            foreach (var name in node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                if (current.GetSymbolInfo(name).Symbol is not IFieldSymbol { IsConst: true } field || !seen.Add(field))
                    continue;

                foreach (var reference in field.DeclaringSyntaxReferences)
                {
                    var declaration = reference.GetSyntax();
                    pending.Push(declaration);
                    if (declaration is VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax variables })
                        pending.Push(variables.Type);
                }
            }
        }
        return null;
    }

    internal static bool DependsOnConditionalSource(SemanticModel model, SyntaxNode node)
    {
        if (DependsOnConditionalSource(node))
            return true;

        // Only a simple name can depend on an import. Include global usings
        // from other trees, and ignore imports unrelated to the bound names.
        var scopes = model.GetImportScopes(node.SpanStart);
        foreach (var name in node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
        {
            if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name ||
                name.Parent is QualifiedNameSyntax qualified && qualified.Right == name ||
                name.Parent is AliasQualifiedNameSyntax aliasName && aliasName.Name == name)
                continue;

            if (name is IdentifierNameSyntax identifier && model.GetAliasInfo(identifier) is { } alias)
            {
                if (alias.DeclaringSyntaxReferences.Any(r => DependsOnConditionalSource(r.GetSyntax())))
                    return true;
                continue;
            }

            var symbol = model.GetSymbolInfo(name).Symbol;
            if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
                symbol = constructor.ContainingType;
            if (symbol?.ContainingSymbol is not INamespaceOrTypeSymbol container)
                continue;

            foreach (var scope in scopes)
            foreach (var import in scope.Imports)
            {
                if (SymbolEqualityComparer.Default.Equals(import.NamespaceOrType, container) &&
                    import.DeclaringSyntaxReference is { } reference && DependsOnConditionalSource(reference.GetSyntax()))
                    return true;
            }
        }
        return false;
    }

    internal static bool DependsOnConditionalSource(SyntaxNode node)
    {
        var root = node.SyntaxTree.GetRoot();
        if (!root.ContainsDirectives)
            return false;

        var depth = 0;
        foreach (var trivia in root.DescendantTrivia())
        {
            if (trivia.SpanStart >= node.Span.End)
                break;
            if (trivia.IsKind(SyntaxKind.IfDirectiveTrivia))
                depth++;
            else if (trivia.IsKind(SyntaxKind.EndIfDirectiveTrivia))
                depth--;
            if (depth > 0 && trivia.SpanStart >= node.SpanStart)
                return true;
        }
        return depth != 0;
    }
}
