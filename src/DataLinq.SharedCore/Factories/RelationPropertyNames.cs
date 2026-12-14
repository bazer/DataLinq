using System;
using System.Collections.Generic;
using DataLinq.Metadata;

namespace DataLinq.Core.Factories;

// The database parser reserves declarations already in the model. Regeneration
// starts with the merged scalars and reserves preserved navigations first.
internal sealed class RelationPropertyNames
{
    private readonly Dictionary<string, string> members = new(StringComparer.Ordinal);
    private readonly string modelName;
    private readonly string immutableName;

    internal RelationPropertyNames(ModelDefinition model, bool includeRelations = true)
    {
        modelName = model.CsType.Name;
        immutableName = "Immutable" + modelName;
        ReserveGeneratedMembers(model);

        foreach (var property in model.ValueProperties.Values)
        {
            var name = property.PropertyName;
            members[name] = "value property";
            members[GeneratedMemberNames.ColumnIndex(name)] = "generated column index";
            members[GeneratedMemberNames.ColumnHandle(name)] = "generated column handle";
            if (GeneratedMemberNames.HasBackingField(property))
                members["_" + name] = "generated backing field";
            if (property.EnumProperty is { DeclaredInModelFile: true, DeclaredInClass: true })
                members[property.CsType.Name] = "nested enum";
        }

        if (includeRelations)
            foreach (var relation in model.RelationProperties.Values)
                Reserve(relation);
    }

    private void ReserveGeneratedMembers(ModelDefinition model)
    {
        // WriteBaseClassPartial and ImmutableModelFileContents both declare members
        // alongside navigation properties. Only tables have key lookups and Mutate.
        const string kind = "generated model member";
        members["DataLinqGeneratedModel"] = kind;
        members["DataLinqModel"] = kind;
        members["SetDataLinqGeneratedModel"] = kind;
        members["NewDataLinqImmutableInstance"] = kind;
        members["NewDataLinqReadImmutableInstance"] = kind;
        if (model.TableModel?.Table is not { Type: TableType.Table } table)
            return;

        members["Mutate"] = kind;
        if (table.PrimaryKeyColumns.Count == 0)
            return;
        members["Get"] = kind;
        members["GetAsync"] = kind;
        if (table.PrimaryKeyShape.HasScalarConverter)
            return;
        members["TryCreateDataLinqPrimaryKey"] = kind;
        members["DataLinqProviderKeyRowStoreAccessor"] = kind;
        if (table.PrimaryKeyColumns.Count > 1)
            members["DataLinqPrimaryKey"] = kind;
    }

    internal void Reserve(RelationProperty relation)
    {
        var name = relation.PropertyName;
        members[name] = "relation property";
        members["_" + name] = "generated backing field";
        members[GeneratedMemberNames.RelationHandle(name)] = "generated relation handle";
        if (HasAsyncMethod(relation))
            members[name + "Async"] = "async navigation method";
    }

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

    internal RelationNameConflict? Conflict(string name, RelationPartType type)
    {
        // Properties and async methods occur in both classes. Only the immutable
        // class declares the backing field, and only the base declares the handle.
        var conflict = NavigationConflict(name)
            ?? (type == RelationPartType.ForeignKey ? NavigationConflict(name + "Async") : null)
            ?? MemberConflict("_" + name);
        if (conflict is not null)
            return conflict;

        var handle = GeneratedMemberNames.RelationHandle(name);
        return handle == modelName ? new(handle, "enclosing model type") : MemberConflict(handle);
    }

    private RelationNameConflict? NavigationConflict(string name)
    {
        if (name == modelName)
            return new(name, "enclosing model type");
        if (name == immutableName)
            return new(name, "enclosing immutable type");
        return MemberConflict(name);
    }

    private RelationNameConflict? MemberConflict(string name) =>
        members.TryGetValue(name, out var kind) ? new RelationNameConflict(name, kind) : null;

    // Explicit relations are already in the model when their foreign key is
    // processed later. Until then only their declared type distinguishes the two sides.
    private static bool HasAsyncMethod(RelationProperty relation) =>
        relation.RelationPart is { } part
            ? part.Type == RelationPartType.ForeignKey
            : !relation.CsType.Name.StartsWith("IImmutableRelation<", StringComparison.Ordinal);
}
