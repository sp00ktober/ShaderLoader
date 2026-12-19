using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx;
using UnityEngine;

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

    // Used when the loading could not be hooked: everything stays the game's own, on the next frame.
    public static IEnumerator GiveUp(string why)
    {
        yield return null;
        foreach (var set in Shaders.Registry.Start())
        {
            foreach (string shader in set.Shaders)
                Shaders.Set(shader, null, why);
        }
        Shaders.RaiseReady();
    }

    // No exception leaves the loader: the game's loading must go on.
    private static IEnumerator Guarded(IEnumerator steps)
    {
        for (;;)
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
        {
            new BuildCache(cacheDir).Prune(new string[0]);
            yield break;
        }
        var clock = Stopwatch.StartNew();
        long before = WorkingSetMb().Now;
        HlslCompiler compiler;
        try
        {
            string file = Plugin.CompilerFile.Value;
            compiler = new HlslCompiler(string.IsNullOrEmpty(file) ? "d3dcompiler_47.dll" : file);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError("ShaderLoader has no compiler, the shaders stay the game's own: " + e.Message);
            foreach (var set in sets)
                foreach (string shader in set.Shaders)
                    Shaders.Set(shader, null, "no compiler: " + e.Message);
            yield break;
        }
        int threads = Plugin.Threads.Value > 0 ? Plugin.Threads.Value : Math.Max(1, Math.Min(Environment.ProcessorCount - 1, 8));
        string dump = Environment.GetCommandLineArgs().Contains("--shaderloader-dump") ? Path.Combine(Paths.BepInExRootPath, "shaderloader-dump") : null;
        using (var builder = Plugin.NewBuilder())
        using (compiler)
        using (var run = new ShaderRun(sets, builder, compiler, cacheDir, threads, Plugin.Version, dump))
        {
            run.Start();
            double loading = 0, setup = clock.Elapsed.TotalSeconds, first = -1;
            int frames = 0;
            while (!run.IsFinished)
            {
                var frame = Stopwatch.StartNew();
                while (frame.Elapsed.TotalMilliseconds < FrameBudgetMs && run.TryTake(out var result))
                {
                    Take(result);
                    if (first < 0)
                        first = clock.Elapsed.TotalSeconds;
                }
                loading += frame.Elapsed.TotalSeconds;
                frames++;
                screen.Show(0.99f * run.Taken / run.Total, $"ShaderLoader {run.Taken}/{run.Total}");
                yield return null;
            }
            Summary(run, compiler, threads, builder, clock.Elapsed.TotalSeconds, sets.Count, before, loading, frames, setup, first);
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

    private static void Summary(ShaderRun run, HlslCompiler compiler, int threads, ShaderBuilder builder, double seconds, int sets, long before, double loading, int frames, double setup, double first)
    {
        string how = run.Built + run.Failed == 0 ? "the cache served all" : $"compiled with {compiler.ModulePath} {compiler.Version}";
        string pruned = run.Pruned > 0 ? $", {run.Pruned} stale cache files deleted" : "";
        Plugin.Log.LogInfo($"ShaderLoader: {run.Total} shaders of {sets} sets in {seconds:F1} s: {run.Cached} cached, {run.Built} built, {run.Failed} stay the game's own{pruned}; {how}; {threads} threads; {loading:F1} s of it in AssetBundle loading on the main thread, {frames} frames; setup {setup:F1} s, first result at {first:F1} s");
        if (run.Built > 0)
        {
            double Sum(string step) { lock (builder.Timings) return builder.Timings.Where(t => t.Compiler == step || (step == "compile" && t.Index >= 0)).Sum(t => t.Ms) / 1000; }
            Plugin.Log.LogInfo($"ShaderLoader: seconds summed over threads: read {Sum("read"):F1}, decompile {Sum("decompile"):F1}, edit {Sum("edit"):F1}, compile {Sum("compile"):F1}, bundle {Sum("bundle"):F1}; working set {before} MB before, peak {WorkingSetMb().Peak} MB");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaults;
        public UIntPtr PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile;
    }

    [DllImport("kernel32")]
    private static extern bool K32GetProcessMemoryInfo(IntPtr process, out MemoryCounters counters, uint size);

    [DllImport("kernel32")]
    private static extern IntPtr GetCurrentProcess();

    // The process's working set now and at its peak in MB (Process.PeakWorkingSet64 reads 0 under Wine's Mono), or 0.
    private static (long Now, long Peak) WorkingSetMb()
    {
        try
        {
            return K32GetProcessMemoryInfo(GetCurrentProcess(), out var c, (uint)Marshal.SizeOf(typeof(MemoryCounters))) ? ((long)c.WorkingSet >> 20, (long)c.PeakWorkingSet >> 20) : (0, 0);
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning("no memory counters: " + e.Message);
            return (0, 0);
        }
    }

    // The game's loading screen, by reflection: its progress bar and its text. Anything that does not fit is left alone.
    private sealed class LoadingScreen
    {
        private readonly object _screen;
        private readonly FieldInfo _progress, _stateText;
        private PropertyInfo _text;

        public LoadingScreen(object screen)
        {
            _screen = screen;
            var type = screen.GetType();
            _progress = type.GetField("progress", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _stateText = type.GetField("stateText", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        }

        public void Show(float progress, string text)
        {
            try
            {
                _progress?.SetValue(_screen, progress);
                object label = _stateText?.GetValue(_screen);
                if (label != null)
                {
                    _text = _text ?? label.GetType().GetProperty("text");
                    _text?.SetValue(label, text, null);
                }
            }
            catch (Exception)
            {
                // the loading screen is cosmetic
            }
        }
    }
}
