using AssetRipper.Primitives;

namespace USCSandbox;

// The comparisons the decompiler calls, which the netstandard builds of AssetRipper.Primitives name differently.
internal static class UnityVersionCompat
{
    public static bool IsGreaterEqual(this UnityVersion v, int major, int minor = 0) => v >= new UnityVersion((ushort)major, (ushort)minor);

    public static bool IsLess(this UnityVersion v, int major, int minor = 0) => v < new UnityVersion((ushort)major, (ushort)minor);
}
