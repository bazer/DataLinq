using System;
using System.Collections.Generic;
using DataLinq.Metadata;

namespace DataLinq.Core.Factories;

// The database parser allocates against the model under construction. Regeneration
// first reserves preserved declarations, which can differ from the database names.
internal readonly struct RelationPropertyNames(
    ModelDefinition model, IReadOnlyDictionary<string, RelationProperty> relations)
{
    internal RelationPropertyNames(ModelDefinition model) : this(model, model.RelationProperties) { }

    internal string Resolve(string preferred, RelationPartType type)
    {
        if (Conflict(preferred, type) is null)
            return preferred;

        var fallback = $"{preferred}Relation";
        if (Conflict(fallback, type) is null)
            return fallback;

        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{fallback}{suffix}";
            if (Conflict(candidate, type) is null)
                return candidate;
        }
    }

    internal string? Conflict(string name, RelationPartType type)
    {
        var conflict = MemberConflict(name);
        if (conflict is not null || type != RelationPartType.ForeignKey)
            return conflict;

        // A foreign-key property also emits a method in both partial classes.
        return MemberConflict(name + "Async") is null ? null : "async navigation conflict";
    }

    private string? MemberConflict(string name)
    {
        if (name == model.CsType.Name)
            return "enclosing model type";
        if (name == "Immutable" + model.CsType.Name)
            return "enclosing immutable type";
        if (model.ValueProperties.ContainsKey(name))
            return "value property";
        if (relations.ContainsKey(name))
            return "relation property";

        const string suffix = "Async";
        if (name.EndsWith(suffix, StringComparison.Ordinal) &&
            relations.TryGetValue(name.Substring(0, name.Length - suffix.Length), out var relation) &&
            HasAsyncMethod(relation))
            return "async navigation method";

        return null;
    }

    // Explicit relations are already in the model when their foreign key is
    // processed later. Until then only their declared type distinguishes the two sides.
    private static bool HasAsyncMethod(RelationProperty relation) =>
        relation.RelationPart is { } part
            ? part.Type == RelationPartType.ForeignKey
            : !relation.CsType.Name.StartsWith("IImmutableRelation<", StringComparison.Ordinal);
}
