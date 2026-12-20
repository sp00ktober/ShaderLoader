using ShaderLoader.Decompile;
using ShaderLoader.Edits;

namespace ShaderLoader.Proof;

// Runs a graph on made-up inputs: the same inputs give the same outputs for two compiles of one computation. Floats are
// doubles, so the order and the fusing of operations do not show; they are bits only where an integer instruction reads
// them. Textures and other reads are smooth functions of their coordinates.
internal static class Evaluator
{
    // A float (D) or bits (B).
    private struct Val
    {
        public double D;
        public uint B;
        public bool IsFloat;

        public static Val Float(double d) => new Val { D = d, IsFloat = true };

        public static Val Bits(uint b) => new Val { B = b };

        public double AsFloat => IsFloat ? D : BitConverter.ToSingle(BitConverter.GetBytes(B), 0);

        public uint AsBits => IsFloat ? BitConverter.ToUInt32(BitConverter.GetBytes((float)D), 0) : B;
    }

    private static ulong Hash(string text, int first, int second)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char character in text)
            hash = (hash ^ character) * 1099511628211UL;
        hash = (hash ^ (ulong)(first + 1000)) * 1099511628211UL;
        hash = (hash ^ (ulong)(second + 1000)) * 1099511628211UL;
        hash ^= hash >> 29;
        hash *= 0xbf58476d1ce4e5b9UL;
        hash ^= hash >> 32;
        return hash;
    }

    // An input value in [0.1, 2.1]: no zeros or negatives, so reciprocals and roots stay finite and what a compiler may
    // fold (x * 0) is not seen.
    private static Val Input(string name, int component, int seed)
    {
        ulong hash = Hash(name, component, seed);
        return Val.Float((float)(0.1 + (hash >> 8) % 20000 / 10000.0));
    }

    private static double Smooth(string name, int component, string operation, IEnumerable<double> arguments)
    {
        double sum = Hash(name + operation, component, 0) % 1000 / 100.0;
        int position = 1;
        foreach (double argument in arguments)
            sum += argument * (0.37 + 0.11 * position++);
        return 0.5 + 0.5 * Math.Sin(sum);
    }

    private static Val Mask(bool condition) => Val.Bits(condition ? 0xffffffffu : 0u);

    // The value of each sink for one made-up input, by sink name and number; unknown: some instruction has no meaning here.
    public static Dictionary<string, double> Run(Graph graph, int seed, out bool unknown)
    {
        unknown = false;
        var values = new Dictionary<Node, Val>();
        foreach (Node node in graph.Nodes)
        {
            Val[] arguments = node.Args.Select(x => values[x]).ToArray();
            Val? value = Evaluate(node, arguments, seed);
            if (value == null)
            {
                unknown = true;
                value = Val.Bits(0);
            }
            values[node] = value.Value;
        }
        return Sinks(graph, values);
    }

    private static Val? Evaluate(Node node, Val[] arguments, int seed)
    {
        switch (node.Kind)
        {
            case ValueKind.Constant:
                return Val.Bits(node.Bits);
            case ValueKind.Input:
            case ValueKind.Interpolant:
                return Input(node.Name, node.Component == -1 && arguments.Length > 0 ? (int)arguments[0].AsBits : node.Component, seed);
            case ValueKind.Add:
                return Val.Float(arguments[0].AsFloat + arguments[1].AsFloat);
            case ValueKind.Mul:
                return Val.Float(arguments[0].AsFloat * arguments[1].AsFloat);
            case ValueKind.Div:
                return Val.Float(arguments[0].AsFloat / arguments[1].AsFloat);
            case ValueKind.Neg:
                return node.Type == ScalarType.Float ? Val.Float(-arguments[0].AsFloat) : Val.Bits((uint)(-(int)arguments[0].AsBits));
            case ValueKind.Abs:
                return node.Type == ScalarType.Float ? Val.Float(Math.Abs(arguments[0].AsFloat)) : Val.Bits((uint)Math.Abs((int)arguments[0].AsBits));
            case ValueKind.Saturate:
                return Val.Float(double.IsNaN(arguments[0].AsFloat) ? 0 : Math.Min(1, Math.Max(0, arguments[0].AsFloat)));
            case ValueKind.Dot:
                return Val.Float(DotProduct(node, arguments));
            case ValueKind.Select:
                return arguments[0].AsBits != 0 ? arguments[1] : arguments[2];
            case ValueKind.Texture:
                return Val.Float(Smooth(node.Name, node.Component, node.Operation, node.Args.Select((x, i) => node.Operands[i].Required == ScalarType.Float ? arguments[i].AsFloat : (int)arguments[i].AsBits)));
            default:
                return Op(node, arguments);
        }
    }

    private static double DotProduct(Node node, Val[] arguments)
    {
        double sum = 0;
        for (int i = 0; i < node.FirstSideCount; i++)
            sum += arguments[i].AsFloat * arguments[node.FirstSideCount + i].AsFloat;
        return sum;
    }

    // Each output as a number; the discards as 1 when any fires, else 0.
    private static Dictionary<string, double> Sinks(Graph graph, Dictionary<Node, Val> values)
    {
        var result = new Dictionary<string, double>();
        var counts = new Dictionary<string, int>();
        double discards = 0;
        foreach (Edge edge in graph.Sinks)
        {
            if (edge.Sink == SinkKind.Discard)
            {
                if (edge.SinkName == "nz" || edge.SinkName == "z")
                    discards += (values[edge.From].AsBits != 0) == (edge.SinkName == "nz") ? 1 : 0;
                continue;
            }
            int number = counts.TryGetValue(edge.SinkName, out int count) ? count : 0;
            counts[edge.SinkName] = number + 1;
            result[$"{edge.SinkName}.{number}"] = values[edge.From].AsFloat;
        }
        result["discard"] = discards > 0 ? 1 : 0;
        return result;
    }

    private static Val? Op(Node node, Val[] arguments)
    {
        double f0 = arguments.Length > 0 ? arguments[0].AsFloat : 0, f1 = arguments.Length > 1 ? arguments[1].AsFloat : 0;
        uint u0 = arguments.Length > 0 ? arguments[0].AsBits : 0, u1 = arguments.Length > 1 ? arguments[1].AsBits : 0, u2 = arguments.Length > 2 ? arguments[2].AsBits : 0, u3 = arguments.Length > 3 ? arguments[3].AsBits : 0;
        switch (node.Operation)
        {
            case "min": return Val.Float(Math.Min(f0, f1));
            case "max": return Val.Float(Math.Max(f0, f1));
            case "sqrt": return Val.Float(Math.Sqrt(f0));
            case "rsq": return Val.Float(1 / Math.Sqrt(f0));
            case "rcp": return Val.Float(1 / f0);
            case "log": return Val.Float(Math.Log(f0, 2));
            case "exp": return Val.Float(Math.Pow(2, f0));
            case "frc": return Val.Float(f0 - Math.Floor(f0));
            case "round_ne": return Val.Float(Math.Round(f0, MidpointRounding.ToEven));
            case "round_ni": return Val.Float(Math.Floor(f0));
            case "round_pi": return Val.Float(Math.Ceiling(f0));
            case "round_z": return Val.Float(Math.Truncate(f0));
            case "sin": return Val.Float(Math.Sin(f0));
            case "cos": return Val.Float(Math.Cos(f0));
            case "deriv_rtx": case "deriv_rtx_coarse": case "deriv_rtx_fine": return Val.Float(f0 * 0.013);
            case "deriv_rty": case "deriv_rty_coarse": case "deriv_rty_fine": return Val.Float(f0 * 0.017);
            case "eq": return Mask(f0 == f1);
            case "ne": return Mask(f0 != f1);
            case "lt": return Mask(f0 < f1);
            case "ge": return Mask(f0 >= f1);
            case "ieq": return Mask((int)u0 == (int)u1);
            case "ine": return Mask((int)u0 != (int)u1);
            case "ilt": return Mask((int)u0 < (int)u1);
            case "ige": return Mask((int)u0 >= (int)u1);
            case "ult": return Mask(u0 < u1);
            case "uge": return Mask(u0 >= u1);
            case "iadd": return Val.Bits(u0 + u1);
            case "imin": return Val.Bits((uint)Math.Min((int)u0, (int)u1));
            case "imax": return Val.Bits((uint)Math.Max((int)u0, (int)u1));
            case "umin": return Val.Bits(Math.Min(u0, u1));
            case "umax": return Val.Bits(Math.Max(u0, u1));
            case "and": return Val.Bits(u0 & u1);
            case "or": return Val.Bits(u0 | u1);
            case "xor": return Val.Bits(u0 ^ u1);
            case "not": return Val.Bits(~u0);
            case "ineg": return Val.Bits((uint)(-(int)u0));
            case "imad": case "umad": return Val.Bits(u0 * u1 + u2);
            case "imul": case "umul": return Val.Bits(u0 * u1);
            case "ishl": return Val.Bits(u0 << (int)(u1 & 31));
            case "ishr": return Val.Bits((uint)((int)u0 >> (int)(u1 & 31)));
            case "ushr": return Val.Bits(u0 >> (int)(u1 & 31));
            case "udiv": return Val.Bits(u1 == 0 ? 0xffffffffu : u0 / u1);
            case "umod": return Val.Bits(u1 == 0 ? 0xffffffffu : u0 % u1);
            case "itof": return Val.Float((int)u0);
            case "utof": return Val.Float(u0);
            case "ftoi": return Val.Bits(double.IsNaN(f0) ? 0 : (uint)(int)Math.Max(int.MinValue, Math.Min(int.MaxValue, f0)));
            case "ftou": return Val.Bits(double.IsNaN(f0) || f0 < 0 ? 0 : (uint)Math.Min(uint.MaxValue, f0));
            case "countbits":
            {
                uint count = 0;
                for (uint remaining = u0; remaining != 0; remaining &= remaining - 1)
                    count++;
                return Val.Bits(count);
            }
            case "ubfe":
            {
                int width = (int)(u0 & 31), offset = (int)(u1 & 31);
                return Val.Bits(width == 0 ? 0 : (u2 << (32 - width - offset)) >> (32 - width));
            }
            case "ibfe":
            {
                int width = (int)(u0 & 31), offset = (int)(u1 & 31);
                return Val.Bits(width == 0 ? 0 : (uint)(((int)u2 << (32 - width - offset)) >> (32 - width)));
            }
            case "bfi":
            {
                int width = (int)(u0 & 31), offset = (int)(u1 & 31);
                uint mask = ((1u << width) - 1u) << offset;
                return Val.Bits(((u2 << offset) & mask) | (u3 & ~mask));
            }
            case "resinfo":
            case "ld_structured":
            case "ld_raw":
            case "icb":
                return Val.Float(Smooth(node.Name + node.Operation, 0, node.Operation, arguments.Select(x => (double)(int)x.AsBits)));
            case "xload": return arguments[1 + (int)Math.Min(u0, (uint)(arguments.Length - 2))];
            case "xstore": return u2 == node.Component ? arguments[1] : arguments[0];
        }
        return null;
    }
}
