using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ShaderLoader;

// D3DCompile from a d3dcompiler DLL given by path or by name, or vkd3d's D3DCompile2VKD3D (what Wine's builtin
// d3dcompiler_47 calls) from Wine's wined3d.dll. Under Wine a native copy must have another file name: Wine loads what it
// holds for a known DLL name even when given a path.
public sealed class HlslCompiler : IHlslCompiler, IDisposable
{
    internal const uint OptimizationLevel3 = 1 << 15;
    internal const uint IeeeStrictness = 1 << 13;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int D3DCompile(byte[] sourceBytes, UIntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines,
        IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1,
        uint flags2, out IntPtr code, out IntPtr errors);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Vkd3dCompile(byte[] sourceBytes, UIntPtr size, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines,
        IntPtr include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1,
        uint flags2, uint secondaryFlags, IntPtr secondaryData, UIntPtr secondarySize, out IntPtr code, out IntPtr errors,
        uint compilerVersion);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr BlobPointer(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate UIntPtr BlobSize(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint BlobRelease(IntPtr self);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string path);

    [DllImport("kernel32", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, [MarshalAs(UnmanagedType.LPStr)] string name);

    [DllImport("kernel32")]
    private static extern bool FreeLibrary(IntPtr module);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetModuleFileNameW(IntPtr module, [Out] char[] path, uint size);

    private IntPtr _module;
    private readonly D3DCompile _compile;
    private readonly Vkd3dCompile _vkd3d;
    private readonly string _dll;
    private string _path, _identity;

    // The file the module was loaded from (what a name resolved to), or the name when the system gives none.
    internal string ModulePath => _path ??= ResolvePath();

    // The file's version, e.g. 10.0.19041.1, or "" when it has none.
    internal string Version
    {
        get
        {
            try
            {
                return File.Exists(ModulePath) ? FileVersionInfo.GetVersionInfo(ModulePath).FileVersion ?? "" : "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    public string Identity => _identity ??= File.Exists(ModulePath) ? ModulePath + "|" + Hashing.Hex(Hashing.Sha256(ModulePath)) : ModulePath;

    private string ResolvePath()
    {
        var path = new char[1024];
        uint length = _module != IntPtr.Zero ? GetModuleFileNameW(_module, path, (uint)path.Length) : 0;
        return length > 0 ? new string(path, 0, (int)length) : _dll;
    }

    public HlslCompiler(string dll)
    {
        _dll = dll;
        _module = LoadLibraryW(dll);
        if (_module == IntPtr.Zero)
            throw new DllNotFoundException($"{dll}: LoadLibrary error {Marshal.GetLastWin32Error()}");
        _compile = Function<D3DCompile>("D3DCompile");
        _vkd3d = _compile == null ? Function<Vkd3dCompile>("vkd3d_D3DCompile2VKD3D") : null;
        if (_compile == null && _vkd3d == null)
            throw new EntryPointNotFoundException($"{dll}: no D3DCompile");
    }

    private TDelegate Function<TDelegate>(string name) where TDelegate : Delegate
    {
        var address = GetProcAddress(_module, name);
        return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<TDelegate>(address);
    }

    // The bytecode, or null with the compiler's messages in errors.
    public byte[] Compile(string source, string entry, string target, uint flags, out string errors)
    {
        var sourceBytes = Encoding.UTF8.GetBytes(source);
        IntPtr code, messages;
        int result = _compile != null
            ? _compile(sourceBytes, (UIntPtr)sourceBytes.Length, "shader.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, flags, 0, out code, out messages)
            : _vkd3d(sourceBytes, (UIntPtr)sourceBytes.Length, "shader.hlsl", IntPtr.Zero, IntPtr.Zero, entry, target, flags, 0, 0, IntPtr.Zero,
                UIntPtr.Zero, out code, out messages, 47);
        errors = messages == IntPtr.Zero ? "" : Encoding.UTF8.GetString(TakeBlob(messages)).TrimEnd('\0');
        if (result < 0 || code == IntPtr.Zero)
        {
            if (code != IntPtr.Zero)
                TakeBlob(code);
            errors = $"0x{result:x8} {errors}";
            return null;
        }
        return TakeBlob(code);
    }

    // An ID3DBlob's bytes; releases it.
    private static byte[] TakeBlob(IntPtr blob)
    {
        var vtable = Marshal.ReadIntPtr(blob);
        var pointer = Marshal.GetDelegateForFunctionPointer<BlobPointer>(Marshal.ReadIntPtr(vtable, 3 * IntPtr.Size));
        var size = Marshal.GetDelegateForFunctionPointer<BlobSize>(Marshal.ReadIntPtr(vtable, 4 * IntPtr.Size));
        var release = Marshal.GetDelegateForFunctionPointer<BlobRelease>(Marshal.ReadIntPtr(vtable, 2 * IntPtr.Size));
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
