// Public, as an MSBuild task and its properties have to be, but nothing compiles
// against this assembly, so a name tags these members for every caller there is.
// Compiling clean is the test: SSA010 is an error in the csproj.
public class TransformTask
{
    public string SourceJson { get; set; } = "";

    public string OutputXml { get; set; } = "";

    public string FeedUrl { get; set; } = "";

    public bool Execute()
    {
        Load(FeedUrl);
        return true;
    }

    public static void Load(string url) =>
        Fetch(url);

    static void Fetch([StringSyntax(Syntax.Uri)] string value) { }
}
