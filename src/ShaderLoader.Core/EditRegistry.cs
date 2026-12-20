using ShaderLoader.Edits;

namespace ShaderLoader;

// The sets mods registered, until the build starts. Shaders.Add of the plugin is this.
internal sealed class EditRegistry
{
    private readonly object _gate = new object();
    private readonly Dictionary<string, EditSet> _byShader = new Dictionary<string, EditSet>();
    private readonly List<EditSet> _sets = new List<EditSet>();
    private bool _started;

    // Registers the set for every shader it names. Throws after Start, and for a shader another set already names.
    public void Add(EditSet set)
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
                    throw new InvalidOperationException($"set '{set.Id}' names '{shader}', which set '{other.Id}' names already");
            }
            foreach (string shader in set.Shaders)
                _byShader[shader] = set;
            _sets.Add(set);
        }
    }

    // Closes the registry and returns the sets.
    public IReadOnlyList<EditSet> Start()
    {
        lock (_gate)
        {
            _started = true;
            return _sets.ToList();
        }
    }
}
