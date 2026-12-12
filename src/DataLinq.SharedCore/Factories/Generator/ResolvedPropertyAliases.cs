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
    object? DefaultValue)
{
    internal static string Expand(string text, SyntaxNode source, IdentifierNameSyntax id, string target)
    {
        var end = id.Span.End;
        if (id.Parent is AliasQualifiedNameSyntax qualified && qualified.Alias == id)
        {
            end = qualified.ColonColonToken.Span.End;
            target += ".";
        }
        var start = id.SpanStart - source.SpanStart;
        return text.Remove(start, end - id.SpanStart).Insert(start, target);
    }
}
