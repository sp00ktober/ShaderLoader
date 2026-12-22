using ShaderLoader.Edits;

namespace ShaderLoader;

// The sets mods registered, until the build starts. Shaders.Add of the plugin is this.
internal sealed class EditRegistry
{
    private readonly object _gate = new object();
    private readonly Dictionary<string, EditSet> _byShader = new Dictionary<string, EditSet>();
    private readonly List<EditSet> _sets = new List<EditSet>();
    private bool _started;

    // Registers the set for every shader it names. Returns null, or why the set is refused as a whole: a shader it names
    // is another set's (the first one stays). Throws after Start.
    public string Add(EditSet set)
    {
        if (set == null)
            throw new ArgumentNullException(nameof(set));
        lock (_gate)
        {
            if (_started)
                throw new InvalidOperationException($"set '{set.Id}' is added after the build started; add sets in Awake");
            foreach (string shader in set.Shaders)
            {
                if (_byShader.TryGetValue(shader, out var other))
                    return $"set '{set.Id}' names '{shader}', which set '{other.Id}' names already; '{set.Id}' is not built";
            }
            foreach (string shader in set.Shaders)
                _byShader[shader] = set;
            _sets.Add(set);
            return null;
        }
    }

    // Closes the registry, freezes the sets and returns them.
    public IReadOnlyList<EditSet> Start()
    {
        lock (_gate)
        {
            _started = true;
            foreach (EditSet set in _sets)
                set.Freeze();
            return _sets.ToList();
        }
    }
}
