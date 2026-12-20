using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ShaderLoader.Edits;

// Writes what an edit delegate depends on into a cache key: its module version id and method, and every captured value
// that is a string, an enum, a primitive, a delegate or a nested closure, or an array or enumerable of those, element by
// element. A captured value of any other type is not covered: the first one is named in UncacheableBecause. Static state
// the edit reads is not captured, so it is not part of the key.
internal sealed class CacheKey
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly BinaryWriter _writer;
    private readonly List<object> _open = new List<object>(); // the closures being written, to stop a cycle

    public CacheKey(BinaryWriter writer)
    {
        _writer = writer;
    }

    public byte[] Bytes { get; set; }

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
            case decimal _:
                _writer.Write(value.GetType().FullName);
                _writer.Write(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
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
                if (type.IsPrimitive)
                {
                    _writer.Write(type.FullName);
                    _writer.Write(Convert.ToString(value, CultureInfo.InvariantCulture));
                }
                else if (type.IsDefined(typeof(CompilerGeneratedAttribute), false))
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
