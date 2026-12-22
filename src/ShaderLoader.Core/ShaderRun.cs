using System.Collections.Concurrent;
using System.Text;
using ShaderLoader.Edits;

namespace ShaderLoader;

// What became of one shader of one set: the bundle (built or from the cache) or why it stays the game's own.
internal sealed class ShaderResult
{
    public string Shader;
    public string SetId;
    public byte[] Bundle;      // null on an error
    public string Error;       // null on success
    public bool Cached;
    public string Warning;     // something that did not stop the shader, e.g. a cache file that could not be written

    public bool Ok => Bundle != null;
}

// Builds the shaders of edit sets on worker threads, or takes them from the cache, and hands each result over as it is
// done. Nothing here is Unity's: loading a bundle is the caller's, on its own thread. A shader that fails (an unknown name,
// an edit that does not fit, a compile error) is a result with an error and never affects another. The bytes of a shader do
// not depend on the thread count.
internal sealed class ShaderRun : IDisposable
{
    private sealed class Item
    {
        public string Shader;
        public EditSet Set;
        public string Key;
        public string File;
        public bool Cacheable;
        public string Refused;     // why nothing is built for it (a set that cannot be keyed)
        public string NoCacheNote; // why the set is not cached; on the first shader of the set only, so it is logged once
    }

    private readonly List<Item> _items = new List<Item>();
    private readonly ShaderBuilder _builder;
    private readonly IHlslCompiler _compiler;
    private readonly BuildCache _cache;
    private readonly int _threads;
    private readonly string _dumpDir;
    private readonly BlockingCollection<ShaderResult> _results;
    private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
    private readonly List<Thread> _workers = new List<Thread>();
    private int _next = -1, _taken, _cached, _built, _failed;
    private bool _started;

    // sets: each set builds every shader it names. Every key holds this assembly's build id. dumpDir: when set, the decompile
    // and the edited HLSL of every shader go there, also for one that fails.
    public ShaderRun(IEnumerable<EditSet> sets, ShaderBuilder builder, IHlslCompiler compiler, string cacheDir, int threads, string dumpDir = null)
    {
        _builder = builder;
        _compiler = compiler;
        _cache = new BuildCache(cacheDir);
        _dumpDir = dumpDir;
        var common = Hashing.Sha256(Encoding.UTF8.GetBytes(string.Join("\n", typeof(ShaderRun).Module.ModuleVersionId, builder.TemplateHash, compiler.Identity, builder.DataFingerprint())));
        Blocked = builder.UnityMismatch();
        foreach (EditSet set in sets)
        {
            set.Freeze();
            CacheKey setKey = null;
            string refused = null;
            try
            {
                setKey = set.Key();
            }
            catch (Exception e)
            {
                refused = $"set '{set.Id}' is refused, its cache key cannot be made: {e.GetType().Name}: {e.Message}";
            }
            string uncacheable = setKey?.UncacheableBecause;
            foreach (string shader in set.Shaders)
            {
                if (refused != null)
                {
                    _items.Add(new Item { Shader = shader, Set = set, Refused = refused });
                    continue;
                }
                var key = Hashing.Hex(Hashing.Sha256(common.Concat(setKey.Bytes).Concat(Encoding.UTF8.GetBytes(shader)).ToArray()));
                _items.Add(new Item
                {
                    Shader = shader,
                    Set = set,
                    Key = key,
                    File = BuildCache.FileName(key),
                    Cacheable = uncacheable == null,
                    NoCacheNote = shader == set.Shaders[0] && uncacheable != null ? $"set '{set.Id}' is not cached: {uncacheable}" : null,
                });
            }
        }
        _threads = Math.Max(1, Math.Min(threads, Math.Max(1, _items.Count)));
        _results = new BlockingCollection<ShaderResult>(_threads * 2);
    }

    public int Total => _items.Count;

    // Why nothing is built (the game's Unity is not the template's), else null; every result is then an error.
    public string Blocked { get; }

    // The key of every shader, in the order of the sets.
    public IReadOnlyList<(string Shader, string Key)> Keys => _items.Select(i => (i.Shader, i.Key)).ToList();

    // Results the caller has taken.
    public int Taken => Volatile.Read(ref _taken);

    public bool IsFinished => Taken >= Total;

    public int Cached => Volatile.Read(ref _cached);

    public int Built => Volatile.Read(ref _built);

    public int Failed => Volatile.Read(ref _failed);

    // Cache files deleted at the start because nobody used them for StaleAfter.
    public int Pruned { get; private set; }

    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(14);

    // Deletes the cache files nobody used for StaleAfter (never with no shader to build) and starts the workers.
    public void Start()
    {
        if (_started)
            throw new InvalidOperationException("already started");
        _started = true;
        try
        {
            // Once, here: Mono can throw from CreateDirectory when two threads create the folder at the same time.
            Directory.CreateDirectory(_cache.Dir);
            if (_items.Count > 0 && Blocked == null)
                Pruned = _cache.Prune(new HashSet<string>(_items.Select(i => i.File).Where(f => f != null)), StaleAfter, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
        }
        for (int i = 0; i < _threads; i++)
        {
            // A big stack: the decompiler and the edit graph recurse over a program.
            var thread = new Thread(RunWorker, 16 * 1024 * 1024) { IsBackground = true, Name = "ShaderLoader " + i };
            _workers.Add(thread);
            thread.Start();
        }
    }

    // The next finished result without waiting, or false.
    public bool TryTake(out ShaderResult result)
    {
        if (_results.TryTake(out result))
        {
            Interlocked.Increment(ref _taken);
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
                Interlocked.Increment(ref _taken);
                yield return result;
            }
        }
    }

    private void RunWorker()
    {
        try
        {
            for (; ; )
            {
                int index = Interlocked.Increment(ref _next);
                if (index >= _items.Count || _cancel.IsCancellationRequested)
                    return;
                var result = BuildOrLoad(_items[index]);
                if (!result.Ok)
                    Interlocked.Increment(ref _failed);
                else if (result.Cached)
                    Interlocked.Increment(ref _cached);
                else
                    Interlocked.Increment(ref _built);
                _results.Add(result, _cancel.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private ShaderResult BuildOrLoad(Item item)
    {
        var result = new ShaderResult { Shader = item.Shader, SetId = item.Set.Id };
        if (Blocked != null || item.Refused != null)
        {
            result.Error = Blocked ?? item.Refused;
            return result;
        }
        try
        {
            if (_dumpDir != null)
                Dump(item);
            result.Warning = item.NoCacheNote;
            result.Bundle = item.Cacheable ? _cache.Read(item.File) : null;
            result.Cached = result.Bundle != null;
            if (result.Bundle == null)
            {
                result.Bundle = _builder.Build(item.Shader, _compiler, item.Set);
                try
                {
                    if (item.Cacheable)
                        _cache.Write(item.File, result.Bundle);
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
                    string suffix = VariantRow.KeywordSuffix(program.AddedKeywords);
                    File.WriteAllText(Path.Combine(dir, $"{program.Source.Index}.edited{suffix}.hlsl"), program.Hlsl);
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
