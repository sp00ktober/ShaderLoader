using System.Security.Cryptography;
using System.Text;

namespace ShaderLoader;

// A folder with one file per built shader. The file's name holds the shader and its key, so a changed key is a different
// file; its content has the key, the length and a checksum, so a damaged or cut file is never trusted.
public sealed class BuildCache
{
    private const string Extension = ".slc";
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SLC1");
    private const int HeaderSize = 4 + 32 + 8 + 32;

    public string Dir { get; }

    public BuildCache(string dir) => Dir = dir;

    // The file name for a shader built under this key (a hex string).
    public static string FileName(string shader, string key)
    {
        var name = new StringBuilder();
        foreach (char c in shader)
            name.Append(char.IsLetterOrDigit(c) || c == '-' || c == '.' ? c : '_');
        if (name.Length > 80)
            name.Length = 80;
        // The sanitized name can collide (two names that differ in a space only): the key is over the exact name already.
        return name + "-" + key.Substring(0, 32) + Extension;
    }

    // The bundle in the file for this shader and key, or null when there is none or it is damaged.
    public byte[] Read(string file, string key)
    {
        string path = Path.Combine(Dir, file);
        try
        {
            if (!File.Exists(path))
                return null;
            using (var stream = File.OpenRead(path))
            {
                var header = new byte[HeaderSize];
                if (!ReadFully(stream, header) || !header.Take(4).SequenceEqual(Magic))
                    return null;
                if (!header.Skip(4).Take(32).SequenceEqual(Hex(key)))
                    return null;
                long length = BitConverter.ToInt64(header, 36);
                if (length < 0 || stream.Length != HeaderSize + length)
                    return null;
                var payload = new byte[length];
                if (!ReadFully(stream, payload) || !header.Skip(44).SequenceEqual(Hashing.Sha256(payload)))
                    return null;
                return payload;
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Writes the file whole or not at all. Throws IOException when it cannot.
    public void Write(string file, string key, byte[] bundle)
    {
        if (!Directory.Exists(Dir))
            Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, file), temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                stream.Write(Magic, 0, Magic.Length);
                stream.Write(Hex(key), 0, 32);
                stream.Write(BitConverter.GetBytes((long)bundle.Length), 0, 8);
                stream.Write(Hashing.Sha256(bundle), 0, 32);
                stream.Write(bundle, 0, bundle.Length);
            }
            if (File.Exists(path))
                File.Delete(path);
            File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    // Deletes every cache file (and left-over temporary file) that is not one of keep. Returns how many.
    public int Prune(ICollection<string> keep)
    {
        if (!Directory.Exists(Dir))
            return 0;
        int removed = 0;
        foreach (string path in Directory.GetFiles(Dir).Where(p => p.EndsWith(Extension, StringComparison.Ordinal) || p.EndsWith(".tmp", StringComparison.Ordinal)))
        {
            if (keep.Contains(Path.GetFileName(path)))
                continue;
            try
            {
                File.Delete(path);
                removed++;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }

    private static bool ReadFully(Stream stream, byte[] buffer)
    {
        int at = 0;
        while (at < buffer.Length)
        {
            int n = stream.Read(buffer, at, buffer.Length - at);
            if (n <= 0)
                return false;
            at += n;
        }
        return true;
    }

    private static byte[] Hex(string key) =>
        Enumerable.Range(0, 32).Select(i => Convert.ToByte(key.Substring(2 * i, 2), 16)).ToArray();
}
