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
        using (var writer = new BinaryWriter(stream))
        {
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
                WriteDelegate(writer, step.Filter);
                WriteDelegate(writer, step.Edit);
            }
            writer.Flush();
            return stream.ToArray();
        }
    }

    private static void WriteDelegate(BinaryWriter writer, Delegate edit)
    {
        var method = edit.Method;
        writer.Write(method.Module.ModuleVersionId.ToByteArray());
        writer.Write(method.MetadataToken);
        for (Type type = edit.Target?.GetType(); type != null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                object value = field.GetValue(edit.Target);
                writer.Write(field.Name);
                writer.Write(value is string || value is Enum || (value != null && value.GetType().IsPrimitive) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "");
            }
        }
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
            throw new EditException($"{program.Describe}: {inner.Message}", inner);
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
