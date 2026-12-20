using System.Collections.Concurrent;
using System.Diagnostics;
using ShaderLoader.Edits;

namespace ShaderLoader;

// What became of one shader of one set: the bundle (built or from the cache) or why it stays the game's own.
public sealed class ShaderResult
{
    public string Shader;
    public string SetId;
    public byte[] Bundle;      // null on an error
    public string Error;       // null on success
    public bool Cached;
    public string Warning;     // something that did not stop the shader, e.g. a cache file that could not be written
    public double Ms;          // time spent on it, on its worker

    public bool Ok => Bundle != null;
}

// Builds the shaders of edit sets on worker threads, or takes them from the cache, and hands each result over as it is
// done. Nothing here is Unity's: loading a bundle is the caller's, on its own thread. A shader that fails (an unknown name,
// an edit that does not fit, a compile error) is a result with an error and never affects another. The bytes of a shader do
// not depend on the thread count.
public sealed class ShaderRun : IDisposable
{
    private sealed class Item
    {
        public string Shader;
        public EditSet Set;
        public string Key;
        public string File;
        public bool Cacheable;
        public string NoCacheNote; // why the set is not cached; on the first shader of the set only, so it is logged once
    }

    private readonly List<Item> _items = new List<Item>();
    private readonly ShaderBuilder _builder;
    private readonly IHlslCompiler _compiler;
    private readonly BuildCache _cache;
    private readonly int _threads;
    private readonly string _dumpDir;
    private readonly BlockingCollection<ShaderResult> _results;
    private readonly System.Threading.CancellationTokenSource _cancel = new System.Threading.CancellationTokenSource();
    private readonly List<System.Threading.Thread> _workers = new List<System.Threading.Thread>();
    private int _next = -1, _taken, _hits, _built, _failed;
    private bool _started;

    // sets: each set builds every shader it names. Every key holds this assembly's build id. dumpDir: when set, the decompile
    // and the edited HLSL of every shader go there, also for one that fails.
    public ShaderRun(IEnumerable<EditSet> sets, ShaderBuilder builder, IHlslCompiler compiler, string cacheDir, int threads, string dumpDir = null)
    {
        _builder = builder;
        _compiler = compiler;
        _cache = new BuildCache(cacheDir);
        _dumpDir = dumpDir;
        var common = Hashing.Sha256(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", "slc1", typeof(ShaderRun).Module.ModuleVersionId, builder.TemplateHash, compiler.Identity, builder.DataFingerprint())));
        foreach (EditSet set in sets)
        {
            CacheKey setKey = set.Key();
            string uncacheable = setKey.UncacheableBecause;
            foreach (string shader in set.Shaders)
            {
                var key = Hashing.Hex(Hashing.Sha256(common.Concat(setKey.Bytes).Concat(System.Text.Encoding.UTF8.GetBytes(shader)).ToArray()));
                _items.Add(new Item
                {
                    Shader = shader,
                    Set = set,
                    Key = key,
                    File = BuildCache.FileName(shader, key),
                    Cacheable = uncacheable == null,
                    NoCacheNote = shader == set.Shaders[0] && uncacheable != null ? $"set '{set.Id}' is not cached: {uncacheable}" : null,
                });
            }
        }
        _threads = Math.Max(1, Math.Min(threads, Math.Max(1, _items.Count)));
        _results = new BlockingCollection<ShaderResult>(_threads * 2);
    }

    public int Total => _items.Count;

    // The key of every shader, in the order of the sets.
    public IReadOnlyList<(string Shader, string Key)> Keys => _items.Select(i => (i.Shader, i.Key)).ToList();

    // Results the caller has taken.
    public int Taken => System.Threading.Volatile.Read(ref _taken);

    public bool IsFinished => Taken >= Total;

    public int Cached => System.Threading.Volatile.Read(ref _hits);

    public int Built => System.Threading.Volatile.Read(ref _built);

    public int Failed => System.Threading.Volatile.Read(ref _failed);

    // Cache files deleted at the start because no shader asks for them any more.
    public int Pruned { get; private set; }

    // Deletes the cache files nobody asks for and starts the workers.
    public void Start()
    {
        if (_started)
            throw new InvalidOperationException("already started");
        _started = true;
        try
        {
            // Once, here: Mono can throw from CreateDirectory when two threads create the folder at the same time.
            Directory.CreateDirectory(_cache.Dir);
            Pruned = _cache.Prune(new HashSet<string>(_items.Select(i => i.File)));
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
        }
        for (int i = 0; i < _threads; i++)
        {
            // A big stack: the decompiler and the edit graph recurse over a program.
            var thread = new System.Threading.Thread(Work, 16 * 1024 * 1024) { IsBackground = true, Name = "ShaderLoader " + i };
            _workers.Add(thread);
            thread.Start();
        }
    }

    // The next finished result without waiting, or false.
    public bool TryTake(out ShaderResult result)
    {
        if (_results.TryTake(out result))
        {
            System.Threading.Interlocked.Increment(ref _taken);
            return true;
        }
        return false;
    }

    // Every result as it is done, waiting for the workers; starts them if needed.
    public IEnumerable<ShaderResult> Results()
    {
        if (!_started)
            Start();
        while (!IsFinished)
        {
            if (_results.TryTake(out var result, 50))
            {
                System.Threading.Interlocked.Increment(ref _taken);
                yield return result;
            }
        }
    }

    private void Work()
    {
        try
        {
            for (; ; )
            {
                int at = System.Threading.Interlocked.Increment(ref _next);
                if (at >= _items.Count || _cancel.IsCancellationRequested)
                    return;
                var result = Process(_items[at]);
                if (!result.Ok)
                    System.Threading.Interlocked.Increment(ref _failed);
                else if (result.Cached)
                    System.Threading.Interlocked.Increment(ref _hits);
                else
                    System.Threading.Interlocked.Increment(ref _built);
                _results.Add(result, _cancel.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private ShaderResult Process(Item item)
    {
        var sw = Stopwatch.StartNew();
        var result = new ShaderResult { Shader = item.Shader, SetId = item.Set.Id };
        try
        {
            if (_dumpDir != null)
                Dump(item);
            result.Warning = item.NoCacheNote;
            result.Bundle = item.Cacheable ? _cache.Read(item.File, item.Key) : null;
            result.Cached = result.Bundle != null;
            if (result.Bundle == null)
            {
                result.Bundle = _builder.Build(item.Shader, _compiler, item.Set);
                try
                {
                    if (item.Cacheable)
                        _cache.Write(item.File, item.Key, result.Bundle);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    result.Warning = "cache file not written: " + e.Message;
                }
            }
        }
        catch (Exception e)
        {
            result.Bundle = null;
            result.Cached = false;
            result.Error = e is EditException || e is KeyNotFoundException || e is InvalidOperationException ? e.Message : e.GetType().Name + ": " + e.Message;
        }
        result.Ms = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    // The game's decompile and the edited HLSL, for a mod author to read. Never fails the shader.
    private void Dump(Item item)
    {
        string dir = Path.Combine(_dumpDir, item.Shader.Replace('/', '_').Replace(' ', '_'));
        try
        {
            Directory.CreateDirectory(dir);
            _builder.Dump(item.Shader, dir);
            try
            {
                foreach (var program in _builder.Edit(item.Shader, item.Set))
                {
                    string kw = program.AddedKeywords.Length == 0 ? "" : "+" + string.Join("+", program.AddedKeywords);
                    File.WriteAllText(Path.Combine(dir, $"{program.Source.Index}.edited{kw}.hlsl"), program.Hlsl);
                }
            }
            catch (EditException e)
            {
                File.WriteAllText(Path.Combine(dir, "edit-error.txt"), e.Message);
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is KeyNotFoundException)
        {
            // the build reports an unknown shader
        }
    }

    public void Dispose()
    {
        _cancel.Cancel();
        foreach (var worker in _workers)
            worker.Join();
        _results.Dispose();
        _cancel.Dispose();
    }
}
