using System.Globalization;
using System.Reflection;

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

    public EditSet(string id, params string[] shaders)
    {
        _additions.Id = id;
        Shaders = shaders;
    }

    public string Id => _additions.Id;

    public IReadOnlyList<string> Shaders { get; }

    // The mod's functions and statics, placed before the game's code.
    public EditSet Prelude(string hlsl)
    {
        _additions.Prelude.Add(hlsl);
        return this;
    }

    // A new input in a constant buffer of the mod's own; count > 0 makes it an array. Not added where the program has it.
    public EditSet Input(string type, string name, int count = 0)
    {
        _additions.Inputs.Add((type, name, count));
        return this;
    }

    // A new texture at a free register, read without a sampler (Load) or with one the program has.
    public EditSet Texture(string type, string name)
    {
        _additions.Textures.Add((type, name));
        return this;
    }

    // A tag of the shader's sub shaders (all of them), such as Queue; replaces one the shader has.
    public EditSet Tag(string name, string value)
    {
        _tags.RemoveAll(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        _tags.Add((name, value));
        return this;
    }

    public IReadOnlyList<(string Name, string Value)> Tags => _tags;

    public EditSet Edit(Func<ProgramInfo, bool> filter, Action<Program> edit)
    {
        _steps.Add(new Step { Filter = filter, Edit = edit });
        return this;
    }

    // Each accepted program, after the edits, as a new program with its keywords and these.
    public EditSet Variant(Func<ProgramInfo, bool> filter, string[] keywords, Action<Program> edit)
    {
        _steps.Add(new Step { Filter = filter, Edit = edit, Keywords = keywords });
        return this;
    }

    // What the result of this set depends on, as bytes for a cache key: its data, and for every filter and edit the module
    // it comes from (its version id changes with every build of the mod) and the plain values its closure holds.
    public byte[] Fingerprint()
    {
        using (var stream = new MemoryStream())
        using (var w = new BinaryWriter(stream))
        {
            w.Write(Id);
            w.Write(Shaders.Count);
            foreach (string shader in Shaders)
                w.Write(shader);
            w.Write(_additions.Prelude.Count);
            foreach (string prelude in _additions.Prelude)
                w.Write(prelude);
            w.Write(_additions.Inputs.Count);
            foreach (var (type, name, count) in _additions.Inputs)
            {
                w.Write(type);
                w.Write(name);
                w.Write(count);
            }
            w.Write(_additions.Textures.Count);
            foreach (var (type, name) in _additions.Textures)
            {
                w.Write(type);
                w.Write(name);
            }
            w.Write(_tags.Count);
            foreach (var (name, value) in _tags)
            {
                w.Write(name);
                w.Write(value);
            }
            w.Write(_steps.Count);
            foreach (Step step in _steps)
            {
                w.Write(step.Keywords == null ? "edit" : string.Join(" ", step.Keywords));
                Write(w, step.Filter);
                Write(w, step.Edit);
            }
            w.Flush();
            return stream.ToArray();
        }
    }

    private static void Write(BinaryWriter w, Delegate d)
    {
        var method = d.Method;
        w.Write(method.Module.ModuleVersionId.ToByteArray());
        w.Write(method.MetadataToken);
        for (Type type = d.Target?.GetType(); type != null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                object value = field.GetValue(d.Target);
                w.Write(field.Name);
                w.Write(value is string || value is Enum || (value != null && value.GetType().IsPrimitive) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "");
            }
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
            var edits = _steps.Where(s => s.Keywords == null && s.Filter(infos[i])).ToList();
            var variants = _steps.Where(s => s.Keywords != null && s.Filter(infos[i])).ToList();
            if (edits.Count + variants.Count == 0)
            {
                continue;
            }
            Program program = Program.Create(infos[i], programs[i], new EditPlan(_additions));
            foreach (Step s in edits)
            {
                s.Edit(program);
            }
            if (edits.Count > 0)
            {
                result.Add(new EditedProgram(programs[i].Program, program.Write()));
            }
            foreach (Step s in variants)
            {
                Program clone = program.Clone();
                s.Edit(clone);
                result.Add(new EditedProgram(programs[i].Program, clone.Write(), s.Keywords));
            }
        }
        return result;
    }
}
