using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ShaderLoader.Edits;

// Writes what an edit delegate depends on into a cache key: its module version id and method, and every captured value
// that is a string, an enum, a number, a delegate or a nested closure, or an array or enumerable of those, element by
// element. A captured value of any other type is not covered: the first one is named in UncacheableBecause. Static state
// the edit reads is not captured, so it is not part of the key.
internal sealed class CacheKey : IDisposable
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly MemoryStream _stream = new MemoryStream();
    private readonly BinaryWriter _writer;
    private readonly List<object> _open = new List<object>(); // the closures being written, to stop a cycle

    public CacheKey()
    {
        _writer = new BinaryWriter(_stream);
    }

    // For the data of the set itself, which comes before the delegates.
    public BinaryWriter Writer => _writer;

    public byte[] Bytes { get; private set; }

    public void Dispose() => _writer.Dispose(); // the stream too

    public void Finish()
    {
        _writer.Flush();
        Bytes = _stream.ToArray();
    }

    public string UncacheableBecause { get; private set; }

    public void WriteDelegate(string path, Delegate edit)
    {
        var method = edit.Method;
        _writer.Write(method.Module.ModuleVersionId.ToByteArray());
        _writer.Write(method.MetadataToken);
        if (edit.Target != null)
        {
            WriteFields(path, edit.Target);
        }
    }

    private void WriteFields(string path, object target)
    {
        if (_open.Any(open => ReferenceEquals(open, target)))
        {
            _writer.Write("cycle");
            return;
        }
        _open.Add(target);
        for (Type type = target.GetType(); type != null && type != typeof(object); type = type.BaseType)
        {
            foreach (var field in type.GetFields(InstanceFields).OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                _writer.Write(field.Name);
                WriteValue($"{path}.{field.Name}", field.GetValue(target));
            }
        }
        _open.RemoveAt(_open.Count - 1);
    }

    private void WriteValue(string path, object value)
    {
        switch (value)
        {
            case null:
                _writer.Write("null");
                break;
            case string text:
                _writer.Write("string");
                _writer.Write(text);
                break;
            case Enum _:
                _writer.Write(value.GetType().FullName);
                _writer.Write(((Enum)value).ToString("D"));
                break;
            case bool v: _writer.Write("bool"); _writer.Write(v); break;
            case byte v: _writer.Write("byte"); _writer.Write(v); break;
            case sbyte v: _writer.Write("sbyte"); _writer.Write(v); break;
            case short v: _writer.Write("short"); _writer.Write(v); break;
            case ushort v: _writer.Write("ushort"); _writer.Write(v); break;
            case int v: _writer.Write("int"); _writer.Write(v); break;
            case uint v: _writer.Write("uint"); _writer.Write(v); break;
            case long v: _writer.Write("long"); _writer.Write(v); break;
            case ulong v: _writer.Write("ulong"); _writer.Write(v); break;
            case char v: _writer.Write("char"); _writer.Write((ushort)v); break;
            case float v: _writer.Write("float"); _writer.Write(v); break; // the bytes: text would round
            case double v: _writer.Write("double"); _writer.Write(v); break;
            case decimal v: _writer.Write("decimal"); _writer.Write(v); break;
            case Delegate edit:
                _writer.Write("delegate");
                WriteDelegate(path, edit);
                break;
            case IEnumerable items:
                _writer.Write("items");
                var list = items.Cast<object>().ToList();
                _writer.Write(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    WriteValue($"{path}[{i}]", list[i]);
                }
                break;
            default:
                Type type = value.GetType();
                if (type.IsDefined(typeof(CompilerGeneratedAttribute), false))
                {
                    _writer.Write("closure");
                    WriteFields(path, value);
                }
                else
                {
                    _writer.Write("uncovered " + type.FullName);
                    UncacheableBecause ??= $"'{path}' holds a {type.FullName}, which the key does not cover";
                }
                break;
        }
    }
}
