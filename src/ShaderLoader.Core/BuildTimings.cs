namespace ShaderLoader;

// The steps of building a shader, as they are timed.
internal enum BuildStep { Read, Decompile, Edit, Compile, Bundle }

// How long each step took for each shader. Safe to share between threads.
internal sealed class BuildTimings
{
    private readonly object _gate = new object();
    private readonly List<(string Shader, BuildStep Step, double Milliseconds)> _entries = new List<(string, BuildStep, double)>();

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    public void Add(string shader, BuildStep step, double milliseconds)
    {
        lock (_gate)
            _entries.Add((shader, step, milliseconds));
    }

    // The time of all shaders in a step, summed over threads.
    public double Seconds(BuildStep step)
    {
        lock (_gate)
            return _entries.Where(e => e.Step == step).Sum(e => e.Milliseconds) / 1000;
    }

    // The last time of the shader in a step.
    public double LastMilliseconds(string shader, BuildStep step)
    {
        lock (_gate)
            return _entries.Last(e => e.Shader == shader && e.Step == step).Milliseconds;
    }
}
