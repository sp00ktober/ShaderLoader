using System.Text;

namespace ShaderLoader;

// Unity's strings: a 32-bit length, the UTF-8 bytes, then zeros up to a multiple of four.
internal static class AlignedStrings
{
    public static string ReadAlignedString(this BinaryReader reader)
    {
        string text = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
        reader.Align();
        return text;
    }

    public static void WriteAlignedString(this BinaryWriter writer, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        writer.Write(bytes.Length);
        writer.Write(bytes);
        writer.Write(new byte[(4 - bytes.Length % 4) % 4]);
    }

    // Moves the reader to the next multiple of four.
    public static void Align(this BinaryReader reader) => reader.BaseStream.Position = (reader.BaseStream.Position + 3) & ~3;
}
