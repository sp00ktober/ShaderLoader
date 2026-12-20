using System.Globalization;

namespace ShaderLoader;

// A row of variants.tsv, which a dump or an edit run writes beside the programs' files: where the program is in its
// shader, its compile target, and whether it converted ("ok") or why not.
internal sealed class VariantRow
{
    public const string Header = "blob\tsubshader\tpass\tpass_name\tlight_mode\tstage\ttarget\tstrict\tkeywords\ttiers\tdxbc\tstatus";

    private const int ColumnCount = 12;
    private const string Ok = "ok";

    public string Blob = "", SubShader = "", Pass = "", PassName = "", LightMode = "", Stage = "", Target = "", Strict = "";
    public string Keywords = "", Tiers = "", Dxbc = "", Status = Ok;

    public bool IsOk => Status == Ok;

    // The row of a program, named blob: its keywords as the program lists them.
    public static VariantRow Of(string blob, ShaderProgram program) => new VariantRow
    {
        Blob = blob,
        SubShader = program.SubShader.ToString(CultureInfo.InvariantCulture),
        Pass = program.Pass.ToString(CultureInfo.InvariantCulture),
        PassName = program.PassName,
        LightMode = program.LightMode,
        Stage = program.Stage,
        Target = program.Target,
        Strict = program.Strict ? "1" : "0",
        Keywords = string.Join(" ", program.Keywords),
        Tiers = string.Join(",", program.Tiers),
        Dxbc = program.Hash,
    };

    // The status of a program that did not convert: the message on one line.
    public static string Error(string message) => "error: " + message.Replace('\t', ' ').Replace('\n', ' ');

    // The suffix of the files of a variant that adds keywords: "+A+B", or nothing.
    public static string KeywordSuffix(string[] addedKeywords) => addedKeywords.Length == 0 ? "" : "+" + string.Join("+", addedKeywords);

    public static VariantRow Parse(string line)
    {
        string[] columns = line.Split('\t');
        if (columns.Length != ColumnCount)
            throw new FormatException($"{columns.Length} columns in a variants.tsv row, expected {ColumnCount}: {line}");
        return new VariantRow
        {
            Blob = columns[0],
            SubShader = columns[1],
            Pass = columns[2],
            PassName = columns[3],
            LightMode = columns[4],
            Stage = columns[5],
            Target = columns[6],
            Strict = columns[7],
            Keywords = columns[8],
            Tiers = columns[9],
            Dxbc = columns[10],
            Status = columns[11],
        };
    }

    public override string ToString() => string.Join("\t", Blob, SubShader, Pass, PassName, LightMode, Stage, Target, Strict, Keywords, Tiers, Dxbc, Status);
}
