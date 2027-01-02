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
            if (DependsOnConditionalSource(node))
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

    private static bool DependsOnConditionalSource(SyntaxNode node)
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
