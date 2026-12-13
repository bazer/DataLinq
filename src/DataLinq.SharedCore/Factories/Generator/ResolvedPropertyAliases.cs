using DataLinq.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DataLinq.Core.Factories;

// The parser needs the logical model type (e.g. IImmutableRelation<Child>).
// Generated declarations need a spelling that also binds outside the source file.
internal readonly record struct ResolvedPropertyAliases(
    CsTypeDeclaration? Type,
    string? DeclarationName,
    bool IsNullable,
    bool IsReferenceType,
    string? DefaultExpression,
    object? DefaultValue,
    string? EnumDeclarationName = null)
{
    internal static InvocationExpressionSyntax? GetNameOfInvocation(IdentifierNameSyntax id) =>
        id.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation } &&
        invocation.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" } ? invocation : null;

    internal static string Expand(string text, SyntaxNode source, SyntaxNode use, string target)
    {
        var end = use.Span.End;
        if (use.Parent is AliasQualifiedNameSyntax qualified && qualified.Alias == use)
        {
            end = qualified.ColonColonToken.Span.End;
            target += ".";
        }
        var start = use.SpanStart - source.SpanStart;
        return text.Remove(start, end - use.SpanStart).Insert(start, target);
    }
}
