using System;
using System.Runtime.InteropServices;
using System.Text;

namespace ShaderLoader;

// D3DCompile from a d3dcompiler DLL given by path or by name, or vkd3d's D3DCompile2VKD3D (what Wine's builtin
// d3dcompiler_47 calls) from Wine's wined3d.dll. Under Wine a native copy must have another file name: Wine loads what it
// holds for a known DLL name even when given a path.
public sealed class HlslCompiler : IHlslCompiler, IDisposable
{
    public const uint OptimizationLevel3 = 1 << 15;
    public const uint IeeeStrictness = 1 << 13;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int D3DCompileFn(byte[] src, UIntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines,
        IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1,
        uint flags2, out IntPtr code, out IntPtr errors);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Vkd3dCompileFn(byte[] src, UIntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines,
        IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1,
        uint flags2, uint secondaryFlags, IntPtr secondaryData, UIntPtr secondarySize, out IntPtr code, out IntPtr errors,
        uint compilerVersion);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int D3DDisassembleFn(byte[] src, UIntPtr size, uint flags, IntPtr comments, out IntPtr text);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr BlobPointer(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate UIntPtr BlobSize(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint BlobRelease(IntPtr self);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32")]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, uint size);

    private IntPtr _module;
    private readonly D3DCompileFn _compile;
    private readonly Vkd3dCompileFn _vkd3d;
    private readonly D3DDisassembleFn _disassemble;

    public string Dll { get; }

    private string _path, _identity;

    // The file the module was loaded from (what a name resolved to), or the name when the system gives none.
    public string ModulePath => _path ??= ResolvePath();

    // The file's version, e.g. 10.0.19041.1, or "" when it has none.
    public string Version
    {
        get
        {
            try
            {
                return System.IO.File.Exists(ModulePath) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(ModulePath).FileVersion ?? "" : "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    public string Identity => _identity ??= System.IO.File.Exists(ModulePath) ? ModulePath + "|" + Hashing.Hex(Hashing.Sha256(ModulePath)) : ModulePath;

    private string ResolvePath()
    {
        var path = new StringBuilder(1024);
        return _module != IntPtr.Zero && GetModuleFileNameW(_module, path, (uint)path.Capacity) > 0 ? path.ToString() : Dll;
    }

    public HlslCompiler(string dll)
    {
        Dll = dll;
        _module = LoadLibraryW(dll);
        if (_module == IntPtr.Zero)
            throw new DllNotFoundException($"{dll}: LoadLibrary error {Marshal.GetLastWin32Error()}");
        _compile = Function<D3DCompileFn>("D3DCompile");
        _vkd3d = _compile == null ? Function<Vkd3dCompileFn>("vkd3d_D3DCompile2VKD3D") : null;
        if (_compile == null && _vkd3d == null)
            throw new EntryPointNotFoundException($"{dll}: no D3DCompile");
        _disassemble = Function<D3DDisassembleFn>("D3DDisassemble");
    }

    private TDelegate Function<TDelegate>(string name) where TDelegate : Delegate
    {
        var p = GetProcAddress(_module, name);
        return p == IntPtr.Zero ? null : (TDelegate)Marshal.GetDelegateForFunctionPointer(p, typeof(TDelegate));
    }

    // The bytecode, or null with the compiler's messages in errors.
    public byte[] Compile(string source, string entry, string target, uint flags, out string errors)
    {
        var src = Encoding.UTF8.GetBytes(source);
        IntPtr code, messages;
        int hr = _compile != null
            ? _compile(src, (UIntPtr)src.Length, "shader.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, flags, 0, out code, out messages)
            : _vkd3d(src, (UIntPtr)src.Length, "shader.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, flags, 0, 0, IntPtr.Zero, UIntPtr.Zero,
                out code, out messages, 47);
        errors = messages == IntPtr.Zero ? "" : Encoding.UTF8.GetString(TakeBlob(messages)).TrimEnd('\0');
        if (hr < 0 || code == IntPtr.Zero)
        {
            if (code != IntPtr.Zero)
                TakeBlob(code);
            errors = $"0x{hr:x8} {errors}";
            return null;
        }
        return TakeBlob(code);
    }

    // Null when the DLL has no D3DDisassemble.
    public string Disassemble(byte[] bytecode)
    {
        if (_disassemble == null)
            return null;
        int hr = _disassemble(bytecode, (UIntPtr)bytecode.Length, 0, IntPtr.Zero, out var text);
        return hr < 0 || text == IntPtr.Zero ? $"D3DDisassemble failed: 0x{hr:x8}" : Encoding.UTF8.GetString(TakeBlob(text)).TrimEnd('\0');
    }

    // An ID3DBlob's bytes; releases it.
    private static byte[] TakeBlob(IntPtr blob)
    {
        var vtable = Marshal.ReadIntPtr(blob);
        var pointer = (BlobPointer)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size), typeof(BlobPointer));
        var size = (BlobSize)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 4 * IntPtr.Size), typeof(BlobSize));
        var release = (BlobRelease)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, 2 * IntPtr.Size), typeof(BlobRelease));
        var bytes = new byte[(int)size(blob)];
        Marshal.Copy(pointer(blob), bytes, 0, bytes.Length);
        release(blob);
        return bytes;
    }

    public void Dispose()
    {
        if (_module != IntPtr.Zero)
            FreeLibrary(_module);
        _module = IntPtr.Zero;
    }
}
