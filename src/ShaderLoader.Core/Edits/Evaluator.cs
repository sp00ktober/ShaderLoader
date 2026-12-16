using ShaderLoader.Decompile;

namespace ShaderLoader.Edits;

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

    private static ulong Hash(string s, int a, int b)
    {
        ulong h = 14695981039346656037UL;
        foreach (char c in s)
        {
            h = (h ^ c) * 1099511628211UL;
        }
        h = (h ^ (ulong)(a + 1000)) * 1099511628211UL;
        h = (h ^ (ulong)(b + 1000)) * 1099511628211UL;
        h ^= h >> 29;
        h *= 0xbf58476d1ce4e5b9UL;
        h ^= h >> 32;
        return h;
    }

    // An input value in [0.1, 2.1]: no zeros or negatives, so reciprocals and roots stay finite and what a compiler may
    // fold (x * 0) is not seen.
    private static Val Input(string name, int comp, int seed)
    {
        ulong h = Hash(name, comp, seed);
        return Val.Float((float)(0.1 + (h >> 8) % 20000 / 10000.0));
    }

    private static double Smooth(string name, int comp, string op, IEnumerable<double> args)
    {
        double x = Hash(name + op, comp, 0) % 1000 / 100.0;
        int i = 1;
        foreach (double a in args)
        {
            x += a * (0.37 + 0.11 * i++);
        }
        return 0.5 + 0.5 * Math.Sin(x);
    }

    private static Val Mask(bool b) => Val.Bits(b ? 0xffffffffu : 0u);

    public static List<KeyValuePair<Node, double>> Nodes(Graph g, int seed)
    {
        Run(g, seed, out _, out var all);
        return all;
    }

    public static Dictionary<string, double> Run(Graph g, int seed, out bool unknown) => Run(g, seed, out unknown, out _);

    private static Dictionary<string, double> Run(Graph g, int seed, out bool unknown, out List<KeyValuePair<Node, double>> all)
    {
        all = new List<KeyValuePair<Node, double>>();
        unknown = false;
        var value = new Dictionary<Node, Val>();
        foreach (Node n in g.Nodes)
        {
            Val[] a = n.Args.Select(x => value[x]).ToArray();
            switch (n.Kind)
            {
                case ValueKind.Constant:
                    value[n] = Val.Bits(n.Bits);
                    continue;
                case ValueKind.Input:
                case ValueKind.Interpolant:
                    value[n] = Input(n.Name, n.Comp == -1 && a.Length > 0 ? (int)a[0].AsBits : n.Comp, seed);
                    continue;
                case ValueKind.Add:
                    value[n] = Val.Float(a[0].AsFloat + a[1].AsFloat);
                    continue;
                case ValueKind.Mul:
                    value[n] = Val.Float(a[0].AsFloat * a[1].AsFloat);
                    continue;
                case ValueKind.Div:
                    value[n] = Val.Float(a[0].AsFloat / a[1].AsFloat);
                    continue;
                case ValueKind.Neg:
                    value[n] = n.Type == DxbcToHlsl.T.F ? Val.Float(-a[0].AsFloat) : Val.Bits((uint)(-(int)a[0].AsBits));
                    continue;
                case ValueKind.Abs:
                    value[n] = n.Type == DxbcToHlsl.T.F ? Val.Float(Math.Abs(a[0].AsFloat)) : Val.Bits((uint)Math.Abs((int)a[0].AsBits));
                    continue;
                case ValueKind.Saturate:
                    value[n] = Val.Float(double.IsNaN(a[0].AsFloat) ? 0 : Math.Min(1, Math.Max(0, a[0].AsFloat)));
                    continue;
                case ValueKind.Dot:
                {
                    double sum = 0;
                    for (int i = 0; i < n.ArgsA; i++)
                    {
                        sum += a[i].AsFloat * a[n.ArgsA + i].AsFloat;
                    }
                    value[n] = Val.Float(sum);
                    continue;
                }
                case ValueKind.Select:
                    value[n] = a[0].AsBits != 0 ? a[1] : a[2];
                    continue;
                case ValueKind.Texture:
                    value[n] = Val.Float(Smooth(n.Name, n.Comp, n.Op, n.Args.Select((x, i) => n.In[i].Required == DxbcToHlsl.T.F ? a[i].AsFloat : (int)a[i].AsBits)));
                    continue;
            }
            Val? r = Op(n, a);
            if (r == null)
            {
                unknown = true;
                r = Val.Bits(0);
            }
            value[n] = r.Value;
        }
        all = g.Nodes.Select(n => new KeyValuePair<Node, double>(n, value[n].AsFloat)).ToList();
        var result = new Dictionary<string, double>();
        var counts = new Dictionary<string, int>();
        double discards = 0;
        foreach (Edge e in g.Sinks)
        {
            if (e.Sink == SinkKind.Discard)
            {
                if (e.SinkName == "nz" || e.SinkName == "z")
                {
                    discards += (value[e.From].AsBits != 0) == (e.SinkName == "nz") ? 1 : 0;
                }
                continue;
            }
            int k = counts.TryGetValue(e.SinkName, out int c) ? c : 0;
            counts[e.SinkName] = k + 1;
            result[$"{e.SinkName}.{k}"] = value[e.From].AsFloat;
        }
        result["discard"] = discards > 0 ? 1 : 0;
        return result;
    }

    private static Val? Op(Node n, Val[] a)
    {
        double f0 = a.Length > 0 ? a[0].AsFloat : 0, f1 = a.Length > 1 ? a[1].AsFloat : 0;
        uint u0 = a.Length > 0 ? a[0].AsBits : 0, u1 = a.Length > 1 ? a[1].AsBits : 0, u2 = a.Length > 2 ? a[2].AsBits : 0, u3 = a.Length > 3 ? a[3].AsBits : 0;
        switch (n.Op)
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
                uint c = 0;
                for (uint v = u0; v != 0; v &= v - 1) c++;
                return Val.Bits(c);
            }
            case "ubfe":
            {
                int w = (int)(u0 & 31), o = (int)(u1 & 31);
                return Val.Bits(w == 0 ? 0 : (u2 << (32 - w - o)) >> (32 - w));
            }
            case "ibfe":
            {
                int w = (int)(u0 & 31), o = (int)(u1 & 31);
                return Val.Bits(w == 0 ? 0 : (uint)(((int)u2 << (32 - w - o)) >> (32 - w)));
            }
            case "bfi":
            {
                int w = (int)(u0 & 31), o = (int)(u1 & 31);
                uint mask = ((1u << w) - 1u) << o;
                return Val.Bits(((u2 << o) & mask) | (u3 & ~mask));
            }
            case "resinfo": case "ld_structured": case "ld_raw": case "icb":
                return Val.Float(Smooth(n.Name + n.Op, 0, n.Op, a.Select(x => (double)(int)x.AsBits)));
            case "xload": return a[1 + (int)Math.Min(u0, (uint)(a.Length - 2))];
            case "xstore": return u2 == n.Comp ? a[1] : a[0];
        }
        return null;
    }
}
