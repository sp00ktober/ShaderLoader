using System;
using System.Collections;
using System.IO;
using System.Linq;
using BepInEx;
using ShaderLoader;
using ShaderLoader.Edits;
using UnityEngine;

namespace ShaderLoaderSample;

// Tints "VF Shaders/Forward/PBR Standard" red through one edit: the material's color is multiplied in the lit pass. The mod
// swaps no material; with --shaderloader-sample it renders an object with the game's shader and with the built one, saves
// both as PNG, logs pass or fail and quits. That run is the loader's own test in the game.
[BepInPlugin("shaderloader.sample", "ShaderLoaderSample", "0.1.0")]
[BepInDependency(ShaderLoader.Plugin.Guid)]
public sealed class Plugin : BaseUnityPlugin
{
    private const string Target = "VF Shaders/Forward/PBR Standard";

    private void Awake()
    {
        Shaders.Add(Tint());
        if (Environment.GetCommandLineArgs().Contains("--shaderloader-sample"))
            Shaders.Ready += () => StartCoroutine(Prove());
    }

    // The whole mod: the albedo color of the lit pass, times a red.
    public static EditSet Tint() =>
        new EditSet("shaderloader.sample", Target)
            .Edit(p => p.Is(Stage.Pixel, "FORWARDBASE"), p => p.Read("_Color", "_Color * float4(1.0, 0.3, 0.3, 1.0)"));

    private IEnumerator Prove()
    {
        yield return null;
        yield return null;
        string result;
        try
        {
            result = Compare();
        }
        catch (Exception e)
        {
            result = "fail: " + e;
        }
        Logger.LogInfo("ShaderLoaderSample: " + result);
        Application.Quit();
    }

    private string Compare()
    {
        var game = Shader.Find(Target);
        var built = Shaders.Built(Target);
        if (built == null)
            return "fail: the shader was not built: " + Shaders.Error(Target);
        if (game == null)
            return "fail: the game's shader is not loaded";
        string dir = Path.Combine(Paths.BepInExRootPath, "shaderloader-sample");
        Directory.CreateDirectory(dir);
        // The game sets these for its scenes; here they are what lights the object.
        foreach (string name in new[] { "_Global_AmbientColor0", "_Global_AmbientColor1", "_Global_AmbientColor2" })
            UnityEngine.Shader.SetGlobalColor(name, new Color(0.3f, 0.3f, 0.3f, 1f));
        foreach (string name in new[] { "_Global_SunsetColor0", "_Global_SunsetColor1", "_Global_SunsetColor2" })
            UnityEngine.Shader.SetGlobalColor(name, Color.white);
        var (gameMean, builtMean) = (Render(game, Path.Combine(dir, "game.png")), Render(built, Path.Combine(dir, "built.png")));
        string means = $"mean color of the object, game {Format(gameMean)}, built {Format(builtMean)}";
        if (gameMean.r + gameMean.g + gameMean.b < 0.03f)
            return "fail: the game's render is empty; " + means;
        bool red = builtMean.r > 0.9f * gameMean.r, lessGreen = builtMean.g < 0.8f * gameMean.g, lessBlue = builtMean.b < 0.8f * gameMean.b;
        return (red && lessGreen && lessBlue ? "pass: " : "fail: ") + means;
    }

    private static string Format(Color c) => $"({c.r:F3}, {c.g:F3}, {c.b:F3})";

    // A sphere high above the world's origin (the shader's "up" is away from it), lit by one sun, seen by one camera, drawn with the shader into a texture; saved as PNG. Returns the mean color
    // of the pixels the sphere covers.
    private static Color Render(Shader shader, string png)
    {
        var root = new GameObject("ShaderLoaderSample") { hideFlags = HideFlags.HideAndDontSave };
        var texture = RenderTexture.GetTemporary(256, 256, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var previous = RenderTexture.active;
        try
        {
            root.transform.position = new Vector3(0, 5000, 0);
            var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.transform.SetParent(root.transform, false);
            UnityEngine.Object.Destroy(sphere.GetComponent<Collider>());
            sphere.GetComponent<Renderer>().sharedMaterial = new Material(shader);
            var sun = new GameObject("sun").AddComponent<Light>();
            sun.transform.SetParent(root.transform, false);
            sun.transform.rotation = Quaternion.Euler(40, 30, 0);
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.None;
            sun.color = Color.white;
            sun.intensity = 1;
            var camera = new GameObject("camera").AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.transform.localPosition = new Vector3(0, 0, -3);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.targetTexture = texture;
            camera.cullingMask = ~0;
            camera.enabled = false;
            camera.Render();
            RenderTexture.active = texture;
            var image = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            image.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
            image.Apply();
            File.WriteAllBytes(png, image.EncodeToPNG());
            Color sum = Color.black;
            int n = 0;
            foreach (Color32 pixel in image.GetPixels32())
            {
                if (pixel.r + pixel.g + pixel.b == 0)
                    continue;
                sum += pixel;
                n++;
            }
            return n == 0 ? Color.black : sum / n;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(texture);
            UnityEngine.Object.DestroyImmediate(root);
        }
    }
}
