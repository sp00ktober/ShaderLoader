using System.Text;

namespace ShaderLoader;

// What a DXBC container says about its program: compile target, strictness, hash.
internal static class Bytecode
{
    // The DXBC inside Unity's program data (a header of a few bytes before it).
    public static int DxbcOffset(byte[] data, int start, int size)
    {
        for (int i = 0; i + 4 <= size && i < 256; i++)
        {
            if (data[start + i] == 'D' && data[start + i + 1] == 'X' && data[start + i + 2] == 'B' && data[start + i + 3] == 'C')
                return i;
        }
        throw new InvalidOperationException("no DXBC in the program data");
    }

    public static byte[] FromProgramData(byte[] data, int start, int size)
    {
        int offset = DxbcOffset(data, start, size);
        var dxbc = new byte[size - offset];
        Array.Copy(data, start + offset, dxbc, 0, dxbc.Length);
        return dxbc;
    }

    // The data offset and size of the first chunk with one of these tags, or (-1, 0) when the container has none.
    public static (int Offset, int Size) Chunk(byte[] dxbc, params string[] tags)
    {
        int count = BitConverter.ToInt32(dxbc, 28);
        for (int i = 0; i < count; i++)
        {
            int chunkOffset = BitConverter.ToInt32(dxbc, 32 + 4 * i);
            if (tags.Contains(Encoding.ASCII.GetString(dxbc, chunkOffset, 4)))
                return (chunkOffset + 8, BitConverter.ToInt32(dxbc, chunkOffset + 4));
        }
        return (-1, 0);
    }

    // The SHDR or SHEX chunk's data offset.
    private static int Code(byte[] dxbc)
    {
        int offset = Chunk(dxbc, "SHDR", "SHEX").Offset;
        return offset >= 0 ? offset : throw new InvalidOperationException("no shader code chunk");
    }

    public static string Target(byte[] dxbc)
    {
        uint version = BitConverter.ToUInt32(dxbc, Code(dxbc));
        string stage = (version >> 16) switch { 0 => "ps", 1 => "vs", 2 => "gs", 3 => "hs", 4 => "ds", _ => "cs" };
        return $"{stage}_{(version >> 4) & 0xf}_{version & 0xf}";
    }

    // Compiled without refactoringAllowed, i.e. with IEEE strictness.
    public static bool Strict(byte[] dxbc)
    {
        uint first = BitConverter.ToUInt32(dxbc, Code(dxbc) + 8);
        return (first & 0x7ff) != 106 || ((first >> 11) & 1) == 0; // dcl_globalFlags
    }

    public static string Hash(byte[] dxbc) => Hashing.Hex(dxbc.Skip(4).Take(16).ToArray());
}
