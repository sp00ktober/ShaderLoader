using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShaderLoader.Edits;

namespace ShaderLoader.Tests;

// The bytes of a shader's bundle depend on the shader alone, not on what the builder bundled before.
[TestClass]
public class BundleTests
{
    // A copy of the study data where InputsBase lists InputsVec as a dependency (as a fallback or UsePass shader would be).
    private static string DataWithDependency()
    {
        string dir = Directory.CreateTempSubdirectory("dep").FullName;
        string path = Path.Combine(dir, "study.assets");
        File.Copy(Directory.GetFiles(Study.Data).Single(), path);
        var manager = new AssetsManager();
        var file = manager.LoadAssetsFile(path, false);
        long vec = 0;
        foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader))
        {
            if (manager.GetBaseField(file, info)["m_ParsedForm"]["m_Name"].AsString == Study.Name("InputsVec"))
                vec = info.PathId;
        }
        foreach (var info in file.file.GetAssetsOfType(AssetClassID.Shader).ToList())
        {
            var shader = manager.GetBaseField(file, info);
            if (shader["m_ParsedForm"]["m_Name"].AsString != Study.Name("InputsBase"))
                continue;
            var dependencies = shader["m_Dependencies.Array"];
            var dep = ValueBuilder.DefaultValueFieldFromArrayTemplate(dependencies);
            dep["m_FileID"].AsInt = 0;
            dep["m_PathID"].AsLong = vec;
            dependencies.Children.Add(dep);
            dependencies.AsArray = new AssetTypeArrayInfo(dependencies.Children.Count);
            info.SetNewData(shader);
        }
        var bytes = new MemoryStream();
        file.file.Write(new AssetsFileWriter(bytes));
        manager.UnloadAll(true);
        File.WriteAllBytes(path + ".new", bytes.ToArray());
        File.Move(path + ".new", path, true);
        return dir;
    }

    private static byte[] Build(ShaderBuilder builder, string shader) =>
        builder.Build(Study.Name(shader), p => throw new InvalidOperationException(), new EditSet("t", Study.Name(shader)).Tag("Queue", "Overlay"));

    [TestMethod]
    public void ABundleDoesNotDependOnTheOnesBuiltBefore()
    {
        string dir = DataWithDependency();
        try
        {
            byte[] template = File.ReadAllBytes(Study.File("shaderloader-template.bundle"));
            using var fresh = new ShaderBuilder(dir, template);
            byte[] alone = Build(fresh, "InputsVec");
            using var used = new ShaderBuilder(dir, template);
            byte[] withDependency = Build(used, "InputsBase");
            CollectionAssert.AreNotEqual(alone, withDependency);
            CollectionAssert.AreEqual(alone, Build(used, "InputsVec"), "built after a shader that links another file");
            CollectionAssert.AreEqual(withDependency, Build(used, "InputsBase"), "built twice");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
