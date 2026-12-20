using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ShaderLoader;

// SHA-256 helpers for cache keys and checksums.
internal static class Hashing
{
    public static byte[] Sha256(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return sha.ComputeHash(bytes);
    }

    public static byte[] Sha256(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return sha.ComputeHash(stream);
    }

    public static string Hex(byte[] bytes)
    {
        var text = new StringBuilder(bytes.Length * 2);
        foreach (byte b in bytes)
            text.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return text.ToString();
    }
}
