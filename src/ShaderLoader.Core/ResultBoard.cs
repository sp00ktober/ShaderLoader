namespace ShaderLoader;

// What Shaders shows a mod: the built shader or the reason it stays the game's own, nothing before Ready, and the Ready
// event that fires once. T is Unity's Shader in the plugin.
internal sealed class ResultBoard<T> where T : class
{
    private readonly object _gate = new object();
    private readonly Dictionary<string, T> _built = new Dictionary<string, T>();
    private readonly Dictionary<string, string> _errors = new Dictionary<string, string>();
    private readonly Dictionary<string, string> _refused = new Dictionary<string, string>();
    private readonly Action<Exception> _onHandlerError;
    private event Action ReadyHandlers;
    private bool _ready;

    // onHandlerError: gets the exception of a Ready handler; the other handlers still run.
    public ResultBoard(Action<Exception> onHandlerError) => _onHandlerError = onHandlerError;

    public T Built(string shader)
    {
        lock (_gate)
            return _ready && _built.TryGetValue(shader, out var built) ? built : null;
    }

    // Null when the shader is built; else its build error; else why a set naming it was refused.
    public string Error(string shader)
    {
        lock (_gate)
        {
            if (!_ready || _built.ContainsKey(shader))
                return null;
            return _errors.TryGetValue(shader, out var error) ? error : _refused.TryGetValue(shader, out var why) ? why : null;
        }
    }

    public void Set(string shader, T built, string error)
    {
        lock (_gate)
        {
            if (built != null)
                _built[shader] = built;
            else
                _errors[shader] = error;
        }
    }

    // The shaders of a set the registry refused: Error says why, unless a shader is built (by another set).
    public void Refuse(IEnumerable<string> shaders, string why)
    {
        lock (_gate)
        {
            foreach (string shader in shaders)
                _refused[shader] = why;
        }
    }

    // Every one of these shaders without a result stays the game's own, for this reason.
    public void FillMissing(IEnumerable<string> shaders, string why)
    {
        lock (_gate)
        {
            foreach (string shader in shaders.Where(s => !_built.ContainsKey(s) && !_errors.ContainsKey(s)))
                _errors[shader] = why;
        }
    }

    // A subscriber after Ready is called at once.
    public void AddReady(Action handler)
    {
        bool now;
        lock (_gate)
        {
            now = _ready;
            if (!now)
                ReadyHandlers += handler;
        }
        if (now)
            handler();
    }

    public void RemoveReady(Action handler)
    {
        lock (_gate)
            ReadyHandlers -= handler;
    }

    // Raises Ready once; a handler that throws does not stop the others.
    public void RaiseReady()
    {
        Action handlers;
        lock (_gate)
        {
            if (_ready)
                return;
            _ready = true;
            handlers = ReadyHandlers;
            ReadyHandlers = null;
        }
        if (handlers == null)
            return;
        foreach (Action handler in handlers.GetInvocationList())
        {
            try
            {
                handler();
            }
            catch (Exception e)
            {
                _onHandlerError(e);
            }
        }
    }
}
