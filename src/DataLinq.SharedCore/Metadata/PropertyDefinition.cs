using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DataLinq.Attributes;
using DataLinq.Interfaces;

namespace DataLinq.Metadata;

public enum PropertyType
{
    Value,
    Relation
}

public abstract class PropertyDefinition(string propertyName, CsTypeDeclaration csType, ModelDefinition model, IEnumerable<Attribute> attributes) : IDefinition
{
    private MetadataCollection<Attribute> attributeArray = new(attributes);

    public MetadataCollection<Attribute> Attributes => attributeArray;
    public bool IsFrozen { get; private set; }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetAttributes(IEnumerable<Attribute> attributes)
    {
        SetAttributesCore(attributes);
    }

    internal void SetAttributesCore(IEnumerable<Attribute> attributes)
    {
        ThrowIfFrozen();
        attributeArray = new MetadataCollection<Attribute>(attributes);
    }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void AddAttribute(Attribute attribute)
    {
        AddAttributeCore(attribute);
    }

    internal void AddAttributeCore(Attribute attribute)
    {
        ThrowIfFrozen();
        attributeArray = new MetadataCollection<Attribute>(attributeArray.Append(attribute));
    }

    public string PropertyName { get; private set; } = propertyName;

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetPropertyName(string propertyName)
    {
        SetPropertyNameCore(propertyName);
    }

    internal void SetPropertyNameCore(string propertyName)
    {
        ThrowIfFrozen();
        PropertyName = propertyName;
    }

    public CsTypeDeclaration CsType { get; private set; } = csType;

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetCsType(CsTypeDeclaration csType)
    {
        SetCsTypeCore(csType);
    }

    internal void SetCsTypeCore(CsTypeDeclaration csType)
    {
        ThrowIfFrozen();
        CsType = csType;
    }

    public bool CsNullable { get; private set; }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetCsNullable(bool csNullable = true)
    {
        SetCsNullableCore(csNullable);
    }

    internal void SetCsNullableCore(bool csNullable = true)
    {
        ThrowIfFrozen();
        CsNullable = csNullable;
    }

    public ModelDefinition Model { get; private set; } = model;
    public PropertyType Type { get; protected private set; }
    public PropertySourceInfo? SourceInfo { get; private set; }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetSourceInfo(PropertySourceInfo sourceInfo)
    {
        SetSourceInfoCore(sourceInfo);
    }

    internal void SetSourceInfoCore(PropertySourceInfo sourceInfo)
    {
        ThrowIfFrozen();
        SourceInfo = sourceInfo;
    }

    private Dictionary<Attribute, SourceTextSpan>? attributeSourceSpans;

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetAttributeSourceSpan(Attribute attribute, SourceTextSpan sourceSpan)
    {
        SetAttributeSourceSpanCore(attribute, sourceSpan);
    }

    internal void SetAttributeSourceSpanCore(Attribute attribute, SourceTextSpan sourceSpan)
    {
        ThrowIfFrozen();
        attributeSourceSpans ??= new Dictionary<Attribute, SourceTextSpan>(AttributeReferenceEqualityComparer.Instance);
        attributeSourceSpans[attribute] = sourceSpan;
    }

    public SourceLocation? GetAttributeSourceLocation(Attribute attribute)
    {
        if (!CsFile.HasValue ||
            attributeSourceSpans is null ||
            !attributeSourceSpans.TryGetValue(attribute, out var sourceSpan))
            return null;

        return new SourceLocation(CsFile.Value, sourceSpan);
    }

    public CsFileDeclaration? CsFile => Model?.CsFile;

    public override string ToString() => $"Property: {CsType.Name} {PropertyName}";

    internal void Freeze()
    {
        if (IsFrozen)
            return;

        IsFrozen = true;

        foreach (var defaultAttribute in attributeArray.OfType<DefaultAttribute>())
            defaultAttribute.Freeze();
    }

    protected void ThrowIfFrozen() => MetadataMutationGuard.ThrowIfFrozen(IsFrozen, this);

}

public class ValueProperty : PropertyDefinition
{
    public ColumnDefinition Column { get; private set; } = null!;

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetColumn(ColumnDefinition column)
    {
        SetColumnCore(column);
    }

    internal void SetColumnCore(ColumnDefinition column)
    {
        ThrowIfFrozen();
        Column = column;
    }

    public int? CsSize { get; private set; }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetCsSize(int? csSize)
    {
        SetCsSizeCore(csSize);
    }

    internal void SetCsSizeCore(int? csSize)
    {
        ThrowIfFrozen();
        CsSize = csSize;
    }

    public EnumProperty? EnumProperty { get; private set; }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetEnumProperty(EnumProperty enumProperty)
    {
        SetEnumPropertyCore(enumProperty);
    }

    internal void SetEnumPropertyCore(EnumProperty enumProperty)
    {
        ThrowIfFrozen();
        EnumProperty = enumProperty;
    }

    internal void ClearEnumPropertyCore()
    {
        ThrowIfFrozen();
        EnumProperty = null;
    }

    public ValueProperty(string propertyName, CsTypeDeclaration csType, ModelDefinition model, IEnumerable<Attribute> attributes) : base(propertyName, csType, model, attributes)
    {
        Type = PropertyType.Value;
    }

    public bool HasDefaultValue() => Attributes.Any(x => x is DefaultAttribute);

    public DefaultAttribute? GetDefaultAttribute() => Attributes
            .Where(x => x is DefaultAttribute)
            .Select(x => x as DefaultAttribute)
            .FirstOrDefault();

    public string? GetDefaultValue()
    {
        var defaultAttr = GetDefaultAttribute();

        if (defaultAttr is DefaultCurrentTimestampAttribute)
            return CurrentTimestampExpression(string.Empty);

        if (defaultAttr is DefaultNewUUIDAttribute defaultNewUUID)
        {
            if (CsType.Name is not ("Guid" or "System.Guid" or "global::System.Guid"))
                throw new InvalidOperationException($"DefaultNewUUIDAttribute can only be used with Guid type, but found {CsType.Name}.");

            return defaultNewUUID.Version switch
            {
                UUIDVersion.Version4 => "global::System.Guid.NewGuid()",
                UUIDVersion.Version7 => "global::DataLinq.Instances.GeneratedDefaultValueFactory.CreateVersion7Guid()",
                _ => throw new NotImplementedException(),
            };
        }
        else if (defaultAttr is DefaultSqlAttribute)
        {
            return null;
        }

        return defaultAttr?.Value.ToString();
    }

    private string CurrentTimestampExpression(string prefix) => CsType.Name switch
    {
        "DateOnly" => $"{prefix}DateOnly.FromDateTime({prefix}DateTime.Now)",
        "TimeOnly" => $"{prefix}TimeOnly.FromDateTime({prefix}DateTime.Now)",
        _ => $"{prefix}DateTime.Now"
    };

    public string? GetDefaultValueCode()
    {
        var defaultAttr = GetDefaultAttribute();

        if (defaultAttr is DefaultCurrentTimestampAttribute)
            return CurrentTimestampExpression("global::System.");

        if (defaultAttr is DefaultNewUUIDAttribute)
            return GetDefaultValue();

        if (defaultAttr is DefaultSqlAttribute)
            return null;

        if (defaultAttr == null)
            return null;

        if (!string.IsNullOrWhiteSpace(defaultAttr.CodeExpression))
            return defaultAttr.CodeExpression;

        if (defaultAttr.Value is Guid guid)
            return $"global::System.Guid.Parse({CSharpLiteralFormatter.FormatString(guid.ToString("D"))})";

        if (defaultAttr.Value is DateTime date)
            return $"new global::System.DateTime({date.Ticks.ToString(CultureInfo.InvariantCulture)}L, global::System.DateTimeKind.{date.Kind})";
        if (defaultAttr.Value is DateTimeOffset offset)
            return $"new global::System.DateTimeOffset({offset.Ticks.ToString(CultureInfo.InvariantCulture)}L, global::System.TimeSpan.FromTicks({offset.Offset.Ticks.ToString(CultureInfo.InvariantCulture)}L))";

        if (EnumProperty != null)
            return FormatEnumDefaultValue(defaultAttr.Value);

        return FormatDefaultValueForPropertyType(defaultAttr.Value);
    }

    internal string[] GetEnumDefaultMemberAccessRoots()
    {
        if (EnumProperty is not { } enumProperty || GetDefaultAttribute() is not { } attribute ||
            attribute is DefaultCurrentTimestampAttribute or DefaultNewUUIDAttribute or DefaultSqlAttribute)
            return [];

        if (!string.IsNullOrWhiteSpace(attribute.CodeExpression))
            return attribute.MemberAccessRoots;

        // A nested enum is qualified by the already reserved model name. An
        // unnamed numeric value emits a cast, which only looks up a type.
        if (enumProperty.DeclaredInClass || attribute.Value is DateTime or not IConvertible)
            return [];

        try
        {
            return ResolveEnumDefault(attribute.Value).memberName is null ? [] : [CsType.Name];
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            // Leave invalid defaults to normal default validation and formatting.
            return [];
        }
    }

    private (int numericValue, string? memberName) ResolveEnumDefault(object value)
    {
        var numericValue = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        var member = EnumProperty!.Value.CsValuesOrDbValues.FirstOrDefault(x => x.value == numericValue);
        return (numericValue, member.name);
    }

    private string FormatEnumDefaultValue(object value)
    {
        var enumProperty = EnumProperty!.Value;
        var enumTypeName = $"{(enumProperty.DeclaredInClass ? $"{Model.CsType.Name}." : "")}{CsType.Name}";
        var (numericValue, memberName) = ResolveEnumDefault(value);

        if (memberName != null)
            return $"{enumTypeName}.{memberName}";

        return $"({enumTypeName}){numericValue.ToString(CultureInfo.InvariantCulture)}";
    }

    private string FormatDefaultValueForPropertyType(object value)
    {
        return CsType.Name switch
        {
            "string" => CSharpLiteralFormatter.FormatString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
            "char" => CSharpLiteralFormatter.FormatChar(Convert.ToChar(value, CultureInfo.InvariantCulture)),
            "bool" => Convert.ToBoolean(value, CultureInfo.InvariantCulture) ? "true" : "false",
            "sbyte" => $"(sbyte){Convert.ToSByte(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}",
            "byte" => $"(byte){Convert.ToByte(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}",
            "short" => $"(short){Convert.ToInt16(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}",
            "ushort" => $"(ushort){Convert.ToUInt16(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}",
            "int" => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            "uint" => $"{Convert.ToUInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}U",
            "long" => $"{Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}L",
            "ulong" => $"{Convert.ToUInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}UL",
            "float" => CSharpLiteralFormatter.FormatSingle(Convert.ToSingle(value, CultureInfo.InvariantCulture)),
            "double" => CSharpLiteralFormatter.FormatDouble(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            "decimal" or "System.Decimal" or "global::System.Decimal" => $"{Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)}M",
            "DateTime" => $"DateTime.Parse({CSharpLiteralFormatter.FormatString(((DateTime)value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))})",
            "DateTimeOffset" => $"DateTimeOffset.Parse({CSharpLiteralFormatter.FormatString(((DateTimeOffset)value).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))})",
            "TimeSpan" => $"global::System.TimeSpan.FromTicks({((TimeSpan)value).Ticks.ToString(CultureInfo.InvariantCulture)}L)",
            "DateOnly" => $"DateOnly.Parse({CSharpLiteralFormatter.FormatString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)})",
            "TimeOnly" => $"TimeOnly.Parse({CSharpLiteralFormatter.FormatString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)})",
            "Guid" or "System.Guid" or "global::System.Guid" => $"global::System.Guid.Parse({CSharpLiteralFormatter.FormatString(((Guid)value).ToString("D"))})",
            _ => value.ToString() ?? string.Empty,
        };
    }
}

public record struct EnumProperty
{
    private readonly MetadataCollection<(string name, int value)>? dbEnumValues;
    private readonly MetadataCollection<(string name, int value)>? csEnumValues;

    public EnumProperty(
        IEnumerable<(string name, int value)>? enumValues = null,
        IEnumerable<(string name, int value)>? csEnumValues = null,
        bool declaredInClass = true,
        bool declaredInModelFile = true)
    {
        dbEnumValues = new MetadataCollection<(string name, int value)>(enumValues ?? []);
        this.csEnumValues = new MetadataCollection<(string name, int value)>(csEnumValues ?? []);
        DeclaredInClass = declaredInClass;
        DeclaredInModelFile = declaredInModelFile;
    }

    public MetadataCollection<(string name, int value)> DbEnumValues =>
        dbEnumValues ?? MetadataCollection<(string name, int value)>.Empty;

    public MetadataCollection<(string name, int value)> CsEnumValues =>
        csEnumValues ?? MetadataCollection<(string name, int value)>.Empty;

    public MetadataCollection<(string name, int value)> CsValuesOrDbValues =>
        CsEnumValues.Count > 0 ? CsEnumValues : DbEnumValues;

    public MetadataCollection<(string name, int value)> DbValuesOrCsValues =>
        DbEnumValues.Count > 0 ? DbEnumValues : CsEnumValues;

    public bool DeclaredInClass { get; }

    public bool DeclaredInModelFile { get; }

    public EnumProperty WithDeclaredInModelFile(bool declaredInModelFile) =>
        new(DbEnumValues, CsEnumValues, DeclaredInClass, declaredInModelFile);
}

internal sealed record RelationNameConflict(string Member, string Kind)
{
    internal string DescribeMember(string propertyName)
    {
        if (Member == propertyName)
            return $"'{Member}'";
        if (Member == propertyName + "Async")
            return $"the generated method '{Member}'";
        if (Member == "_" + propertyName)
            return $"the generated backing field '{Member}'";
        if (Member == "get_" + propertyName)
            return $"the generated getter '{Member}'";
        if (Member == "set_" + propertyName)
            return $"the reserved setter name '{Member}'";
        if (Member.StartsWith("get_", StringComparison.Ordinal))
            return $"the generated relation handle getter '{Member}'";
        if (Member.StartsWith("set_", StringComparison.Ordinal))
            return $"the generated relation handle setter '{Member}'";
        return $"the generated relation handle '{Member}'";
    }
}

public class RelationProperty : PropertyDefinition
{
    // Null for a declaration supplied by the user or preserved from existing source.
    internal string? PreferredGeneratedName { get; private set; }

    // Keep the original cause even if a subsequent model rename removes the conflict.
    internal RelationNameConflict? GeneratedNameConflict { get; private set; }

    internal void SetGeneratedNameCore(string name, string preferred, RelationNameConflict? conflict)
    {
        SetPropertyNameCore(name);
        PreferredGeneratedName = preferred;
        GeneratedNameConflict = conflict;
    }

    internal void CopyNameOriginCore(RelationProperty source)
    {
        ThrowIfFrozen();
        PreferredGeneratedName = source.PreferredGeneratedName;
        GeneratedNameConflict = source.GeneratedNameConflict;
    }

    public RelationPart RelationPart { get; private set; } = null!;

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetRelationPart(RelationPart relationPart)
    {
        SetRelationPartCore(relationPart);
    }

    internal void SetRelationPartCore(RelationPart relationPart)
    {
        ThrowIfFrozen();
        RelationPart = relationPart;
    }

    public string? RelationName { get; private set; }

    [Obsolete(MetadataMutationGuard.PublicMutationObsoleteMessage)]
    public void SetRelationName(string? relationName)
    {
        SetRelationNameCore(relationName);
    }

    internal void SetRelationNameCore(string? relationName)
    {
        ThrowIfFrozen();
        RelationName = relationName;
    }

    public RelationProperty(string propertyName, CsTypeDeclaration csType, ModelDefinition model, IEnumerable<Attribute> attributes) : base(propertyName, csType, model, attributes)
    {
        Type = PropertyType.Relation;

        // Find the RelationAttribute among the provided attributes and set the RelationName.
        var relationAttribute = attributes.OfType<RelationAttribute>().FirstOrDefault();
        if (relationAttribute?.Name != null)
        {
            this.RelationName = relationAttribute.Name;
        }
    }
}
