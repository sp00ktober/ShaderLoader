using AssetsTools.NET;

namespace ShaderLoader.Tests;

// What a program's parameters bind, in the serialized form's own terms and sorted, so that two shaders that differ in where
// the shader keeps a member (the program's entry or the pass's common parameters) compare equal when Unity binds the same.
internal static class Layout
{
    public static string[] Of(AssetTypeValueField shader, ShaderProgram program, int use = 0)
    {
        var u = program.Uses[use];
        var pass = shader["m_ParsedForm"]["m_SubShaders.Array"][u.SubShader]["m_Passes.Array"][u.Pass];
        var names = pass["m_NameIndices.Array"].Children.ToDictionary(c => c["second"].AsInt, c => c["first"].AsString);
        var common = pass[u.Stage == "vs" ? "progVertex" : "progFragment"]["m_CommonParameters"];
        var own = ParamBlob.Read(new ShaderBlob(shader).ReadEntry(u.ParamBlob));
        var lines = new List<string>();
        foreach (var b in own.Buffers.Skip(1))
        {
            lines.Add($"cb {b.Name} size {b.Size}");
            lines.AddRange(b.Members.Select(m => Member(b.Name, m.Name, m.Type, m.Rows * m.Columns, m.IsMatrix, m.ArraySize, m.Offset)));
        }
        foreach (var b in common["m_ConstantBuffers.Array"].Children)
        {
            string name = names[b["m_NameIndex"].AsInt];
            if (!own.Buffers.Skip(1).Any(o => o.Name == name))
                continue;
            lines.AddRange(b["m_MatrixParams.Array"].Children.Select(m => Member(name, names[m["m_NameIndex"].AsInt], m["m_Type"].AsInt,
                m["m_RowCount"].AsInt * m["m_RowCount"].AsInt, 1, m["m_ArraySize"].AsInt, m["m_Index"].AsInt)));
            lines.AddRange(b["m_VectorParams.Array"].Children.Select(m => Member(name, names[m["m_NameIndex"].AsInt], m["m_Type"].AsInt,
                m["m_Dim"].AsInt, 0, m["m_ArraySize"].AsInt, m["m_Index"].AsInt)));
        }
        foreach (var b in own.Bindings)
        {
            lines.Add(b.Kind switch
            {
                BindingKind.Texture => Texture(b.Name, b.Slot, b.Detail, (b.Dimension & 1) != 0, (int)(b.Dimension >> 1)),
                BindingKind.ConstantBuffer => $"cbuffer {b.Name} @{b.Slot}",
                BindingKind.Buffer => $"buffer {b.Name} @{b.Slot}",
                BindingKind.Uav => $"uav {b.Name} @{b.Slot} {b.Detail}",
                _ => $"sampler @{b.Slot} {b.Detail}",
            });
        }
        lines.AddRange(common["m_TextureParams.Array"].Children.Select(t => Texture(names[t["m_NameIndex"].AsInt], t["m_Index"].AsInt,
            t["m_SamplerIndex"].AsInt, t["m_MultiSampled"].AsBool, t["m_Dim"].AsSByte)));
        lines.AddRange(common["m_ConstantBufferBindings.Array"].Children.Select(c => $"cbuffer {names[c["m_NameIndex"].AsInt]} @{c["m_Index"].AsInt}"));
        lines.AddRange(common["m_BufferParams.Array"].Children.Select(c => $"buffer {names[c["m_NameIndex"].AsInt]} @{c["m_Index"].AsInt}"));
        lines.Sort(StringComparer.Ordinal);
        return lines.ToArray();
    }

    private static string Member(string buffer, string name, int type, int dim, int matrix, int array, int offset) =>
        $"member {buffer}.{name} type {type} dim {dim} matrix {matrix} array {array} @{offset}";

    private static string Texture(string name, int slot, int sampler, bool multisampled, int dim) =>
        $"texture {name} @{slot} sampler {sampler} ms {multisampled} dim {dim}";
}
