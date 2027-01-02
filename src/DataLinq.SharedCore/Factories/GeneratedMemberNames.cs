using DataLinq.Metadata;

namespace DataLinq.Core.Factories;

// The allocator and source generator must agree even when a C# identifier
// contains non-ASCII characters that are normalized in metadata handles.
internal static class GeneratedMemberNames
{
    internal static string ColumnIndex(string name) => $"DataLinqColumnIndex_{GetGeneratedIdentifierSuffix(name)}";
    internal static string ColumnHandle(string name) => $"DataLinqColumn_{GetGeneratedIdentifierSuffix(name)}";
    internal static string RelationHandle(string name) => $"DataLinqRelation_{GetGeneratedIdentifierSuffix(name)}";

    internal static bool HasBackingField(ValueProperty valueProperty) =>
        !(valueProperty.CsType.Type == typeof(byte[]) ||
          valueProperty.CsType.Name is "byte[]" or "System.Byte[]" ||
          (valueProperty.CsType.Namespace == "System" && valueProperty.CsType.Name == "Byte[]"));

    private static string GetGeneratedIdentifierSuffix(string name)
    {
        // Most identifiers already consist entirely of ASCII letters, digits and underscores.
        char[]? chars = null;
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
                continue;
            chars ??= name.ToCharArray();
            chars[i] = '_';
        }

        var suffix = chars is null ? name : new string(chars);
        return suffix.Length == 0 || char.IsDigit(suffix[0]) ? "_" + suffix : suffix;
    }
}
