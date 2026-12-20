using System.Globalization;
using System.Text;

namespace ShaderLoader.Decompile;

// Text of HLSL expressions, shared by the printer and the edits.
internal static class HlslText
{
    public static readonly string[] ComponentNames = { "x", "y", "z", "w" };

    private static readonly HashSet<string> Reserved = new HashSet<string>
    {
        "sample", "point", "line", "triangle", "texture", "sampler", "in", "out", "inout", "linear", "centroid",
        "precise", "shared", "static", "uniform", "vector", "matrix", "string", "pass", "technique", "compile",
        "register", "packoffset", "main", "run", "msk", "icb", "half", "double", "dword", "row_major", "column_major",
    };

    // A name made safe as an HLSL identifier.
    public static string Identifier(string name)
    {
        var text = new StringBuilder();
        foreach (char c in name)
        {
            text.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }
        string identifier = text.ToString();
        if (identifier.Length == 0 || char.IsDigit(identifier[0]) || Reserved.Contains(identifier))
        {
            identifier = "_" + identifier;
        }
        return identifier;
    }

    // The component letters of a swizzle: { 2, 0 } is "zx".
    public static string Swizzle(int[] components)
    {
        var text = new StringBuilder();
        foreach (int component in components)
        {
            text.Append(ComponentNames[component]);
        }
        return text.ToString();
    }

    // float, float3, uint4 ...
    public static string TypeName(ScalarType type, int count)
    {
        string name = type == ScalarType.Int ? "int" : type == ScalarType.UInt ? "uint" : "float";
        return count == 1 ? name : $"{name}{count}";
    }

    public static string Vector(ScalarType type, IList<string> parts) =>
        parts.Count == 1 ? parts[0] : $"{TypeName(type, parts.Count)}({string.Join(", ", parts)})";

    // The bits of an expression read as another type.
    public static string Cast(string expression, ScalarType from, ScalarType to)
    {
        if (from == to)
        {
            return expression;
        }
        return to switch
        {
            ScalarType.Float => $"asfloat({expression})",
            ScalarType.Int => $"asint({expression})",
            _ => $"asuint({expression})",
        };
    }

    // A scalar repeated to n components: x.xxx
    public static string Broadcast(string scalar, int count) => count == 1 ? scalar : $"{scalar}.{new string('x', count)}";

    // The expression in parentheses unless it is a name or a member access.
    public static string Paren(string expression)
    {
        foreach (char c in expression)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_' || c == '.'))
            {
                return $"({expression})";
            }
        }
        return expression;
    }

    // The literal of a constant of these bits, as the type.
    public static string Literal(uint bits, ScalarType type)
    {
        switch (type)
        {
            case ScalarType.Int:
                return bits == 0x80000000u ? "asint(0x80000000u)" : ((int)bits < 0 ? $"({(int)bits})" : $"{(int)bits}");
            case ScalarType.UInt:
                return bits < 0x10000u ? $"{bits}u" : $"0x{bits:x8}u";
            default:
                return FloatLiteral(bits);
        }
    }

    private static string FloatLiteral(uint bits)
    {
        float value = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
        bool denormal = (bits & 0x7f800000u) == 0 && (bits & 0x007fffffu) != 0;
        if (float.IsNaN(value) || float.IsInfinity(value) || denormal || bits == 0x80000000u)
        {
            return $"asfloat(0x{bits:x8}u)";
        }
        foreach (string format in new[] { "R", "G9" })
        {
            string text = value.ToString(format, CultureInfo.InvariantCulture).Replace("E", "e");
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                && BitConverter.ToUInt32(BitConverter.GetBytes(parsed), 0) == bits)
            {
                if (text.IndexOf('.') < 0 && text.IndexOf('e') < 0)
                {
                    text += ".0";
                }
                return value < 0 ? $"({text})" : text;
            }
        }
        return $"asfloat(0x{bits:x8}u)";
    }
}
