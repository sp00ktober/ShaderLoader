using System.Text;
using AssetRipper.Primitives;
using AssetsTools.NET;
using USCSandbox.Processor;

namespace ShaderLoader.Tests;

// Unity's parameter blob of a D3D11 program (the bindings and constant buffer members the decompiler names things from),
// written as the game's files hold it, so the tests need no game data.
internal sealed class ParamsBlob
{
    private static readonly UnityVersion Version = UnityVersion.Parse("2022.3.62f3");
    private readonly List<(string Name, int Offset, int Rows, int Columns)> _members = new();
    private readonly List<(string Name, int Slot, int Sampler)> _textures = new();

    // A float member of the constant buffer Unity calls $Globals, at its byte offset.
    public ParamsBlob Float(string name, int offset, int rows = 1, int columns = 1)
    {
        _members.Add((name, offset, rows, columns));
        return this;
    }

    // A 2D texture at texture slot slot, read with the sampler at sampler slot sampler.
    public ParamsBlob Texture(string name, int slot, int sampler)
    {
        _textures.Add((name, slot, sampler));
        return this;
    }

    public ShaderParams Build()
    {
        var bytes = new MemoryStream();
        var w = new BinaryWriter(bytes);
        void Text(string s)
        {
            w.Write(Encoding.UTF8.GetBytes(s).Length);
            w.Write(Encoding.UTF8.GetBytes(s));
            w.Write(new byte[(4 - Encoding.UTF8.GetBytes(s).Length % 4) % 4]);
        }
        w.Write(0);              // blob version
        w.Write(2);              // buffers: the reader takes the first as the base, an empty one here
        foreach (var (name, members) in new[] { ("Base", new List<(string, int, int, int)>()), ("$Globals", _members) })
        {
            Text(name);
            w.Write(members.Count == 0 ? 0 : 64);
            w.Write(members.Count);
            foreach (var (n, offset, rows, columns) in members)
            {
                Text(n);
                w.Write(0);      // float
                w.Write(rows);
                w.Write(columns);
                w.Write(0);      // not a matrix
                w.Write(0);      // no array
                w.Write(offset);
            }
            w.Write(0);          // no structs
        }
        w.Write(1 + _textures.Count * 2);
        Text("$Globals");
        w.Write(1);              // constant buffer binding
        w.Write(0);              // slot
        w.Write(0);              // no array
        foreach (var (name, slot, sampler) in _textures)
        {
            Text(name);
            w.Write(0);          // texture
            w.Write(slot);
            w.Write(sampler);    // its sampler slot
            w.Write(2u << 1);    // 2D, not multisampled
            Text("sampler" + name);
            w.Write(4);          // sampler
            w.Write(sampler);
            w.Write(0u);
        }
        bytes.Position = 0;
        return new ShaderParams(new AssetsFileReader(bytes), Version, true);
    }
}
