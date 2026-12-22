using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BepInEx;
using UnityEngine;
using UnityEngine.Rendering;

namespace ShaderLoader;

// The loader's part of the game's loading: runs the registered sets (ShaderRun) while the loading screen draws, loads each
// built bundle on the main thread, raises Shaders.Ready, and only then lets the game's own loading go on.
internal static class Loader
{
    private const double FrameBudgetMs = 8;

    // The loader's coroutine, then the game's.
    public static IEnumerator Then(object screen, IEnumerator game)
    {
        yield return Guarded(Run(new LoadingScreen(screen)));
        while (game.MoveNext())
            yield return game.Current;
    }

    // Used when the loading could not be hooked: everything stays the game's own, on the next frame (after every Awake).
    public static IEnumerator GiveUp(string why)
    {
        yield return null;
        Shaders.FillMissing(why);
        Shaders.RaiseReady();
    }

    // No exception leaves the loader: the game's loading must go on.
    private static IEnumerator Guarded(IEnumerator steps)
    {
        while (true)
        {
            try
            {
                if (!steps.MoveNext())
                    break;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("ShaderLoader failed, the shaders not yet built stay the game's own: " + e);
                Shaders.FillMissing("the loader failed: " + e.Message);
                break;
            }
            yield return steps.Current;
        }
        Shaders.RaiseReady();
    }

    private static IEnumerator Run(LoadingScreen screen)
    {
        var sets = Shaders.Registry.Start();
        string cacheDir = Path.Combine(Paths.CachePath, "shaderloader");
        if (sets.Sum(s => s.Shaders.Count) == 0)
            yield break;
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            Plugin.Log.LogInfo("ShaderLoader: no graphics device (a dedicated server), so no shader is built");
            Shaders.FillMissing("no graphics device, nothing is built");
            yield break;
        }
        var clock = Stopwatch.StartNew();
        HlslCompiler compiler;
        try
        {
            string file = Plugin.CompilerFile.Value;
            compiler = new HlslCompiler(string.IsNullOrEmpty(file) ? "d3dcompiler_47.dll" : file);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("ShaderLoader has no compiler, the shaders stay the game's own: " + e.Message);
            Shaders.FillMissing("no compiler: " + e.Message);
            yield break;
        }
        int threads = Plugin.Threads.Value > 0 ? Plugin.Threads.Value : Math.Max(1, Math.Min(Environment.ProcessorCount - 1, 8));
        string dump = Environment.GetCommandLineArgs().Contains("--shaderloader-dump") ? Path.Combine(Paths.BepInExRootPath, "shaderloader-dump") : null;
        using (var builder = Plugin.NewBuilder())
        using (compiler)
        using (var run = new ShaderRun(sets, builder, compiler, cacheDir, threads, dump))
        {
            if (run.Blocked != null)
            {
                Plugin.Log.LogError(run.Blocked + ", so every shader stays the game's own");
                Shaders.FillMissing(run.Blocked);
                yield break;
            }
            run.Start();
            while (!run.IsFinished)
            {
                var frame = Stopwatch.StartNew();
                while (frame.Elapsed.TotalMilliseconds < FrameBudgetMs && run.TryTake(out var result))
                    Take(result);
                screen.Show(0.99f * run.Taken / run.Total, $"ShaderLoader {run.Taken}/{run.Total}");
                yield return null;
            }
            Summary(run, compiler, builder, clock.Elapsed.TotalSeconds, sets.Count);
        }
    }

    // Loads the shader of a result on the main thread and files it, or files why it stays the game's own.
    private static void Take(ShaderResult result)
    {
        Shader shader = null;
        string error = result.Error;
        if (result.Ok)
        {
            try
            {
                shader = Plugin.Load(result.Bundle);
                if (shader == null)
                    error = "the bundle holds no shader";
                else if (!shader.isSupported)
                    error = "Unity does not support the shader here";
            }
            catch (Exception e)
            {
                error = "Unity did not load it: " + e.Message;
            }
            if (error != null)
                shader = null;
        }
        if (shader != null)
            shader.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        Shaders.Set(result.Shader, shader, error);
        if (error != null)
            Plugin.Log.LogWarning($"{result.Shader} (set {result.SetId}) stays the game's own: {OneLine(error)}");
        if (result.Warning != null)
            Plugin.Log.LogWarning($"{result.Shader} (set {result.SetId}): {OneLine(result.Warning)}");
    }

    private static string OneLine(string text)
    {
        text = text.Replace("\r", "").Replace('\n', ' ');
        return text.Length > 600 ? text.Substring(0, 600) + "..." : text;
    }

    private static void Summary(ShaderRun run, HlslCompiler compiler, ShaderBuilder builder, double seconds, int sets)
    {
        string how = run.Built + run.Failed == 0 ? "the cache served all" : $"compiled with {compiler.ModulePath} {compiler.Version}";
        string pruned = run.Pruned > 0 ? $", {run.Pruned} stale cache files deleted" : "";
        Plugin.Log.LogInfo($"ShaderLoader: {run.Total} shaders of {sets} sets in {seconds:F1} s: {run.Cached} cached, {run.Built} built, {run.Failed} stay the game's own{pruned}; {how}");
        if (run.Built > 0)
        {
            var timings = builder.Timings;
            Plugin.Log.LogDebug($"ShaderLoader: seconds summed over threads: read {timings.Seconds(BuildStep.Read):F1}, decompile {timings.Seconds(BuildStep.Decompile):F1}, edit {timings.Seconds(BuildStep.Edit):F1}, compile {timings.Seconds(BuildStep.Compile):F1}, bundle {timings.Seconds(BuildStep.Bundle):F1}");
        }
    }
}
