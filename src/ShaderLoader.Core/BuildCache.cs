namespace ShaderLoader;

// A folder with one file per built shader. The file's name is its key (short, as mod-manager profile paths are deep), so a
// changed key is a different file; its content is the SHA-256 of the bundle and the bundle, so a damaged or cut file is
// never trusted. Reading a file touches it, so Prune can tell the files nobody asks for any more.
internal sealed class BuildCache
{
    private const string Extension = ".slc";
    private const int ChecksumSize = 32;

    public string Dir { get; }

    public BuildCache(string dir) => Dir = dir;

    // The file name for a key (a hex string).
    public static string FileName(string key) => key.Substring(0, 32) + Extension;

    // The bundle in the file, or null when there is none or it is damaged.
    public byte[] Read(string file)
    {
        try
        {
            string path = Path.Combine(Dir, file);
            if (!File.Exists(path))
                return null;
            byte[] content = File.ReadAllBytes(path);
            if (content.Length < ChecksumSize)
                return null;
            byte[] bundle = new byte[content.Length - ChecksumSize];
            Array.Copy(content, ChecksumSize, bundle, 0, bundle.Length);
            if (!content.Take(ChecksumSize).SequenceEqual(Hashing.Sha256(bundle)))
                return null;
            Touch(path);
            return bundle;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            // a file another instance holds
        }
    }

    // Writes the file. A write that stops half way leaves a file Read does not trust. Throws IOException when it cannot.
    // (Not through a temporary file and a rename: under Wine's Mono the rename fails with no error code when several
    // threads write at once.)
    public void Write(string file, byte[] bundle)
    {
        if (!Directory.Exists(Dir))
            Directory.CreateDirectory(Dir);
        using (var stream = File.Create(Path.Combine(Dir, file)))
        {
            stream.Write(Hashing.Sha256(bundle), 0, ChecksumSize);
            stream.Write(bundle, 0, bundle.Length);
        }
    }

    // Deletes the cache files not in keep that nobody read or wrote for maxAge. Returns how many.
    public int Prune(ICollection<string> keep, TimeSpan maxAge, DateTime now)
    {
        if (!Directory.Exists(Dir))
            return 0;
        int removed = 0;
        foreach (string path in Directory.GetFiles(Dir).Where(p => p.EndsWith(Extension, StringComparison.Ordinal)))
        {
            if (keep.Contains(Path.GetFileName(path)))
                continue;
            try
            {
                if (now - File.GetLastWriteTimeUtc(path) < maxAge)
                    continue;
                File.Delete(path);
                removed++;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // a file in use stays
            }
        }
        return removed;
    }
}
