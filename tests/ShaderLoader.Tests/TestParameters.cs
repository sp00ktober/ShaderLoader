using AssetRipper.Primitives;
using AssetsTools.NET;
using USCSandbox.Processor;

namespace ShaderLoader.Tests;

// The parameters of a D3D11 program (the bindings and constant buffer members the decompiler names things from), as the
// game's files hold them, so the tests need no game data.
internal sealed class TestParameters
{
    private static readonly UnityVersion Version = UnityVersion.Parse("2022.3.62f3");
    private const string Globals = "$Globals";
    private readonly ParamBlob _blob = new()
    {
        Buffers = { new ParamBlob.BufferRecord { Name = "Base" }, new ParamBlob.BufferRecord { Name = Globals } },
        Bindings = { new ParamBlob.Binding { Name = Globals, Kind = BindingKind.ConstantBuffer } },
    };

    // A float member of the constant buffer Unity calls $Globals, at its byte offset.
    public TestParameters Float(string name, int offset, int components = 1)
    {
        var globals = _blob.Buffers[1];
        globals.Size = 64;
        globals.Members.Add(new ParamBlob.Member { Name = name, Rows = 1, Columns = components, Offset = offset });
        return this;
    }

    // A 2D texture at texture slot slot, read with the sampler at sampler slot sampler.
    public TestParameters Texture(string name, int slot, int sampler)
    {
        _blob.Bindings.Add(new ParamBlob.Binding { Name = name, Kind = BindingKind.Texture, Slot = slot, Detail = sampler, Dimension = 2u << 1 });
        _blob.Bindings.Add(new ParamBlob.Binding { Name = "sampler" + name, Kind = BindingKind.Sampler, Slot = sampler });
        return this;
    }

    public ShaderParams Build() => new(new AssetsFileReader(new MemoryStream(_blob.Write())), Version, true);
}
