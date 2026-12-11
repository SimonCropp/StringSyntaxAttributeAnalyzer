using UpstreamLib;
using UpstreamPolyfillLib;

// Deliberately references the generator-emitted types by simple name so the
// global using from the analyzer brings them into scope. UpstreamLib and
// UpstreamPolyfillLib each carry a copy and grant this assembly InternalsVisibleTo,
// so any copy of theirs visible here makes these references ambiguous (CS0433) or
// collide with this assembly's own (CS0436).
public class DownstreamSample
{
    [StringSyntax(Syntax.Regex)]
    public string Pattern { get; set; } = "";

    [UnionSyntax(Syntax.Json, Syntax.Xml)]
    public string Payload { get; set; } = "";

    [Json]
    public string Body { get; set; } = "";

    [ReturnSyntax(Syntax.Json)]
    public static string Build() => PolyfillHolder.Build();

    [return: Json]
    public static string Shortcut() => Build();

    // [Any] is the wildcard, so a value of any syntax flows into it unreported. Read as
    // a plain "Any" tag, both calls below would be mismatches (SSA001).
    static void Log([Any] string value) =>
        Console.WriteLine(value);

    public void Consume()
    {
        var upstream = new UpstreamHolder();
        Pattern = upstream.Pattern;
        Pattern = new PolyfillHolder().Pattern;
        Log(Body);
        Log(Pattern);
    }
}
