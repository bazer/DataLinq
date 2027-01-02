using System;
using System.Collections.Generic;
using DataLinq.Metadata;

namespace DataLinq.Core.Factories;

// The database parser reserves declarations already in the model. Regeneration
// starts with the merged scalars and reserves preserved navigations first.
internal sealed class RelationPropertyNames
{
    private readonly Dictionary<string, string> members = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> accessorNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> nestedEnums = new(StringComparer.Ordinal);
    private readonly HashSet<string> enumDefaultNames = new(StringComparer.Ordinal);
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
            ReserveProperty(name, "value property");
            members[GeneratedMemberNames.ColumnIndex(name)] = "generated column index";
            ReserveProperty(GeneratedMemberNames.ColumnHandle(name), "generated column handle", hasSetter: true);
            if (GeneratedMemberNames.HasBackingField(property))
                members["_" + name] = "generated backing field";
            if (property.EnumProperty is { DeclaredInModelFile: true, DeclaredInClass: true })
                nestedEnums.Add(property.CsType.Name);
            if (property.EnumProperty.HasValue)
                enumDefaultNames.UnionWith(property.GetEnumDefaultMemberAccessRoots());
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
        ReserveProperty("DataLinqModel", kind);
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

    // C# reserves both accessor names against other properties even for a
    // getter-only property. Async methods can overload a parameterless getter.
    private void ReserveProperty(string name, string kind, bool hasSetter = false)
    {
        members[name] = kind;
        accessorNames["get_" + name] = kind + " getter";
        accessorNames["set_" + name] = kind + (hasSetter ? " setter" : " reserved setter name");
    }

    internal void Reserve(RelationProperty relation)
    {
        var name = relation.PropertyName;
        ReserveProperty(name, "relation property");
        members["_" + name] = "generated backing field";
        ReserveProperty(GeneratedMemberNames.RelationHandle(name), "generated relation handle", hasSetter: true);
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

    internal RelationNameConflict? Conflict(string name, RelationPartType type, bool preserving = false)
    {
        // Properties and async methods occur in both classes. Only the immutable
        // class declares the backing field, and only the base declares the handle.
        var conflict = NavigationConflict(name)
            ?? (accessorNames.TryGetValue(name, out var kind) ? new RelationNameConflict(name, kind) : null)
            ?? AccessorConflict(name, hasSetter: false)
            ?? (type == RelationPartType.ForeignKey ? NavigationConflict(name + "Async") : null)
            // An existing immutable field may hide a base enum. Avoid new hiding warnings.
            ?? MemberConflict("_" + name, includeNestedEnums: !preserving);
        if (conflict is not null)
            return conflict;

        var handle = GeneratedMemberNames.RelationHandle(name);
        return handle == modelName ? new(handle, "enclosing model type") : ModelMemberConflict(handle)
            ?? AccessorConflict(handle, hasSetter: true);
    }

    private RelationNameConflict? AccessorConflict(string property, bool hasSetter)
    {
        var getter = "get_" + property;
        var setter = "set_" + property;
        // Only emitted accessors can match the enclosing class name.
        if (getter == modelName || (hasSetter && setter == modelName))
            return new(modelName, "enclosing model type");

        return NonMethodConflict(getter) ?? NonMethodConflict(setter);
    }

    private RelationNameConflict? NonMethodConflict(string name)
    {
        var conflict = MemberConflict(name);
        return conflict?.Kind == "async navigation method" ? null : conflict;
    }

    private RelationNameConflict? NavigationConflict(string name)
    {
        if (name == modelName)
            return new(name, "enclosing model type");
        if (name == immutableName)
            return new(name, "enclosing immutable type");
        return ModelMemberConflict(name);
    }

    private RelationNameConflict? ModelMemberConflict(string name)
    {
        return MemberConflict(name) ?? (enumDefaultNames.Contains(name) ? new(name, "enum used in a default") : null);
    }

    private RelationNameConflict? MemberConflict(string name, bool includeNestedEnums = true)
    {
        if (members.TryGetValue(name, out var kind))
            return new(name, kind);
        return includeNestedEnums && nestedEnums.Contains(name) ? new(name, "nested enum") : null;
    }

    // Explicit relations are already in the model when their foreign key is
    // processed later. Until then only their declared type distinguishes the two sides.
    private static bool HasAsyncMethod(RelationProperty relation) =>
        relation.RelationPart is { } part
            ? part.Type == RelationPartType.ForeignKey
            : !relation.CsType.Name.StartsWith("IImmutableRelation<", StringComparison.Ordinal);
}
