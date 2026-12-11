namespace UpstreamPolyfillLib;

// Carries the polyfilled StringSyntaxAttribute, the generated types and the
// shortcuts, all internal, all visible to UpstreamReferencingConsumer.
public class PolyfillHolder
{
    [Regex]
    public string Pattern { get; set; } = "";

    [return: Json]
    public static string Build() => "{}";
}
