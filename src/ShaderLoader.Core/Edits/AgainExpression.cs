using System.Globalization;
using static ShaderLoader.Decompile.ScalarType;

namespace ShaderLoader.Edits;

// Value.Again: a value computed again with an expression in place of one of its inputs.
internal static class AgainExpression
{
    // The HLSL of `value` with `expression` in place of `from`. Between the two only float arithmetic with constants is allowed.
    public static string Of(Program program, Node value, Node from, string expression)
    {
        var reachesFrom = new Dictionary<Node, bool>();
        bool Reaches(Node node)
        {
            if (!reachesFrom.TryGetValue(node, out bool reaches))
            {
                reaches = node == from || node.Args.Any(Reaches);
                reachesFrom[node] = reaches;
            }
            return reaches;
        }
        if (!Reaches(value))
        {
            throw program.Fail($"Again: the value ({Name(value)}) does not depend on the value to replace ({Name(from)})");
        }
        string Text(Node node)
        {
            if (node == from)
            {
                return "(" + expression + ")";
            }
            if (!Reaches(node))
            {
                if (node.Kind == ValueKind.Constant)
                {
                    return ConstantText(node.Bits);
                }
                throw program.Fail($"Again: {Name(node)} is not a constant, only constants may meet the value to replace");
            }
            string[] operands = node.Args.Select(Text).ToArray();
            switch (node.Kind)
            {
                case ValueKind.Add when operands.Length == 2: return $"({operands[0]} + {operands[1]})";
                case ValueKind.Mul when operands.Length == 2: return $"({operands[0]} * {operands[1]})";
                case ValueKind.Div when operands.Length == 2: return $"({operands[0]} / {operands[1]})";
                case ValueKind.Neg: return $"(-{operands[0]})";
                case ValueKind.Abs: return $"abs({operands[0]})";
                case ValueKind.Saturate: return $"saturate({operands[0]})";
                case ValueKind.Op when node.Type == Float && operands.Length == 2 && (node.Operation == "min" || node.Operation == "max"):
                    return $"{node.Operation}({operands[0]}, {operands[1]})";
                default: throw program.Fail($"Again: {Name(node)} is not float arithmetic of add, mul, div, neg, abs, saturate, min or max");
            }
        }
        return Text(value);
    }

    private static string Name(Node node) => $"{node.Kind}{(node.Operation.Length > 0 ? " " + node.Operation : "")} #{node.Id}";

    // The float with exactly these bits.
    private static string ConstantText(uint bits)
    {
        float value = BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
        if (float.IsNaN(value) || float.IsInfinity(value))
        {
            return $"asfloat(0x{bits:x8}u)";
        }
        string text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.IndexOfAny(new[] { '.', 'E' }) >= 0 ? text : text + ".0";
    }
}
