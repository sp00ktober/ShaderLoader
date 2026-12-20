using AssetRipper.Export.Modules.Shaders.UltraShaderConverter.DirectXDisassembler;
using ShaderLoader.Decompile;

namespace ShaderLoader.Tests;

// The test programs of Shaders/*.hlsl (compiled to Dxbc/<name>.ms.dxbc by tools/compile.sh) and the parameters they read.
internal static class TestPrograms
{
    public static byte[] Dxbc(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Dxbc", name + ".ms.dxbc"));

    public static DxbcToHlsl Decompiler(string name, TestParameters parameters) =>
        new(new DirectXCompiledShader(new MemoryStream(Dxbc(name))), parameters.Build());

    public static TestParameters Branch() => new TestParameters().Float("_Mode", 0).Float("_Day", 16, 4).Float("_Night", 32, 4);

    public static TestParameters Shared() => new TestParameters().Float("_K", 0, 4);

    public static TestParameters Tint() => new TestParameters().Float("_Tint", 0, 4);

    public static TestParameters TintedTexture() => new TestParameters().Float("_Tint", 0, 4).Float("_Bias", 16, 4).Texture("_MainTex", 0, 0);
}
