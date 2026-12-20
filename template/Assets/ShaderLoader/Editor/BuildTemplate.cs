using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine.Rendering;

public static class BuildTemplate
{
    // -executeMethod entry: builds Template.shader into Bundles/shaderloader/template.
    public static void Build() => BuildBundle("Bundles/shaderloader", "template", new[] { "Assets/ShaderLoader/Template.shader" });

    // -executeMethod entry: builds every shader under Assets/ShaderLoader/Study into Bundles/studybuild/study.
    public static void BuildStudy() => BuildBundle("Bundles/studybuild", "study",
        AssetDatabase.FindAssets("t:Shader", new[] { "Assets/ShaderLoader/Study" }).Select(AssetDatabase.GUIDToAssetPath).ToArray());

    // Builds the assets into outDir/bundleName, uncompressed, for D3D11 Windows, and exits the editor.
    private static void BuildBundle(string outDir, string bundleName, string[] assets)
    {
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        Directory.CreateDirectory(outDir);
        var bundle = new AssetBundleBuild { assetBundleName = bundleName, assetNames = assets };
        var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { bundle }, BuildAssetBundleOptions.UncompressedAssetBundle,
            BuildTarget.StandaloneWindows64);
        EditorApplication.Exit(manifest == null ? 1 : 0);
    }
}
