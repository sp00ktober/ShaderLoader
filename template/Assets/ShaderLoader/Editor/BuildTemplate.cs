using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine.Rendering;

public static class BuildTemplate
{
    // -executeMethod entry: builds Template.shader into Bundles/shaderloader/template, uncompressed, for D3D11 Windows.
    public static void Build()
    {
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        const string outDir = "Bundles/shaderloader";
        Directory.CreateDirectory(outDir);
        var bundle = new AssetBundleBuild { assetBundleName = "template", assetNames = new[] { "Assets/ShaderLoader/Template.shader" } };
        var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { bundle }, BuildAssetBundleOptions.UncompressedAssetBundle,
            BuildTarget.StandaloneWindows64);
        EditorApplication.Exit(manifest == null ? 1 : 0);
    }

    // -executeMethod entry: builds every shader under Assets/ShaderLoader/Study into Bundles/studybuild/study, the same way.
    public static void BuildStudy()
    {
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        const string outDir = "Bundles/studybuild";
        Directory.CreateDirectory(outDir);
        var names = AssetDatabase.FindAssets("t:Shader", new[] { "Assets/ShaderLoader/Study" }).Select(AssetDatabase.GUIDToAssetPath).ToArray();
        var bundle = new AssetBundleBuild { assetBundleName = "study", assetNames = names };
        var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { bundle }, BuildAssetBundleOptions.UncompressedAssetBundle,
            BuildTarget.StandaloneWindows64);
        EditorApplication.Exit(manifest == null ? 1 : 0);
    }
}
