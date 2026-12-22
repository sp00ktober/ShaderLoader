namespace ShaderLoader.Edits;

// The edits one mod makes to a game shader (or a family of them), as the builder applies them: the mod's own HLSL and
// inputs, edits of the programs a filter accepts, and variants of programs with more keywords.
public sealed class EditSet : IShaderEdits
{
    private sealed class Step
    {
        public Func<ProgramInfo, bool> Filter;
        public Action<Program> Edit;
        public string[] Keywords; // null: an edit of the program itself
    }

    private readonly SetAdditions _additions = new SetAdditions();
    private readonly List<Step> _steps = new List<Step>();
    private readonly List<(string Name, string Value)> _tags = new List<(string, string)>();

    private bool _frozen;

    // Throws ArgumentException (ArgumentNullException for a null) for an empty id or shader name.
    public EditSet(string id, params string[] shaders)
    {
        Need(id, nameof(id));
        if (shaders == null)
            throw new ArgumentNullException(nameof(shaders));
        foreach (string shader in shaders)
            Need(shader, "a shader name");
        _additions.Id = id;
        Shaders = shaders.ToArray();
    }

    private static void Need(string text, string what)
    {
        if (text == null)
            throw new ArgumentNullException(what);
        if (text.Length == 0)
            throw new ArgumentException(what + " is empty", what);
    }

    // After this the builders throw InvalidOperationException: the build reads the set on other threads and keys it once.
    internal void Freeze() => _frozen = true;

    private void Change()
    {
        if (_frozen)
            throw new InvalidOperationException($"set '{Id}' is changed after the build started; finish the set before Shaders.Add");
    }

    public string Id => _additions.Id;

    public IReadOnlyList<string> Shaders { get; }

    // The mod's functions and statics, placed before the game's code.
    public EditSet Prelude(string hlsl)
    {
        Change();
        if (hlsl == null)
            throw new ArgumentNullException(nameof(hlsl));
        _additions.Prelude.Add(hlsl);
        return this;
    }

    // A new input in a constant buffer of the mod's own; count > 0 makes it an array. Not added where the program has it.
    public EditSet Input(string type, string name, int count = 0)
    {
        Change();
        Need(type, nameof(type));
        Need(name, nameof(name));
        _additions.Inputs.Add((type, name, count));
        return this;
    }

    // A new texture at a free register, read without a sampler (Load) or with one the program has.
    public EditSet Texture(string type, string name)
    {
        Change();
        Need(type, nameof(type));
        Need(name, nameof(name));
        _additions.Textures.Add((type, name));
        return this;
    }

    // A tag of the shader's sub shaders (all of them), such as Queue; replaces one the shader has.
    public EditSet Tag(string name, string value)
    {
        Change();
        Need(name, nameof(name));
        if (value == null)
            throw new ArgumentNullException(nameof(value));
        _tags.RemoveAll(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _tags.Add((name, value));
        return this;
    }

    public IReadOnlyList<(string Name, string Value)> Tags => _tags;

    public EditSet Edit(Func<ProgramInfo, bool> filter, Action<Program> edit)
    {
        Change();
        Delegates(filter, edit);
        _steps.Add(new Step { Filter = filter, Edit = edit });
        return this;
    }

    // Each accepted program, after the edits, as a new program with its keywords and these.
    public EditSet Variant(Func<ProgramInfo, bool> filter, string[] keywords, Action<Program> edit)
    {
        Change();
        Delegates(filter, edit);
        if (keywords == null || keywords.Any(string.IsNullOrEmpty))
            throw new ArgumentException("keywords are null or hold a null or empty one", nameof(keywords));
        _steps.Add(new Step { Filter = filter, Edit = edit, Keywords = keywords });
        return this;
    }

    private static void Delegates(Func<ProgramInfo, bool> filter, Action<Program> edit)
    {
        if (filter == null)
            throw new ArgumentNullException(nameof(filter));
        if (edit == null)
            throw new ArgumentNullException(nameof(edit));
    }

    // What the result of this set depends on, as bytes for a cache key: its data, and for every filter and edit the module
    // it comes from (its version id changes with every build of the mod) and the values its closure holds, see CacheKey.
    public byte[] Fingerprint() => Key().Bytes;

    // The key and why it cannot tell two builds of this set apart (a captured value of a type it does not cover, named
    // by its field), if so. The cache is neither read nor written for such a set.
    internal CacheKey Key()
    {
        using var key = new CacheKey();
        var writer = key.Writer;
        writer.Write(Id);
        writer.Write(Shaders.Count);
        foreach (string shader in Shaders)
            writer.Write(shader);
        writer.Write(_additions.Prelude.Count);
        foreach (string prelude in _additions.Prelude)
            writer.Write(prelude);
        writer.Write(_additions.Inputs.Count);
        foreach (var (type, name, count) in _additions.Inputs)
        {
            writer.Write(type);
            writer.Write(name);
            writer.Write(count);
        }
        writer.Write(_additions.Textures.Count);
        foreach (var (type, name) in _additions.Textures)
        {
            writer.Write(type);
            writer.Write(name);
        }
        writer.Write(_tags.Count);
        foreach (var (name, value) in _tags)
        {
            writer.Write(name);
            writer.Write(value);
        }
        writer.Write(_steps.Count);
        foreach (Step step in _steps)
        {
            writer.Write(step.Keywords == null ? "edit" : string.Join(" ", step.Keywords));
            key.WriteDelegate("filter", step.Filter);
            key.WriteDelegate("edit", step.Edit);
        }
        key.Finish();
        return key;
    }

    // Whatever an edit throws, the caller gets an EditException that names the program (as the dump and the log need).
    private static void RunEdit(Step step, Program program)
    {
        try
        {
            step.Edit(program);
        }
        catch (EditException)
        {
            throw;
        }
        catch (Exception inner)
        {
            throw new EditException($"{program.Description}: {inner.Message}", inner);
        }
    }

    public IEnumerable<EditedProgram> Apply(IReadOnlyList<SourceProgram> programs)
    {
        string shader = programs.Select(p => p.Shader).FirstOrDefault(s => s.Length > 0) ?? string.Join(" ", Shaders);
        var infos = programs.Select(p => new ProgramInfo(shader, p.Program)).ToList();
        foreach (Step step in _steps)
        {
            if (!infos.Any(step.Filter))
            {
                throw new EditException($"shader '{shader}': {(step.Keywords == null ? "an edit" : "a variant")} accepts none of its {infos.Count} programs");
            }
        }
        var result = new List<EditedProgram>();
        for (int i = 0; i < programs.Count; i++)
        {
            var edits = _steps.Where(step => step.Keywords == null && step.Filter(infos[i])).ToList();
            var variants = _steps.Where(step => step.Keywords != null && step.Filter(infos[i])).ToList();
            if (edits.Count + variants.Count == 0)
            {
                continue;
            }
            Program program = Program.Create(infos[i], programs[i], new EditPlan(_additions));
            foreach (Step step in edits)
            {
                RunEdit(step, program);
            }
            if (edits.Count > 0)
            {
                result.Add(new EditedProgram(programs[i].Program, program.Write()));
            }
            foreach (Step step in variants)
            {
                Program clone = program.Clone();
                RunEdit(step, clone);
                result.Add(new EditedProgram(programs[i].Program, clone.Write(), step.Keywords));
            }
        }
        return result;
    }
}
