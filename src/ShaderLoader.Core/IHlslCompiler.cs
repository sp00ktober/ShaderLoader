namespace ShaderLoader;

// Turns HLSL into DXBC. HlslCompiler is the real one; tests give their own.
public interface IHlslCompiler
{
    // What the compiled bytes depend on (the file's path and content): part of the cache key.
    string Identity { get; }

    // The bytecode, or null with the compiler's messages in errors. Callable from several threads at once.
    byte[] Compile(string source, string entry, string target, uint flags, out string errors);
}
