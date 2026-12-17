public class MismatchAnalyzerTests
{
    [Test]
    public async Task FormatMismatch_ArgumentToParameter()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.DateTimeFormat)]
                public string Value { get; set; }

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        var message = diagnostics[0].GetMessage();
        await Assert.That(message.Contains("DateTimeFormat")).IsTrue();
        await Assert.That(message.Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task FormatMismatch_PropertyToProperty_Assignment()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.DateTimeFormat)]
                public string Format { get; set; }

                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Copy() => Format = Pattern;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task FormatMismatch_ObjectInitializer()
    {
        var source = """
                     public class Target
                     {
                         [StringSyntax(StringSyntaxAttribute.Regex)]
                         public string Pattern { get; set; }
                     }

                     public class Holder
                     {
                         [StringSyntax(StringSyntaxAttribute.DateTimeFormat)]
                         public string Format { get; set; }

                         public Target Create() => new Target { Pattern = Format };
                     }
                     """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task GenericExtensionMethodReturnSource_InConstructor_IsUnknown()
    {
        var source =
            """
            public static class ConfigExtensions
            {
                public static T GetRequiredValue<T>(this Config c, string key) => default!;
            }
            public class Config { }
            public class AppSettings
            {
                [StringSyntax(StringSyntaxAttribute.Uri)]
                public string Url { get; set; }

                public AppSettings(Config configuration)
                {
                    Url = configuration.GetRequiredValue<string>("URL");
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task MissingSourceFormat_ArgumentToParameter()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Holder
            {
                public string Value { get; set; }

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
        await Assert.That(diagnostics[0].GetMessage().Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task MissingSourceFormat_PropertyInitializer()
    {
        var source =
            """
            public class Source
            {
                public string Raw { get; set; }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use(Source src) => Pattern = src.Raw;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task DroppedFormat_AssignPropertyToUnattributed()
    {
        var source =
            """
            public class Target
            {
                public string Value { get; set; }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use(Target target) => target.Value = Pattern;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA003");
        await Assert.That(diagnostics[0].GetMessage().Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task DroppedFormat_ArgumentToParameter()
    {
        var source =
            """
            public class Target
            {
                public void Consume(string value) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use(Target target) => target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA003");
    }

    [Test]
    public async Task MatchingFormats_NoDiagnostic()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use(Target target) => target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyWildcard_TaggedSourceToWildcardParameter_NoSSA003()
    {
        // The `[StringSyntax("*")]` wildcard means "accepts any syntax" — passing a
        // tagged value into it must not fire SSA003 (this is the Verify(...) case).
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("*")] string value) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use(Target target) => target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyWildcard_BareSourceToWildcardParameter_NoSSA002()
    {
        // Critical: the wildcard must NOT be modelled as a Present tag with value "*",
        // or a bare (untagged) source flowing into it would spuriously fire SSA002.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("*")] string value) { }
            }

            public class Holder
            {
                public string Raw { get; set; }

                public void Use(Target target) => target.Consume(Raw);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyWildcard_WildcardSourceToTaggedTarget_NoDiagnostic()
    {
        // The wildcard is symmetric — a value declared `[StringSyntax("*")]` matches
        // any target, so neither SSA001 nor SSA002 fires when it flows into a tagged slot.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Holder
            {
                [StringSyntax("*")]
                public string Anything { get; set; }

                public void Use(Target target) => target.Consume(Anything);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyWildcard_Equality_NoDiagnostic()
    {
        // A `==`/`!=` comparison against a wildcard can never be a mismatch, so no
        // SSA004/SSA005.
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                [StringSyntax("*")]
                public string Anything { get; set; }

                public bool Check() => Pattern == Anything;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyWildcard_CrossAssemblyTaggedReturn_NoSSA003()
    {
        // Mirrors the real Verify scenario: a referenced library exposes
        // `Verify([StringSyntax("*")] string)` (read from metadata), and the consumer
        // passes a `[ReturnSyntax]`-tagged method result into it.
        var library =
            """
            namespace Lib;

            public static class Verifier
            {
                public static void Verify([StringSyntax("*")] string target) { }
            }
            """;

        var consumer =
            """
            using Lib;

            public class Tests
            {
                [ReturnSyntax("Markdown")]
                static string BuildBody() => "# heading";

                public void Run() => Verifier.Verify(BuildBody());
            }
            """;

        var diagnostics = await GetCrossAssemblyDiagnostics(library, consumer);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    // A library built for netstandard2.0 or net4x carries its own internal
    // StringSyntaxAttribute — this package's generator emits one into every such
    // consumer. The annotation it applies is therefore a *different symbol* from the
    // consumer's own StringSyntaxAttribute, which is why these are matched by name and
    // namespace rather than by identity. The existing cross-assembly tests all build the
    // library against the net10 BCL, where both sides share one symbol and identity
    // comparison happens to work.
    const string polyfilledLibrary =
        """
        namespace System.Diagnostics.CodeAnalysis
        {
            [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property)]
            internal sealed class StringSyntaxAttribute(string syntax) : Attribute
            {
                public string Syntax { get; } = syntax;
            }
        }

        public static class Messages
        {
            public static void TakeJson([System.Diagnostics.CodeAnalysis.StringSyntax("Json")] string value)
            {
            }
        }
        """;

    [Test]
    public async Task PolyfilledLibrary_MatchingValue_NoDiagnostic()
    {
        var consumer =
            """
            public class Consumer
            {
                [StringSyntax("Json")]
                public string Payload { get; set; } = "";

                public void Run() => Messages.TakeJson(Payload);
            }
            """;

        var diagnostics = await GetCrossAssemblyDiagnostics(polyfilledLibrary, consumer, runGeneratorOnLibrary: false);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task PolyfilledLibrary_MismatchedValue_ReportsSSA001()
    {
        // Unrecognised, the parameter reads as unannotated and the mismatch is reported
        // as SSA003 — "the target has no StringSyntax attribute" — offering a fix that
        // adds an annotation the parameter already has.
        var consumer =
            """
            public class Consumer
            {
                [StringSyntax("Xml")]
                public string Document { get; set; } = "";

                public void Run() => Messages.TakeJson(Document);
            }
            """;

        var diagnostics = await GetCrossAssemblyDiagnostics(polyfilledLibrary, consumer, runGeneratorOnLibrary: false);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001"]);
    }

    [Test]
    public async Task StringLiteralSource_NoDiagnostic()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Caller
            {
                public void Use(Target target) => target.Consume("[a-z]+");
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task NoStringSyntaxAnywhere_NoDiagnostic()
    {
        var source =
            """
            public class Target
            {
                public void Consume(string value) { }
            }

            public class Holder
            {
                public string Value { get; set; }

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task CustomFormatString_Mismatch()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("custom-a")] string value) { }
            }

            public class Holder
            {
                [StringSyntax("custom-b")]
                public string Value { get; set; }

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task FirstCharCaseInsensitive_NoDiagnostic()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("json")] string value) { }
            }

            public class Holder
            {
                [StringSyntax("Json")]
                public string Value { get; set; }

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task MidStringCaseDifference_StillMismatch()
    {
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("json")] string value) { }
            }

            public class Holder
            {
                [StringSyntax("jSon")]
                public string Value { get; set; }

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task EqualityMismatch_FiresOnEqualsOperator()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                [StringSyntax(StringSyntaxAttribute.DateTimeFormat)]
                public string Format { get; set; }

                public bool Check() => Pattern == Format;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA004");
        var message = diagnostics[0].GetMessage();
        await Assert.That(message.Contains("Regex")).IsTrue();
        await Assert.That(message.Contains("DateTimeFormat")).IsTrue();
    }

    [Test]
    public async Task EqualityMismatch_FiresOnNotEqualsOperator()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                [StringSyntax(StringSyntaxAttribute.DateTimeFormat)]
                public string Format { get; set; }

                public bool Check() => Pattern != Format;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA004");
    }

    [Test]
    public async Task EqualityMatching_NoDiagnostic()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string A { get; set; }

                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string B { get; set; }

                public bool Check() => A == B;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task EqualityWithLiteral_NoDiagnostic()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public bool Check() => Pattern == "[a-z]+";
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task EqualityWithUnattributed_FiresSSA005()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public string Raw { get; set; }

                public bool Check() => Pattern == Raw;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA005");
        await Assert.That(diagnostics[0].GetMessage().Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task EqualityWithUnattributed_RightSide_FiresSSA005()
    {
        var source =
            """
            public class Holder
            {
                public string Raw { get; set; }

                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public bool Check() => Raw == Pattern;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA005");
    }

    [Test]
    public async Task DroppedFormat_ObjectParameter_NoDiagnostic()
    {
        var source =
            """
            public class Logger
            {
                public static void Log(string message, object value) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use() => Logger.Log("processing {Pattern}", Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DroppedFormat_ParamsObjectArray_NoDiagnostic()
    {
        var source =
            """
            public class Logger
            {
                public static void Log(string message, params object?[] args) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use() => Logger.Log("processing {Pattern} and {Other}", Pattern, 42);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DroppedFormat_GenericParameter_NoDiagnostic()
    {
        var source =
            """
            public static class Extensions
            {
                public static T Echo<T>(T value) => value;
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public string Use() => Extensions.Echo(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DroppedFormat_StringParameter_StillFires()
    {
        // Regression guard: SSA003 must still fire for genuine string-typed slots —
        // the generic-slot suppression shouldn't swallow real dropped-format cases.
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public static void Consume(string value) { }

                public void Use() => Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA003");
    }

    [Test]
    public async Task DroppedFormat_SystemNamespace_Suppressed()
    {
        // Passing a StringSyntax-attributed string to a System.* API (string.Concat here)
        // would normally fire SSA003 — but we can't add attributes to the BCL, so the
        // default suppression list (System*, Microsoft*) skips it.
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public string Use() => string.Concat(Pattern, "-suffix");
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DroppedFormat_CustomNamespace_NotSuppressed()
    {
        // Regression guard: user code (outside System/Microsoft) should still fire SSA003.
        var source =
            """
            namespace MyLibrary
            {
                public class Target
                {
                    public static void Consume(string value) { }
                }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use() => MyLibrary.Target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA003");
    }

    [Test]
    public async Task DroppedFormat_CustomSuppressionList_Honoured()
    {
        var source =
            """
            namespace MyLegacy
            {
                public class Target
                {
                    public static void Consume(string value) { }
                }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use() => MyLegacy.Target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(
            source,
            editorConfig: "stringsyntax.suppressed_target_namespaces = MyLegacy*");

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task DroppedFormat_PerTreeEditorConfig_Honoured()
    {
        // Real `.editorconfig` `[*.cs]` keys land in GetOptions(tree), not
        // GlobalOptions. This test uses a provider that ONLY exposes the
        // suppression option per-tree, to guard against a regression where the
        // analyzer reads from GlobalOptions only (which would force consumers to
        // use `.globalconfig`).
        var source =
            """
            namespace MyLegacy
            {
                public class Target
                {
                    public static void Consume(string value) { }
                }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; }

                public void Use() => MyLegacy.Target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(
            source,
            editorConfig: "stringsyntax.suppressed_target_namespaces = MyLegacy*",
            perTreeOnly: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UnionSyntax_OverlappingSets_NoDiagnostic()
    {
        var source =
            """
            public class Holder
            {
                [UnionSyntax("html", "xml")]
                public string Markup { get; set; }

                public static void Consume([UnionSyntax("html", "js")] string value) { }

                public void Use() => Consume(Markup);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UnionSyntax_DisjointSets_FiresSSA001()
    {
        var source =
            """
            public class Holder
            {
                [UnionSyntax("html", "xml")]
                public string Markup { get; set; }

                public static void Consume([UnionSyntax("json", "yaml")] string value) { }

                public void Use() => Consume(Markup);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task UnionSyntax_MatchesStringSyntax_NoDiagnostic()
    {
        var source =
            """
            public class Holder
            {
                [UnionSyntax("html", "xml")]
                public string Markup { get; set; }

                public static void ConsumeXml([StringSyntax("xml")] string value) { }

                public void Use() => ConsumeXml(Markup);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task StringSyntax_MatchesUnionSyntax_NoDiagnostic()
    {
        // Symmetric to the previous test — source is StringSyntax, target is UnionSyntax.
        var source =
            """
            public class Holder
            {
                [StringSyntax("xml")]
                public string Markup { get; set; }

                public static void ConsumeUnion([UnionSyntax("html", "xml")] string value) { }

                public void Use() => ConsumeUnion(Markup);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UnionSyntax_WithText_AcceptsUntaggedSource()
    {
        // `[UnionSyntax("Html","Text")]` declares the slot also accepts plain text,
        // so an untagged source flowing in is fine — no SSA002.
        var source =
            """
            public class Holder
            {
                public string Description { get; set; }

                public static void Consume([UnionSyntax("Html", "Text")] string value) { }

                public void Use() => Consume(Description);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UnionSyntax_WithoutText_UntaggedSourceFiresSSA002()
    {
        // A union without a Text option is still strict — SSA002 fires.
        var source =
            """
            public class Holder
            {
                public string Description { get; set; }

                public static void Consume([UnionSyntax("Html", "Xml")] string value) { }

                public void Use() => Consume(Description);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task StringSyntaxText_UntaggedSourceFiresSSA002()
    {
        // The lenient behaviour is scoped to unions — a single `[StringSyntax("Text")]`
        // is still strict, so an untagged source fires SSA002.
        var source =
            """
            public class Holder
            {
                public string Description { get; set; }

                public static void Consume([StringSyntax("Text")] string value) { }

                public void Use() => Consume(Description);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task UnionSyntax_SingleOption_FiresSSA006()
    {
        var source =
            """
            public class Holder
            {
                [UnionSyntax("html")]
                public string Markup { get; set; }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA006");
        await Assert.That(diagnostics[0].GetMessage().Contains("html")).IsTrue();
    }

    [Test]
    public async Task UnionSyntax_MultipleOptions_NoSSA006()
    {
        var source =
            """
            public class Holder
            {
                [UnionSyntax("html", "xml")]
                public string Markup { get; set; }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UnionSyntax_EmptyOptions_NoSSA006()
    {
        // Regression: `[UnionSyntax()]` (params array, zero values) previously
        // tripped the singleton path — length < 2 short-circuited to a
        // diagnostic whose message said "has only one option" with an empty
        // "" value, and whose codefix emitted `[StringSyntax("")]`. The zero
        // case isn't a singleton to collapse; it's a user error that should
        // stay silent here (the empty attribute carries no useful info, so
        // the replace-with-StringSyntax fix has nothing to target).
        var source =
            """
            public class Holder
            {
                [UnionSyntax()]
                public string Markup { get; set; }
            }
            """;

        var diagnostics = await GetDiagnostics(source);
        var ssa006 = diagnostics.Where(_ => _.Id == "SSA006").ToArray();
        await Assert.That(ssa006.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UnionSyntax_CrossAssembly_FiresSSA003()
    {
        // Reproduces the real-world case where the UnionSyntax-attributed property lives
        // in a separate assembly (messages package). Each assembly gets its own internal
        // UnionSyntaxAttribute from the generator, so symbol-identity comparison would
        // miss the attribute. Matching by metadata name fixes it.
        var messagesSource =
            """
            public class Message
            {
                [UnionSyntax("html", "xml")]
                public string Body { get; set; }
            }
            """;

        var consumerSource =
            """
            public class Receiver
            {
                public string Body { get; set; }

                public void Copy(Message message) => Body = message.Body;
            }
            """;

        var diagnostics = await GetCrossAssemblyDiagnostics(messagesSource, consumerSource);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA003");
        var message = diagnostics[0].GetMessage();
        await Assert.That(message.Contains("html")).IsTrue();
        await Assert.That(message.Contains("xml")).IsTrue();
    }

    [Test]
    public async Task FieldSource_Mismatch()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Field;

                public void Consume([StringSyntax(StringSyntaxAttribute.DateTimeFormat)] string value) { }

                public void Use() => Consume(Field);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task RecordPrimaryCtorParameterAttribute_AppliesToGeneratedProperty()
    {
        var source =
            """
            public record Holder([StringSyntax(StringSyntaxAttribute.Regex)] string Pattern);

            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use(Holder holder) => Consume(holder.Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task RecordPrimaryCtorParameterAttribute_PropertyMismatchAgainstTarget()
    {
        var source =
            """
            public record Holder([StringSyntax(StringSyntaxAttribute.DateTimeFormat)] string Pattern);

            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use(Holder holder) => Consume(holder.Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task ReturnSyntax_MatchingFormat_NoDiagnostic()
    {
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                [ReturnSyntax(StringSyntaxAttribute.Regex)]
                public string GetPattern() => "[a-z]+";

                public void Use() => Consume(GetPattern());
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ReturnSyntax_MismatchedFormat_SSA001()
    {
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                [ReturnSyntax(StringSyntaxAttribute.DateTimeFormat)]
                public string GetFormat() => "yyyy";

                public void Use() => Consume(GetFormat());
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task ReturnSyntax_MethodWithoutAttribute_FiresSSA002()
    {
        // User-code method returning a string and flowing into a [StringSyntax] target
        // — no [ReturnSyntax], no suppressed namespace — should fire SSA002 and be
        // fixable by adding [ReturnSyntax] to the method.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public string GetPattern() => "[a-z]+";

                public void Use() => Consume(GetPattern());
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task ReturnSyntax_BclMethodSource_Suppressed()
    {
        // string.Format lives under System.* — suppressed_target_namespaces default
        // covers it, so SSA002 should not fire even though the return is not annotated.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use() => Consume(string.Format("{0}", 1));
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ReturnSyntax_UnionValues_MatchingUnionTarget_NoDiagnostic()
    {
        // ReturnSyntax(params string[]) lets a method return-type carry union semantics.
        // Matching [UnionSyntax(...)] on the receiving parameter/property should round-trip
        // cleanly — no mismatch diagnostic.
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Target
            {
                [UnionSyntax("Html", "Xml")]
                public string Body { get; set; }
            }

            public class Holder
            {
                [ReturnSyntax("Html", "Xml")]
                public string Build() => "<x/>";

                public void Use(Target target) => target.Body = Build();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ReturnSyntax_UnionValues_MismatchedUnionTarget_SSA001()
    {
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Target
            {
                [UnionSyntax("Html", "Xml")]
                public string Body { get; set; }
            }

            public class Holder
            {
                [ReturnSyntax("Json", "Regex")]
                public string Build() => "{}";

                public void Use(Target target) => target.Body = Build();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task ReturnSyntax_SourceAnnotated_TargetBare_SSA003()
    {
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Consumer
            {
                public void Consume(string value) { }

                [ReturnSyntax(StringSyntaxAttribute.Regex)]
                public string GetPattern() => "[a-z]+";

                public void Use() => Consume(GetPattern());
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA003");
    }

    [Test]
    public async Task LocalVariable_LanguageComment_MatchingSyntax_NoDiagnostic()
    {
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use()
                {
                    // language=regex
                    var pattern = "[a-z]+";
                    Consume(pattern);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_RegexpToken_NormalizedToRegex()
    {
        // Rider doc uses `regexp`; BCL constant is `Regex`. Verify the normalization
        // so `//language=regexp` matches `[StringSyntax("Regex")]`.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use()
                {
                    //language=regexp
                    var pattern = "[a-z]+";
                    Consume(pattern);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_BlockFormInline_NoDiagnostic()
    {
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use()
                {
                    var pattern = /*language=regex*/ "[a-z]+";
                    Consume(pattern);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_Mismatched_FiresSSA001()
    {
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use()
                {
                    //language=json
                    var payload = "{}";
                    Consume(payload);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LocalVariable_NoComment_FiresSSA002()
    {
        // An unannotated local flowing into a [StringSyntax] target fires SSA002,
        // fixable by adding a //language=<name> comment above the declaration.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use()
                {
                    var pattern = "[a-z]+";
                    Consume(pattern);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task LocalVariable_OutVar_NoDiagnostic()
    {
        // `out var` declares via SingleVariableDesignationSyntax, not
        // LocalDeclarationStatementSyntax — there's no place to attach a
        // `// language=<name>` comment, so the diagnostic would be unfixable.
        // Treat as Unknown (same as an invocation result) rather than firing
        // SSA002 with a codefix that silently lands on the wrong node.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Json)] string value) { }

                public bool TryGet(string key, out string value) { value = ""; return true; }

                public void Use()
                {
                    if (TryGet("k", out var payload))
                    {
                        Consume(payload);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_PatternDesignation_NoDiagnostic()
    {
        // `is string s` also declares via SingleVariableDesignationSyntax. Same
        // reasoning as out-var: no fixable host, so suppress rather than warn.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Json)] string value) { }

                public void Use(object obj)
                {
                    if (obj is string s)
                    {
                        Consume(s);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_PrefixOption_Ignored()
    {
        // Rider allows `//language=css prefix=body{ postfix=}`. We ignore the
        // prefix/postfix options — they don't affect syntax identity.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }

                public void Use()
                {
                    //language=regex prefix=^ postfix=$
                    var pattern = "[a-z]+";
                    Consume(pattern);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_PipeDelimitedUnion_MatchesUnionTarget()
    {
        // `//language=json|csv` expresses the same union shape as
        // `[UnionSyntax(Syntax.Json, Syntax.Csv)]`. The local flows into the
        // union-typed property without SSA002.
        var source =
            """
            public class DataUpload
            {
                [UnionSyntax("Json", "Csv")]
                public string FileContents { get; set; }
            }

            public class Consumer
            {
                public void Use(DataUpload upload)
                {
                    //language=json|csv
                    var fileContents = "{}";
                    upload.FileContents = fileContents;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_PipeDelimitedUnion_OverlapsSingleTarget()
    {
        // Union source overlaps a single-valued target on `Json` — no mismatch.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Json)] string value) { }

                public void Use()
                {
                    //language=json|csv
                    var payload = "{}";
                    Consume(payload);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalVariable_LanguageComment_PipeDelimitedUnion_NoOverlap_FiresSSA001()
    {
        // No overlap between `json|csv` and `Xml` — SSA001.
        var source =
            """
            public class Consumer
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Xml)] string value) { }

                public void Use()
                {
                    //language=json|csv
                    var payload = "{}";
                    Consume(payload);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_StringSyntaxWithKnownValue_ReportsSSA007()
    {
        var source =
            """
            class Holder
            {
                [StringSyntax("Html")]
                public string Body { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA007");
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
    }

    [Test]
    public async Task AnyShortcut_TaggedSourceToAnyParameter_NoSSA003()
    {
        var source =
            """
            public class Target
            {
                public void Consume([Any] string value) { }
            }

            public class Holder
            {
                [Regex]
                public string Pattern { get; set; } = "";

                public void Use(Target target) => target.Consume(Pattern);
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyShortcut_BareSourceToAnyParameter_NoSSA002()
    {
        // `[Any]` is the wildcard, not a tag with the value "*", so an untagged value
        // flowing into it asks for nothing.
        var source =
            """
            public class Target
            {
                public void Consume([Any] string value) { }
            }

            public class Holder
            {
                public string Raw { get; set; } = "";

                public void Use(Target target) => target.Consume(Raw);
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnyShortcut_AnySourceToTaggedTarget_NoDiagnostic()
    {
        var source =
            """
            public class Target
            {
                public void Consume([Regex] string value) { }
            }

            public class Holder
            {
                [Any]
                public string Anything { get; set; } = "";

                public void Use(Target target) => target.Consume(Anything);
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_StringSyntaxWildcard_ReportsSSA007ForAny()
    {
        var source =
            """
            class Holder
            {
                [StringSyntax(Syntax.Any)]
                public string Anything { get; set; } = "";

                public void Use([StringSyntax("*")] string value) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA007", "SSA007"]);
        await Assert.That(diagnostics.Select(_ => _.Properties["StringSyntaxValue"]!)).IsEquivalentTo(["Any", "Any"]);
        await Assert.That(diagnostics[0].GetMessage().Contains("[Any]")).IsTrue();
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_ReturnSyntaxWildcard_ReportsSSA007ForAny()
    {
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Holder
            {
                [ReturnSyntax(Syntax.Any)]
                public string Build() => "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA007");
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Any");
    }

    [Test]
    public async Task UserDefinedAnyAttribute_OutsideCanonicalNamespace_IsNotTheWildcard()
    {
        // A hand-rolled `[Html]` counts as the shortcut, but the wildcard silences every
        // rule on its member and `Any` is a common attribute name, so only the generated
        // `[Any]` is read as it. Here the property is untagged, so SSA002 reports it.
        var source =
            """
            namespace MyApp;

            [System.AttributeUsage(System.AttributeTargets.Property)]
            public sealed class AnyAttribute : System.Attribute;

            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Holder
            {
                [Any]
                public string Value { get; set; } = "";

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002"]);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_StringSyntaxWithLowercaseValue_ReportsSSA007()
    {
        var source =
            """
            class Holder
            {
                [StringSyntax("html")]
                public string Body { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA007");
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Html");
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_ReturnShortcutOnMethod_MatchingTarget_NoDiagnostic()
    {
        // `[return: Json]` on a method should round-trip against `[Json]` on the
        // consuming parameter.
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Consumer
            {
                public void Consume([Json] string value) { }

                [return: Json]
                public string Build() => "{}";

                public void Use() => Consume(Build());
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_ReturnShortcutOnMethod_MismatchedTarget_SSA001()
    {
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Consumer
            {
                public void Consume([Regex] string value) { }

                [return: Json]
                public string Build() => "{}";

                public void Use() => Consume(Build());
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_ReturnSyntaxKnownValue_ReportsSSA007()
    {
        // [ReturnSyntax("Json")] with the Json shortcut available — SSA007 should fire
        // suggesting the `[return: Json]` replacement.
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Holder
            {
                [ReturnSyntax("Json")]
                public string Build() => "{}";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA007");
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Json");
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_ReturnSyntaxUnionValue_NoSSA007()
    {
        // Multi-value ReturnSyntax can't collapse to a single shortcut — SSA007 stays silent.
        var source =
            """
            using StringSyntaxAttributeAnalyzer;

            public class Holder
            {
                [ReturnSyntax("Json", "Html")]
                public string Build() => "{}";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Count(_ => _.Id == "SSA007")).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_NotOptedIn_StringSyntaxWithKnownValue_NoDiagnostic()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax("Html")]
                public string Body { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_StringSyntaxWithUnknownValue_NoDiagnostic()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax("my-custom-format")]
                public string Value { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_MatchingTarget_NoDiagnostic()
    {
        var source =
            """
            public class Target
            {
                public void Consume([Regex] string value) { }
            }

            public class Holder
            {
                [Regex]
                public string Value { get; set; } = "";

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_MismatchTarget_ReportsSSA001()
    {
        var source =
            """
            public class Target
            {
                public void Consume([Regex] string value) { }
            }

            public class Holder
            {
                [Html]
                public string Value { get; set; } = "";

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        var message = diagnostics[0].GetMessage();
        await Assert.That(message.Contains("Html")).IsTrue();
        await Assert.That(message.Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_MatchesNameConvention_NoSSA008_WithoutConventionsOptIn()
    {
        // Without the `name_conventions` opt-in a name implies nothing, so `[Html]` on a
        // parameter named `html` is what tags it. SSA008's fix deletes the attribute,
        // which would leave the parameter untagged. SSA007 asks for this very shortcut,
        // so reporting it here also set the two rules against each other.
        var source =
            """
            public class Holder
            {
                public void Use([Html] string html) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_MatchesNameConvention_KeepsItsTag_WithoutConventionsOptIn()
    {
        // The tag the shortcut carries is what makes this a mismatch (SSA001). With the
        // attribute deleted, as SSA008 used to ask, it was only a missing annotation.
        var source =
            """
            public class Target
            {
                public void Consume([Regex] string value) { }
            }

            public class Holder
            {
                public void Use(Target target, [Html] string html) => target.Consume(html);
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001"]);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_MatchesNameConvention_ReportsSSA008_WithConventionsOptIn()
    {
        var source =
            """
            class Holder
            {
                public void Use([Html] string html) { }
            }
            """;

        var diagnostics = await GetDiagnostics(
            source,
            editorConfig: "stringsyntax.name_conventions = enabled",
            emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA008");
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
    }

    [Test]
    public async Task StringSyntax_OptedIn_MatchesNameConvention_ReportsOnlySSA008_WithConventionsOptIn()
    {
        // SSA007 would rewrite the attribute as `[Html]`, and SSA008 delete it. Only the
        // second is reported, so a batch fix of both does not try to do both to one
        // attribute.
        var source =
            """
            class Holder
            {
                public void Use([StringSyntax("Html")] string html) { }
            }
            """;

        var diagnostics = await GetDiagnostics(
            source,
            editorConfig: "stringsyntax.name_conventions = enabled",
            emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008"]);
    }

    [Test]
    public async Task StringSyntax_OptedIn_MatchesNameConvention_OnPublicMember_ReportsNothing()
    {
        // On a member other assemblies see, the attribute is what their tools read.
        // SSA008 would delete it and SSA007 would swap it for a shortcut they cannot
        // read, so both leave it alone.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Html")]
                public string PageHtml { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(
            source,
            editorConfig: "stringsyntax.name_conventions = enabled",
            emitShortcutAttributes: true);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_StringSyntaxOnExposedMember_NoSSA007()
    {
        // Only the internal member is offered the shortcut. The public and protected
        // ones keep [StringSyntax], which other assemblies' tools read.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Html")]
                public string Body { get; set; } = "";

                [StringSyntax("Xml")]
                protected string Feed = "";

                public void Load([StringSyntax("Regex")] string pattern) { }

                [StringSyntax("Json")]
                internal string Payload { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA007"]);
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Json");
    }

    [Test]
    public async Task SSA002_FixTargetExposed_CarriesExposedProperty()
    {
        // The codefix cannot tell which members other assemblies see, so the analyzer
        // marks those fix sites for it.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("Regex")] string value) { }
            }

            public class Holder
            {
                public string Exposed { get; set; } = "";
                internal string Hidden { get; set; } = "";

                public void Use(Target target)
                {
                    target.Consume(Exposed);
                    target.Consume(Hidden);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002", "SSA002"]);
        var exposed = diagnostics.Single(_ => _.GetMessage().Contains("'Holder.Exposed'"));
        var hidden = diagnostics.Single(_ => _.GetMessage().Contains("'Holder.Hidden'"));
        await Assert.That(exposed.Properties["Exposed"]).IsEqualTo("true");
        await Assert.That(hidden.Properties.ContainsKey("Exposed")).IsFalse();
    }

    [Test]
    public async Task SSA005_BareSideExposed_CarriesExposedProperty()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax("Regex")]
                public string Pattern { get; set; } = "";

                public string Exposed { get; set; } = "";
                internal string Hidden { get; set; } = "";

                public bool Same() => Pattern == Exposed || Pattern == Hidden;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA005", "SSA005"]);
        var exposed = diagnostics.Single(_ => _.GetMessage().Contains("'Holder.Exposed'"));
        var hidden = diagnostics.Single(_ => _.GetMessage().Contains("'Holder.Hidden'"));
        await Assert.That(exposed.Properties["Exposed"]).IsEqualTo("true");
        await Assert.That(hidden.Properties.ContainsKey("Exposed")).IsFalse();
    }

    [Test]
    public async Task SSA009_ExposedProperty_CarriesExposedProperty()
    {
        // A property's SSA009 fix writes a shortcut where one is available, so the
        // analyzer marks the public one the same way as the flow rules' fix sites.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Json")]
                string payload = "";

                public string Exposed => payload;
                internal string Hidden => payload;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA009", "SSA009"]);
        var exposed = diagnostics.Single(_ => _.GetMessage().Contains("'Holder.Exposed'"));
        var hidden = diagnostics.Single(_ => _.GetMessage().Contains("'Holder.Hidden'"));
        await Assert.That(exposed.Properties["Exposed"]).IsEqualTo("true");
        await Assert.That(hidden.Properties.ContainsKey("Exposed")).IsFalse();
    }

    [Test]
    [Arguments("build_property.StringSyntaxAnalyzer_PublicApi = false")]
    [Arguments("build_property.IsTestProject = true")]
    public async Task ShortcutAttribute_OptedIn_StringSyntaxOnPublicMember_NothingCompilesAgainst_ReportsSSA007(string editorConfig)
    {
        // Where nothing compiles against the assembly no member is exposed, so a public
        // one is offered the shortcut like an internal one.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Html")]
                public string Body { get; set; } = "";

                public void Load([StringSyntax("Regex")] string pattern) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, editorConfig, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA007", "SSA007"]);
    }

    // System.Text.Json.Serialization holds JsonAttribute, the abstract base of its
    // attributes, so in a file that imports it `[Json]` is ambiguous (CS0104). SSA007
    // offers only a shortcut that binds where the annotation is; [Html] still does.
    [Test]
    public async Task ShortcutAttribute_OptedIn_ShortcutAmbiguousInFile_SkipsSSA007()
    {
        var source =
            """
            using System.Text.Json.Serialization;

            class Dto
            {
                [StringSyntax("Json")]
                [JsonPropertyName("payload")]
                public string Payload { get; set; } = "";

                [StringSyntax("Html")]
                public string Body { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        var redundant = diagnostics.Single(_ => _.Id == "SSA007");
        await Assert.That(redundant.GetMessage().Contains("\"Html\"")).IsTrue();
    }

    // A using inside a namespace is searched before the global using, so there `[Json]`
    // binds System.Text.Json.Serialization.JsonAttribute rather than the shortcut.
    [Test]
    public async Task ShortcutAttribute_OptedIn_ShortcutShadowedInNamespace_SkipsSSA007()
    {
        var source =
            """
            namespace App
            {
                using System.Text.Json.Serialization;

                class Dto
                {
                    [StringSyntax("Json")]
                    public string Payload { get; set; } = "";
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Where(_ => _.Id == "SSA007")).IsEmpty();
    }

    [Test]
    public async Task SSA012_ShortcutAmbiguousWithImportedAttributeClass()
    {
        var source =
            """
            using System.Text.Json.Serialization;

            class Dto
            {
                [Json]
                [JsonPropertyName("payload")]
                public string Payload { get; set; } = "";

                [return: Json]
                public string Build() => "{}";

                public void Load([JsonAttribute] string value) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        var ambiguous = diagnostics.Where(_ => _.Id == "SSA012").ToArray();
        await Assert.That(ambiguous.Length).IsEqualTo(3);
        await Assert.That(ambiguous.All(_ => _.Properties["StringSyntaxValue"] == "Json")).IsTrue();
    }

    [Test]
    public async Task SSA012_NotReported_WhereTheShortcutBinds()
    {
        var source =
            """
            using System.Text.Json.Serialization;

            class Dto
            {
                [JsonPropertyName("payload")]
                public string Payload { get; set; } = "";
            }

            class Holder
            {
                [StringSyntaxAttributeAnalyzer.Json]
                public string Qualified { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Where(_ => _.Id == "SSA012")).IsEmpty();
    }

    // [Xml] is left out where it would break `[XmlAttribute("id")]` (CS1614), so there is
    // no shortcut to be ambiguous, and an attribute with arguments is never a shortcut.
    [Test]
    public async Task SSA012_NotReported_ForAnotherAttributeWithArguments()
    {
        var source =
            """
            using System.Xml.Serialization;

            public class Dto
            {
                [XmlAttribute("id")]
                public string Id { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Where(_ => _.Id == "SSA012")).IsEmpty();
    }

    [Test]
    public async Task ShortcutAttribute_OnPublicMember_MatchesNameConvention_NoSSA008OrSSA010()
    {
        // A shortcut is an annotation, so SSA010 has nothing to ask for.
        var source =
            """
            public class Holder
            {
                [Html]
                public string PageHtml { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(
            source,
            editorConfig: "stringsyntax.name_conventions = enabled",
            emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ShortcutAttribute_OptedIn_NameDoesNotMatchConvention_NoSSA008()
    {
        var source =
            """
            public class Holder
            {
                public void Use([Html] string body) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task UserDefinedShortcutAttribute_OutsideCanonicalNamespace_RecognisedForMismatch()
    {
        // A user-defined `HtmlAttribute` in any namespace (not the canonical
        // `StringSyntaxAttributeAnalyzer` one) should still be recognised as the
        // `Html` shortcut. Sibling libraries like Parchment match by simple name
        // and consumers sometimes hand-roll the marker — without this the
        // analyzer silently misses real mismatches between the two attribute styles.
        var source =
            """
            namespace MyApp;

            [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property | System.AttributeTargets.Parameter)]
            public sealed class HtmlAttribute : System.Attribute;

            [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property | System.AttributeTargets.Parameter)]
            public sealed class RegexAttribute : System.Attribute;

            public class Target
            {
                public void Consume([Regex] string value) { }
            }

            public class Holder
            {
                [Html]
                public string Value { get; set; } = "";

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        var message = diagnostics[0].GetMessage();
        await Assert.That(message.Contains("Html")).IsTrue();
        await Assert.That(message.Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task StringSyntax_NameMatchesConvention_WithoutConventionsOptIn_NoSSA008()
    {
        // Plain `[StringSyntax("Html")]` without the name_conventions opt-in should
        // NOT fire SSA008 — only the shortcut-attribute form bypasses the opt-in.
        var source =
            """
            public class Holder
            {
                public void Use([StringSyntax("Html")] string html) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task SourceNameExactlyMatchesTargetValue_SuppressesSSA002()
    {
        // A field whose name equals the target's StringSyntax value is
        // self-documenting — no attribute needed, no SSA002.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("ModifiedBy")] string value) { }
            }

            public class Holder
            {
                public string ModifiedBy = "";

                public void Use(Target target) => target.Consume(ModifiedBy);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task TargetNameExactlyMatchesSourceValue_SuppressesSSA003()
    {
        // Target parameter named `ModifiedBy` receiving a `[StringSyntax("ModifiedBy")]`
        // source is already self-documenting on the target side — no SSA003.
        var source =
            """
            public class Target
            {
                public void Consume(string ModifiedBy) { }
            }

            public class Holder
            {
                [StringSyntax("ModifiedBy")]
                public string Value { get; set; } = "";

                public void Use(Target target) => target.Consume(Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task SSA007_StringSyntaxAtReturnTarget_FiresViaReturnAttributesLoop()
    {
        // `[return: StringSyntax("Html")]` is illegal C# (StringSyntaxAttribute's
        // AttributeUsage excludes ReturnValue) but Roslyn still surfaces the
        // attribute through IMethodSymbol.GetReturnTypeAttributes(). The return-
        // attributes loop in AnalyzeSymbolForRedundantStringSyntax exists so
        // SSA007 can fire here — rewriting to `[return: Html]` fixes both the
        // compile error and the redundancy in one go. Regression: keep the loop
        // live; removing it would hide a valid diagnostic on malformed source.
        var source =
            """
            namespace StringSyntaxAttributeAnalyzer
            {
                [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Parameter | System.AttributeTargets.Property | System.AttributeTargets.ReturnValue, AllowMultiple = false)]
                sealed class HtmlAttribute : System.Attribute;
            }

            public class Holder
            {
                [return: StringSyntax("Html")]
                public string Build() => "<p/>";
            }
            """;

        var diagnostics = await GetDiagnostics(source);
        var ssa007 = diagnostics.Where(_ => _.Id == "SSA007").ToArray();
        await Assert.That(ssa007.Length).IsEqualTo(1);
    }

    [Test]
    public async Task LinqLambda_ParameterInheritsElementSyntax_Mismatch()
    {
        // `Values` carries `[StringSyntax("Html")]` on an IEnumerable<string>. The
        // `s` lambda param in Select has no attribute but must inherit "Html" so
        // the mismatched argument to ConsumeRegex fires SSA001.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => Values.Select(s => { ConsumeRegex(s); return s; }).ToList();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
        await Assert.That(diagnostics[0].GetMessage().Contains("Regex")).IsTrue();
    }

    [Test]
    public async Task LinqLambda_ParameterMatchesElementSyntax_NoDiagnostic()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public void ConsumeHtml([StringSyntax("Html")] string value) { }

                public void Go() => Values.Select(s => { ConsumeHtml(s); return s; }).ToList();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task SelfReferentialEnumerable_DoesNotStackOverflow()
    {
        // `Node : IEnumerable<Node>` would have infinite-recursed through
        // TryGetKvpTypeArgs → TryGetEnumerableElementType → TryGetKvpTypeArgs
        // before the one-level peel fix.
        var source = """
            using System.Collections;
            using System.Collections.Generic;

            public class Node : IEnumerable<Node>
            {
                public IEnumerator<Node> GetEnumerator() => null!;
                IEnumerator IEnumerable.GetEnumerator() => null!;
            }

            public class Holder
            {
                [StringSyntax("Html")]
                public Node Values { get; set; } = null!;

                public void Go()
                {
                    foreach (var n in Values) { }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);
        await Assert.That(diagnostics.Any(_ => _.Id.StartsWith("AD0001"))).IsFalse();
    }

    [Test]
    public async Task LinqLambda_ExpressionTreePredicate_ComparesAgainstTaggedParameter()
    {
        // Attributes aren't legal on lambdas inside expression trees (CS8972), so
        // lambda-param inference is the only way this pattern can be checked.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Doc
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Bodies { get; set; } = null!;
            }

            public class Service
            {
                public bool Contains(IQueryable<Doc> docs, [StringSyntax("Html")] string needle) =>
                    docs.Any(d => d.Bodies.Any(b => b == needle));
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LinqLambda_ExpressionTreePredicate_MismatchedSyntaxFires()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Doc
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Bodies { get; set; } = null!;
            }

            public class Service
            {
                public bool Contains(IQueryable<Doc> docs, [StringSyntax("Regex")] string needle) =>
                    docs.Any(d => d.Bodies.Any(b => b == needle));
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA004");
    }

    [Test]
    public async Task LinqFirst_ReturnsElementSyntax()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LinqChain_WhereThenFirst_PreservesElementSyntax()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.Where(x => x.Length > 0).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LinqSelect_IdentityLambda_PreservesElementSyntax()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.Select(x => x).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LinqSelect_MethodGroupWithReturnSyntax_UsesMethodSyntax()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                [ReturnSyntax("Html")]
                private static string ToHtml(string v) => v;

                public void Copy() => Target = Values.Select(ToHtml).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
    }

    [Test]
    public async Task LinqSelect_DropsElementSyntax_WhenSelectorUntagged()
    {
        // `.Select(s => s.Length.ToString())` changes element type to an untagged
        // string; element tag should drop at the Select boundary.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public string Target { get; set; } = "";

                public void Copy() => Target = Values.Select(s => s.Length.ToString()).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ForEach_LoopVariableInheritsElementSyntax()
    {
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go()
                {
                    foreach (var s in Values)
                    {
                        ConsumeRegex(s);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task ForEach_NestedOverBodies_FlowsSyntax()
    {
        var source = """
            using System.Collections.Generic;

            public class Doc
            {
                [StringSyntax("Xml")]
                public IEnumerable<string> Bodies { get; set; } = null!;
            }

            public class Service
            {
                public bool Find(IEnumerable<Doc> docs, [StringSyntax("Html")] string needle)
                {
                    foreach (var doc in docs)
                    {
                        foreach (var body in doc.Bodies)
                        {
                            if (body == needle) return true;
                        }
                    }
                    return false;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA004");
    }

    [Test]
    public async Task UserDefinedExtension_ElementPreserving_PropagatesSyntax()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public static class Paged
            {
                public static IEnumerable<T> TakePage<T>(this IEnumerable<T> source, int page, int size) =>
                    source.Skip(page * size).Take(size);
            }

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.TakePage(0, 10).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task UserDefinedExtension_LambdaParamInheritsElementSyntax()
    {
        var source = """
            using System;
            using System.Collections.Generic;

            public static class ForEachExt
            {
                public static void Each<T>(this IEnumerable<T> source, Action<T> callback)
                {
                    foreach (var item in source) callback(item);
                }
            }

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => Values.Each(s => ConsumeRegex(s));
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_KeyStringValue_TagAppliesToKey()
    {
        // Dictionary<string, V> with a non-string value: the [StringSyntax] tag
        // is unambiguously a key-side tag. foreach binds kv to a KVP; kv.Key
        // picks up "Html" and mismatches against the Regex-tagged consumer.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<string, int> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go()
                {
                    foreach (var kv in Values)
                    {
                        ConsumeRegex(kv.Key);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LinqLambda_ArrayReceiver_InheritsElementSyntax()
    {
        var source = """
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public string[] Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => Values.Select(s => { ConsumeRegex(s); return s; }).ToList();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LinqSelect_ExpressionBodiedLambda_UsesTaggedInvocation()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Xml")]
                public string Target { get; set; }

                [ReturnSyntax("Html")]
                private static string Echo([StringSyntax("Html")] string v) => v;

                public void Copy() => Target = Values.Select(x => Echo(x)).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
        await Assert.That(diagnostics[0].GetMessage().Contains("Xml")).IsTrue();
    }

    [Test]
    public async Task CollectionTag_DoesNotLeakAsScalar_PassedToUntaggedCollectionParam()
    {
        // A [StringSyntax]-tagged collection passed into a user-owned untagged
        // IEnumerable parameter must not fire SSA003. The tag on a collection-
        // typed member is an element tag, not a scalar tag.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public void Accept(IEnumerable<string> list) { }

                public void Go() => Accept(Values);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ArrayIndexer_ElementAccess_InheritsElementSyntax()
    {
        var source = """
            public class Holder
            {
                [StringSyntax("Html")]
                public string[] Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => ConsumeRegex(Values[0]);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    [Arguments("Single")]
    [Arguments("SingleOrDefault")]
    [Arguments("Last")]
    [Arguments("LastOrDefault")]
    [Arguments("ElementAt")]
    [Arguments("FirstOrDefault")]
    public async Task LinqElementReturning_AllNamedMethods_SurfaceElementSyntax(string methodName)
    {
        var call = methodName == "ElementAt"
            ? $"{methodName}(0)"
            : $"{methodName}()";

        var source = $$"""
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.{{call}};
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    [Arguments("OrderBy(x => x)")]
    [Arguments("Take(5)")]
    [Arguments("Skip(2)")]
    [Arguments("Distinct()")]
    [Arguments("Reverse()")]
    [Arguments("ToList()")]
    [Arguments("ToArray()")]
    [Arguments("ToHashSet()")]
    [Arguments("AsEnumerable()")]
    [Arguments("Append(\"\")")]
    [Arguments("Prepend(\"\")")]
    public async Task LinqElementPreserving_ChainPropagatesElementSyntax(string call)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.{{call}}.First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task UserDefinedExtension_StaticFormCall_PropagatesSyntax()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public static class Paged
            {
                public static IEnumerable<T> TakePage<T>(this IEnumerable<T> source, int page, int size) =>
                    source.Skip(page * size).Take(size);
            }

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Paged.TakePage(Values, 0, 10).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task UnionSyntaxOnCollection_ElementInheritsAnyOption()
    {
        // A [UnionSyntax("Html","Xml")] collection carries both values on its
        // elements: AcceptHtml matches via Html; AcceptJson mismatches — fires
        // SSA001.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [UnionSyntax("Html", "Xml")]
                public IEnumerable<string> Values { get; set; } = null!;

                public void AcceptHtml([StringSyntax("Html")] string value) { }
                public void AcceptJson([StringSyntax("Json")] string value) { }

                public void Go()
                {
                    foreach (var s in Values)
                    {
                        AcceptHtml(s);
                        AcceptJson(s);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
        await Assert.That(diagnostics[0].GetMessage().Contains("Json")).IsTrue();
    }

    [Test]
    public async Task ForEach_OverArray_InheritsElementSyntax()
    {
        var source = """
            public class Holder
            {
                [StringSyntax("Html")]
                public string[] Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go()
                {
                    foreach (var s in Values)
                    {
                        ConsumeRegex(s);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task InheritedTag_CollectionOnInterface_FlowsIntoLambda()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public interface IBodies
            {
                [StringSyntax("Html")]
                IEnumerable<string> Bodies { get; }
            }

            public class Impl : IBodies
            {
                public IEnumerable<string> Bodies { get; set; } = null!;
            }

            public class Holder
            {
                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go(Impl impl) =>
                    impl.Bodies.Select(s => { ConsumeRegex(s); return s; }).ToList();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task InheritedTag_CollectionOnAbstractBase_ForeachOverDerived()
    {
        var source = """
            using System.Collections.Generic;

            public abstract class Base
            {
                [StringSyntax("Html")]
                public abstract IEnumerable<string> Bodies { get; }
            }

            public class Derived : Base
            {
                public override IEnumerable<string> Bodies => [];
            }

            public class Holder
            {
                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go(Derived derived)
                {
                    foreach (var s in derived.Bodies)
                    {
                        ConsumeRegex(s);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task InheritedTag_ReturnSyntaxOnInterfaceMethod_FlowsThroughImpl()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public interface ISource
            {
                [ReturnSyntax("Html")]
                IEnumerable<string> Load();
            }

            public class Impl : ISource
            {
                public IEnumerable<string> Load() => [];
            }

            public class Holder
            {
                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy(Impl impl) => Target = impl.Load().First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task InheritedTag_RecordPrimaryCtorParameterOnCollection()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public record Snapshot([StringSyntax("Html")] IEnumerable<string> Values);

            public class Holder
            {
                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy(Snapshot s) => Target = s.Values.First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task LinqSelect_ChangingElementType_DropsSyntax_NoChainLeak()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<string> Values { get; set; } = null!;

                public int Target { get; set; }

                public void Copy() => Target = Values.Select(s => s.Length).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Dictionary_KeyValueString_TagAppliesToValue()
    {
        // Dictionary<K, string> with a non-string key: the tag applies to the
        // Value position. Value-read (kv.Value) is tagged; Key-read is not.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<int, string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go()
                {
                    foreach (var kv in Values)
                    {
                        ConsumeRegex(kv.Value);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_BothStringKeyValue_DefaultsToValue()
    {
        // Dictionary<string, string>: the rule defaults to Value. kv.Value
        // inherits "Html" and mismatches the Regex-tagged consumer. kv.Key
        // stays untagged, so no second diagnostic from a spurious key-read.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<string, string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void ConsumeKey(string k) { }

                public void Go()
                {
                    foreach (var kv in Values)
                    {
                        ConsumeRegex(kv.Value);
                        ConsumeKey(kv.Key);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_IndexerRead_FlowsValueTag()
    {
        // dict[k] resolves to the Value position, so the returned V flows the
        // Html tag into the Regex-tagged consumer.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<int, string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => ConsumeRegex(Values[0]);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_ValuesFirst_FlowsValueTag()
    {
        // dict.Values is a single-T collection projection of the Value
        // position; its .First() result should carry the Html tag.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<int, string> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.Values.First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_KeysFirst_FlowsKeyTag()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<string, int> Values { get; set; } = null!;

                [StringSyntax("Regex")]
                public string Target { get; set; }

                public void Copy() => Target = Values.Keys.First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_FirstThenValue_FlowsValueTag()
    {
        // dict.First() returns KVP; the .Value property on that KVP result
        // should surface the Value-position tag of the source dict.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<int, string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => ConsumeRegex(Values.First().Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_NonStringPositions_Silent()
    {
        // Dictionary<int, int>: neither position is string, so no KVP
        // position can hold a StringSyntax value. The attribute is silently
        // ignored — no diagnostics on reads, and no spurious warnings about
        // the unused attribute.
        var source = """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<int, int> Values { get; set; } = null!;

                public int Target { get; set; }

                public void Go() => Target = Values[0];
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task IGrouping_StringKey_FlowsThroughDotKey()
    {
        // IGrouping<string, T>: the Key position is string. `grouping.Key`
        // inherits "Html" and mismatches the Regex-tagged consumer.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<IGrouping<string, int>> Groups { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go()
                {
                    foreach (var g in Groups)
                    {
                        ConsumeRegex(g.Key);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task IEnumerableOfKvp_ValueStringFlows()
    {
        // Broad recognition: IEnumerable<KeyValuePair<K,string>> is also a
        // KV stream. A query result shaped like this flows the Value tag.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public IEnumerable<KeyValuePair<int, string>> Entries { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go()
                {
                    foreach (var kv in Entries)
                    {
                        ConsumeRegex(kv.Value);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Dictionary_WhereChain_PreservesValueTag()
    {
        // Element-preserving LINQ on a KV stream keeps the binding alive —
        // .Where(kv => kv.Value.Length > 0).First().Value should still carry
        // the Value-position tag.
        var source = """
            using System.Collections.Generic;
            using System.Linq;

            public class Holder
            {
                [StringSyntax("Html")]
                public Dictionary<int, string> Values { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Go() => ConsumeRegex(Values.Where(kv => kv.Value.Length > 0).First().Value);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task AnonymousType_PropertyInitializer_FromTaggedSource_NoDiagnostic()
    {
        // `.Select(_ => new { _.Tagged })` projects a tagged source into an
        // anonymous-type member. Anon-type properties can't host StringSyntax,
        // so SSA003 would be unfixable — suppress it.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public object Project() => Rows.Select(_ => new { _.Data }).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnonymousType_PropertyRead_NoDiagnostic()
    {
        // Reading a property on an anonymous type provides no usable StringSyntax
        // metadata (anon props can't host the attribute). Treat as Unknown so
        // SSA002/SSA003 don't fire when the anon-projected value is passed into
        // a tagged target.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public void Consume([StringSyntax("Json")] string value) { }

                public void Use()
                {
                    var row = Rows.Select(_ => new { _.Data }).First();
                    Consume(row.Data);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task LocalFromAwaitedAsyncLinqSelect_PropagatesProjectionTag()
    {
        // `var x = await source.Select(_ => _.Tagged).SingleAsync();` must carry
        // the projection's tag into `x`. Stand in for EF Core's
        // EntityFrameworkQueryableExtensions with a local shim that returns Task<T>.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;

            public static class AsyncLinq
            {
                public static Task<T> SingleAsync<T>(this IQueryable<T> source) => Task.FromResult(default(T)!);
            }

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IQueryable<Row> Rows { get; set; } = null!;

                public void Consume([StringSyntax("Json")] string value) { }

                public async Task Use()
                {
                    var data = await Rows.Select(_ => _.Data).SingleAsync();
                    Consume(data);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnonymousType_PropertyRead_PropagatesTaggedSourceWithoutComment()
    {
        // When the projected expression is itself tagged, reading the anon
        // member carries that tag forward — no `//language=` comment needed.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Use()
                {
                    var row = Rows.Select(_ => new { _.Data }).First();
                    ConsumeRegex(row.Data);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Coalesce_PropagatesLhsTag()
    {
        // `x ?? y` carries x's tag — RHS is conventionally an untagged
        // fallback like "", so the LHS is the value-bearing side for
        // syntax-tag purposes.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string? Data { get; set; }
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Use() => ConsumeRegex(Row.Data ?? "");
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task AnonymousType_PropertyRead_PropagatesTaggedSourceThroughForeach()
    {
        // Anon-typed elements iterated via `foreach` carry their projected
        // member tags forward — the loop variable resolves back to the
        // originating `new { … }` through the foreach collection.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Use()
                {
                    var rows = Rows.Select(_ => new { _.Data }).ToList();
                    foreach (var row in rows)
                    {
                        ConsumeRegex(row.Data);
                    }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task AnonymousType_PropertyRead_PropagatesTaggedSourceThroughSelectLambda()
    {
        // Same projection consumed by a Select lambda rather than a foreach. The
        // anon-member trace has to cross the lambda parameter — `row` stands for
        // one element of `rows` — before it can reach the originating `new { … }`.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Use()
                {
                    var rows = Rows.Select(_ => new { _.Data }).ToList();
                    rows.Select(row =>
                        {
                            ConsumeRegex(row.Data);
                            return row;
                        })
                        .ToList();
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task AnonymousType_MemberLanguageComment_MatchesSource_NoDiagnostic()
    {
        // Author annotates the anon-member initializer with `//language=Json` —
        // the tagged source matches, so no diagnostic.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public object Project() => Rows.Select(_ => new
                {
                    //language=Json
                    _.Data
                }).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task AnonymousType_MemberLanguageComment_MismatchedSource_FiresSSA001()
    {
        // Author writes `//language=Regex` but source is [StringSyntax("Json")] —
        // mismatch should surface SSA001.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public object Project() => Rows.Select(_ => new
                {
                    //language=Regex
                    _.Data
                }).First();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task AnonymousType_MemberLanguageComment_PropagatesToRead()
    {
        // Reading `upload.Data` should surface the anon-member's `//language=Json`
        // when the anon flows through a local + element-returning LINQ chain.
        var source =
            """
            using System.Collections.Generic;
            using System.Linq;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IEnumerable<Row> Rows { get; set; } = null!;

                public void ConsumeRegex([StringSyntax("Regex")] string value) { }

                public void Use()
                {
                    var upload = Rows.Select(_ => new
                    {
                        //language=Json
                        _.Data
                    }).First();
                    ConsumeRegex(upload.Data);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task MissingReturnAnnotation_ExpressionBodyTaggedProperty_FiresSSA009()
    {
        // The body returns a value that resolves to a Present tag, but the method
        // signature has no return annotation — SSA009 fires on the method identifier.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                public string Get() => Row.Data;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA009");
        await Assert.That(diagnostics[0].GetMessage().Contains("Json")).IsTrue();
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Json");
    }

    [Test]
    public async Task MissingReturnAnnotation_AsyncLinqProjection_FiresSSA009()
    {
        // The MinistersManager shape: `data.X.Where(...).Select(_ => _.Tagged).SingleAsync()`
        // returns a tag-bearing string but the enclosing method's signature is bare
        // `Task<string>` — SSA009 surfaces the laundering at the API boundary.
        var source =
            """
            using System.Linq;
            using System.Threading.Tasks;

            public static class AsyncLinq
            {
                public static Task<T> SingleAsync<T>(this IQueryable<T> source) => Task.FromResult(default(T)!);
            }

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public IQueryable<Row> Rows { get; set; } = null!;

                public Task<string> Get() =>
                    Rows.Select(_ => _.Data).SingleAsync();
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA009");
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Json");
    }

    [Test]
    public async Task MissingReturnAnnotation_ReturnSyntaxPresent_NoFire()
    {
        // Method already carries `[ReturnSyntax("Json")]` — no SSA009.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                [ReturnSyntax("Json")]
                public string Get() => Row.Data;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task MissingReturnAnnotation_ReturnAttributeTargetPresent_NoFire()
    {
        // `[return: StringSyntax("Json")]` is recognized via `GetReturnTypeAttributes`
        // and suppresses SSA009. The widened attribute usage is created via the
        // canonical Syntax attribute, which the generator emits with broad targets.
        var source =
            """
            using System;
            using System.Diagnostics.CodeAnalysis;

            [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.ReturnValue)]
            public sealed class MarkdownAttribute : Attribute { }

            public class Row
            {
                [Markdown]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                [return: Markdown]
                public string Get() => Row.Data;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task MissingReturnAnnotation_UntaggedLiteral_NoFire()
    {
        // String literals resolve to Unknown — no tagged returns, so SSA009 doesn't fire.
        var source =
            """
            public class Holder
            {
                public string Get() => "hello";
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task MissingReturnAnnotation_MixedTaggedAndKnownUntagged_NoFire()
    {
        // One branch returns a Present-tagged property; the other returns a
        // resolvable-but-untagged property (NotPresent). The body contradicts a
        // uniform tag, so SSA009 stays quiet — within-body mismatch is SSA001/2/3's
        // job to flag.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Tagged { get; set; } = null!;
                public string Untagged { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;
                public bool Flag { get; set; }

                public string Get()
                {
                    if (Flag) return Row.Tagged;
                    return Row.Untagged;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.All(_ => _.Id != "SSA009")).IsTrue();
    }

    [Test]
    public async Task MissingReturnAnnotation_DisagreeingTags_NoFire()
    {
        // Two tagged returns with different values — no single tag would correctly
        // annotate the method's return, so SSA009 stays quiet.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string A { get; set; } = null!;

                [StringSyntax("Regex")]
                public string B { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;
                public bool Flag { get; set; }

                public string Get()
                {
                    if (Flag) return Row.A;
                    return Row.B;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.All(_ => _.Id != "SSA009")).IsTrue();
    }

    [Test]
    public async Task MissingReturnAnnotation_LambdaReturningTagged_NoFire()
    {
        // SSA009 only targets ordinary methods and local functions — a lambda
        // returning a tagged value is a value, not a declared API, and shouldn't
        // surface the diagnostic.
        var source =
            """
            using System;

            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                public Func<string> Maker() => () => Row.Data;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.All(_ => _.Id != "SSA009")).IsTrue();
    }

    [Test]
    public async Task MissingReturnAnnotation_LocalFunctionReturningTagged_Fires()
    {
        // Local functions ARE in scope — their signature can carry [ReturnSyntax].
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                public string Use()
                {
                    string Inner() => Row.Data;
                    return Inner();
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Any(_ => _.Id == "SSA009")).IsTrue();
    }

    [Test]
    public async Task MissingReturnAnnotation_ExpressionBodiedPropertyGetter_Fires()
    {
        // Property getter laundering case: `=> Reason` returns a Present-tagged
        // value but the property declaration has no [StringSyntax] of its own.
        var source =
            """
            public class Row
            {
                [StringSyntax("Html")]
                public string Reason { get; set; } = null!;

                public string ReasonDisplay => Reason;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA009");
        await Assert.That(diagnostics[0].GetMessage().Contains("property 'Row.ReasonDisplay'")).IsTrue();
        await Assert.That(diagnostics[0].GetMessage().Contains("Html")).IsTrue();
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Html");
    }

    [Test]
    public async Task MissingReturnAnnotation_GetAccessorBody_Fires()
    {
        // Same shape as the expression-bodied case but using a full `get { return X; }`
        // accessor with a sibling setter — only the getter should drive SSA009.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;
                string backing = "";

                public string Display
                {
                    get { return Row.Data; }
                    set { backing = value; }
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA009");
        await Assert.That(diagnostics[0].Properties["StringSyntaxValue"]).IsEqualTo("Json");
    }

    [Test]
    public async Task MissingReturnAnnotation_PropertyAlreadyTagged_NoFire()
    {
        // The property carries [StringSyntax("Json")] itself — the tag is not being
        // dropped at the boundary, so SSA009 stays quiet.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                [StringSyntax("Json")]
                public string Display => Row.Data;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.All(_ => _.Id != "SSA009")).IsTrue();
    }

    [Test]
    public async Task MissingReturnAnnotation_AutoProperty_NoFire()
    {
        // Auto-properties have no body returns at all — nothing to launder, no fire.
        var source =
            """
            public class Holder
            {
                public string Display { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.All(_ => _.Id != "SSA009")).IsTrue();
    }

    [Test]
    public async Task MissingReturnAnnotation_Indexer_NoFire()
    {
        // Indexers don't have a plain identifier and `[StringSyntax]` on the indexer
        // declaration is awkward to anchor — explicitly out of scope.
        var source =
            """
            public class Row
            {
                [StringSyntax("Json")]
                public string Data { get; set; } = null!;
            }

            public class Holder
            {
                public Row Row { get; set; } = null!;

                public string this[int i] => Row.Data;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.All(_ => _.Id != "SSA009")).IsTrue();
    }

    const string equalityHolders =
        """
        public class Tagged
        {
            [StringSyntax("Regex")]
            public string Pattern { get; set; } = "";

            [UnionSyntax("Json", "Text")]
            public string Body { get; set; } = "";

            public string Plain { get; set; } = "";

            public static bool AgainstObjectParameter(object other) => false;
        }
        """;

    [Test]
    public async Task Equality_UnannotatedLocal_Reports()
    {
        // Pinning what SSA005 actually does, against a doc page that claimed an
        // unannotated local was Unknown and stayed silent. A local *can* host a
        // `//language=` comment, so it is NotPresent — which is what gives the diagnostic
        // somewhere to attach its fix. The docs were describing the wrong design.
        var source =
            $$"""
            {{equalityHolders}}

            public class Consumer
            {
                public bool Run(Tagged tagged)
                {
                    var input = System.Console.ReadLine();
                    return tagged.Pattern == input;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA005"]);
    }

    [Test]
    public async Task Equality_ObjectLocal_IsSuppressedLikeAnObjectParameter()
    {
        // An `object` parameter was already exempt as a generic value slot; an `object`
        // local was not, purely because GetTargetType did not handle locals. Same slot,
        // same reasoning — a string compared as an object is not carrying a syntax.
        var source =
            $$"""
            {{equalityHolders}}

            public class Consumer
            {
                public bool Run(Tagged tagged)
                {
                    object local = tagged.Plain;
                    return (object)tagged.Pattern == local;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task Equality_UnionIncludingText_IsSuppressedLikeTheFlowRules()
    {
        // SSA002 exempts a union that accepts "Text" — an untagged value *is* plain text,
        // so demanding an annotation adds noise rather than correctness. SSA005 asked for
        // it anyway, so the same pair of declarations was fine as an argument and a
        // diagnostic as a comparison.
        var source =
            $$"""
            {{equalityHolders}}

            public class Consumer
            {
                public bool Run(Tagged tagged) => tagged.Body == tagged.Plain;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task Equality_UnionWithoutText_StillReports()
    {
        // The exemption is keyed on "Text" being one of the options, not on the side being
        // a union at all.
        var source =
            """
            public class Tagged
            {
                [UnionSyntax("Json", "Xml")]
                public string Body { get; set; } = "";

                public string Plain { get; set; } = "";
            }

            public class Consumer
            {
                public bool Run(Tagged tagged) => tagged.Body == tagged.Plain;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA005"]);
    }

    // `[StringSyntax("Regex", RegexOptions.IgnorePatternWhitespace)]` carries more than the
    // syntax value, and neither a shortcut attribute nor a name convention can express the
    // rest. Both rules read only the first constructor argument, so both called it
    // redundant — and both fixes silently dropped the options.
    const string regexOptionsParameter =
        """
        using System.Text.RegularExpressions;

        public class Holder
        {
            public void Use([StringSyntax("Regex", RegexOptions.IgnorePatternWhitespace)] string regex) { }
        }
        """;

    const string bareRegexParameter =
        """
        using System.Text.RegularExpressions;

        class Holder
        {
            public void Use([StringSyntax("Regex")] string regex) { }
        }
        """;

    [Test]
    public async Task RedundantShortcut_WithExtraAttributeArguments_IsNotReported()
    {
        var diagnostics = await GetDiagnostics(regexOptionsParameter, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task RedundantShortcut_WithoutExtraArguments_IsStillReported()
    {
        var diagnostics = await GetDiagnostics(bareRegexParameter, emitShortcutAttributes: true);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA007"]);
    }

    [Test]
    public async Task RedundantByConvention_WithExtraAttributeArguments_IsNotReported()
    {
        var diagnostics = await GetDiagnostics(
            regexOptionsParameter,
            editorConfig: "stringsyntax.name_conventions = enabled");

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task RedundantByConvention_WithoutExtraArguments_IsStillReported()
    {
        var diagnostics = await GetDiagnostics(
            bareRegexParameter,
            editorConfig: "stringsyntax.name_conventions = enabled");

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008"]);
    }

    // Nothing covered a declaration's initializer: the flow rules see arguments,
    // assignments and member initializers, and `var x = expr;` is none of those. So a
    // `//language=` comment was never checked against what the local was initialised with,
    // while the same code split into a declaration and a separate assignment reported.
    [Test]
    [Arguments("// language=xml\n        var value = tags.Json;", "SSA001")]
    [Arguments("// language=xml\n        var value = tags.Plain;", "SSA002")]
    public async Task LanguageCommentIsCheckedAgainstTheInitializer(string declaration, string expected)
    {
        var source =
            $$"""
            public class Tags
            {
                [StringSyntax("Json")]
                public string Json { get; set; } = "";

                public string Plain { get; set; } = "";
            }

            public class Consumer
            {
                public void Run(Tags tags)
                {
                    {{declaration}}
                    System.Console.WriteLine(value);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo([expected]);
    }

    [Test]
    public async Task UncommentedLocal_InitializerStillSuppliesTheTag()
    {
        // Without a comment the initializer *supplies* the local's tag rather than being
        // checked against it, so there is nothing to disagree with and this stays silent.
        var source =
            """
            public class Tags
            {
                [StringSyntax("Json")]
                public string Json { get; set; } = "";
            }

            public class Consumer
            {
                public void Run(Tags tags)
                {
                    var value = tags.Json;
                    System.Console.WriteLine(value);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    const string reassignHolders =
        """
        public class Tags
        {
            [StringSyntax("Json")]
            public string Json { get; set; } = "";

            [StringSyntax("Xml")]
            public string Xml { get; set; } = "";

            public static void TakeXml([StringSyntax("Xml")] string value) { }
        }
        """;

    [Test]
    public async Task ReassignedLocal_DoesNotInheritItsInitializerTag()
    {
        // A local assigned again no longer holds what its initializer held, but the tag
        // was inferred from the initializer regardless — producing a pair no single edit
        // could satisfy: SSA003 asking for `current` to be tagged xml, and SSA001
        // insisting it was Json.
        var source =
            $$"""
            {{reassignHolders}}

            public class Consumer
            {
                public void Run(Tags tags)
                {
                    var current = tags.Json;
                    current = tags.Xml;
                    Tags.TakeXml(current);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        // Both remaining diagnostics now ask for the same thing — tag `current` as xml —
        // so acting on either resolves the other.
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002", "SSA003"]);
    }

    [Test]
    public async Task LocalAssignedOnlyOnce_StillInheritsItsInitializerTag()
    {
        // The inference itself is the feature — only reassignment disables it.
        var source =
            $$"""
            {{reassignHolders}}

            public class Consumer
            {
                public void Run(Tags tags)
                {
                    var current = tags.Json;
                    Tags.TakeXml(current);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001"]);
    }

    [Test]
    public async Task ReassignedLocal_DoesNotUntagAnotherLocalInTheSameBlock()
    {
        // A block's assignments are indexed once and answer for every local declared in
        // it, so the answer for one local must not carry over to its neighbour.
        var source =
            $$"""
            {{reassignHolders}}

            public class Consumer
            {
                public void Run(Tags tags)
                {
                    var kept = tags.Json;
                    var changed = tags.Json;
                    changed = tags.Xml;
                    Tags.TakeXml(kept);
                    Tags.TakeXml(changed);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        // SSA001: `kept` still carries Json. SSA002 and SSA003: `changed` lost its
        // inferred tag, as in ReassignedLocal_DoesNotInheritItsInitializerTag.
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001", "SSA002", "SSA003"]);
    }

    [Test]
    public async Task AssignmentToAShadowingLocal_DoesNotUntagTheOuterLocal()
    {
        // The index groups assignments by name, and a lambda's local may shadow the
        // outer one. Only the symbol says which local an assignment rebinds.
        var source =
            $$"""
            {{reassignHolders}}

            public class Consumer
            {
                public void Run(Tags tags)
                {
                    var current = tags.Json;
                    System.Action reset = () =>
                    {
                        var current = tags.Xml;
                        current = tags.Json;
                    };
                    Tags.TakeXml(current);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        // SSA001: the outer `current` still carries Json. SSA003 is the inner assignment,
        // Json flowing into the lambda's untagged `current`.
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001", "SSA003"]);
    }

    // `//language=` was read from any ancestor local declaration, scanning every comment
    // inside it including nested lambda bodies, and matching `language=` anywhere in the
    // text. Three separate ways for a comment to attach to a declaration it has nothing
    // to do with.
    const string commentHolders =
        """
        using System;
        using System.Collections.Generic;

        public class Holder
        {
            public static void TakeJson([StringSyntax("Json")] string value) { }
            public static void Run(string query) { }
            public static string Compute(Func<string> factory) => factory();
            public static string Greeting() => "hi";
        }
        """;

    [Test]
    public async Task LanguageComment_InsideNestedLambda_DoesNotTagTheOuterLocal()
    {
        var source =
            $$"""
            {{commentHolders}}

            public class Consumer
            {
                public void Go()
                {
                    var result = Holder.Compute(() =>
                    {
                        // language=sql
                        var query = "select 1";
                        Holder.Run(query);
                        return "{}";
                    });
                    Holder.TakeJson(result);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        // SSA002, not SSA001: `result` carries no tag of its own, which is a fixable
        // "annotate this local", not a claim that it holds SQL.
        //
        // The SSA003 is the other half of the same fix and the reason this shape is worth
        // keeping: the comment now binds to `query`, the local it was actually written
        // above, so passing it to an untagged `Run(string)` asks for that parameter to be
        // tagged sql. Previously the comment was consumed by the outer declaration and the
        // inner local had no tag at all.
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002", "SSA003"]);
    }

    [Test]
    public async Task LanguageMentionedInProse_DoesNotTagTheLocal()
    {
        var source =
            $$"""
            {{commentHolders}}

            public class Consumer
            {
                public void Go()
                {
                    // Falls back to language=en when the header is missing
                    var greeting = Holder.Greeting();
                    Holder.TakeJson(greeting);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002"]);
    }

    [Test]
    public async Task ForeachVariableInsideLocalInitializer_IsUnknown()
    {
        // A foreach variable has no declaration statement of its own, so nothing can host
        // a comment for it. Nested inside another local's initializer it inherited that
        // local's statement, and the fix offered to tag `action`.
        var source =
            $$"""
            {{commentHolders}}

            public class Consumer
            {
                public void Go(string[] items)
                {
                    var action = new Action(() =>
                    {
                        foreach (var item in items)
                        {
                            Holder.TakeJson(item);
                        }
                    });
                    action();
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task OutVarInsideLocalInitializer_IsUnknown()
    {
        // The `if (map.TryGetValue(...))` form was already silent; only the shape where an
        // enclosing local declaration existed reported, which is the tell.
        var source =
            $$"""
            {{commentHolders}}

            public class Consumer
            {
                public void Go(Dictionary<string, string> map)
                {
                    var found = map.TryGetValue("k", out var entry);
                    Holder.TakeJson(entry);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task InlineLanguageComment_StillTagsItsOwnLocal()
    {
        // Guard for the trivia-scoping change: the inline form lives on the `=` token's
        // trailing trivia, so it is found by scanning the statement rather than the
        // initializer, and that scan is what got narrowed.
        var source =
            $$"""
            {{commentHolders}}

            public class Consumer
            {
                public void Go()
                {
                    var payload = /*language=xml*/ "<p/>";
                    Holder.TakeJson(payload);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001"]);
    }

    // The lambda a parameter *reference* sits in is not necessarily the lambda that
    // declared it. Resolving `j` against the nearest enclosing lambda bound it to the
    // inner `XmlDocs.Any(...)` receiver, so a correct comparison reported SSA001 claiming
    // the Json parameter was Xml.
    const string nestedLambdaHolders =
        """
        using System.Collections.Generic;
        using System.Linq;

        public class Docs
        {
            [StringSyntax("Json")]
            public IEnumerable<string> JsonDocs { get; set; }

            [StringSyntax("Xml")]
            public IEnumerable<string> XmlDocs { get; set; }

            public static bool Matches(
                [StringSyntax("Json")] string json,
                [StringSyntax("Xml")] string xml) => true;
        }
        """;

    [Test]
    public async Task NestedLambda_BindsEachParameterToItsOwnCollection()
    {
        var source =
            $$"""
            {{nestedLambdaHolders}}

            public class Consumer
            {
                public IEnumerable<string> Run(Docs docs) =>
                    docs.JsonDocs.Where(j => docs.XmlDocs.Any(x => Docs.Matches(j, x)));
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task NestedLambda_StillReportsAGenuineMismatch()
    {
        // Same shape with the arguments swapped: `j` is Json and must not satisfy the Xml
        // parameter. Binding each parameter correctly has to keep this firing, or the fix
        // would just be suppression.
        var source =
            $$"""
            {{nestedLambdaHolders}}

            public class Consumer
            {
                public IEnumerable<string> Run(Docs docs) =>
                    docs.JsonDocs.Where(j => docs.XmlDocs.Any(x => Docs.Matches(x, j)));
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001", "SSA001"]);
    }

    // A member declared as `T` has nowhere to put an annotation that means anything:
    // [StringSyntax] on `Box<T>.Value` claims every Box<T> holds that syntax, not the
    // Box<string> at this call site — and the codefix wrote exactly that. The bare-`T`
    // return case was already Unknown; these are the shapes that slipped through.
    const string genericHolders =
        """
        using System.Threading.Tasks;

        public class Box<T>
        {
            public T Value { get; set; }
            public T Field;
            public string Name { get; set; } = "";
        }

        public class Loader
        {
            public static Task<T> LoadAsync<T>() => Task.FromResult(default(T));
            public static T Load<T>() => default(T);
        }

        public class Holder
        {
            public static void TakeJson([StringSyntax("Json")] string value) { }
        }
        """;

    [Test]
    [Arguments("public void Run(Box<string> box) => Holder.TakeJson(box.Value);")]
    [Arguments("public void Run(Box<string> box) => Holder.TakeJson(box.Field);")]
    [Arguments("public async Task Run() => Holder.TakeJson(await Loader.LoadAsync<string>());")]
    [Arguments("public void Run<T>(T value) => Holder.TakeJson(value as string);")]
    [Arguments("public void Run() => Holder.TakeJson(Loader.Load<string>());")]
    public async Task GenericallyTypedSource_IsNotReported(string usage)
    {
        var source =
            $$"""
            {{genericHolders}}

            public class Consumer
            {
                {{usage}}
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task GenericAssignmentTarget_IsNotReported()
    {
        // AnalyzeSimpleAssignment resolves its target through GetSymbol too, so the same
        // rule applies in the other direction: SSA003 asking for `Box<T>.Value` to be
        // tagged would annotate every substitution.
        var source =
            $$"""
            {{genericHolders}}

            public class Consumer
            {
                [StringSyntax("Json")]
                public string Payload { get; set; } = "";

                public void Run(Box<string> box) => box.Value = Payload;
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task NonGenericMemberOnGenericType_IsStillReported()
    {
        // The guard keys on the *declared* type, not on the containing type being generic:
        // `Box<T>.Name` is a plain string and can carry an annotation, so suppressing it
        // would trade one bug for a silent one.
        var source =
            $$"""
            {{genericHolders}}

            public class Consumer
            {
                public void Run(Box<string> box) => Holder.TakeJson(box.Name);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002"]);
    }

    // Assigning to `[StringSyntax("Json")] string Payload` means the value being assigned
    // is Json — so a setter's implicit `value` carries the property's syntax. Read as a
    // bare parameter it has no attributes, which made the most ordinary shape there is
    // (annotated property over an annotated backing field) report SSA002 against itself.
    [Test]
    public async Task PropertySetterValue_InheritsThePropertyAnnotation()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax("Json")]
                string payload = "";

                [StringSyntax("Json")]
                public string Payload
                {
                    get => payload;
                    set => payload = value;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task PropertySetterValue_AnnotatedPropertyOverBareField_TagsTheField()
    {
        // Consequence of resolving `value` to the property, and deliberate: the field does
        // hold a Json string, so SSA003 asking for it to say so is the same advice this
        // rule gives anywhere else. Previously both sides read as NotPresent and nothing
        // fired, so this is new output for an existing shape.
        var source =
            """
            public class Holder
            {
                string payload = "";

                [StringSyntax("Json")]
                public string Payload
                {
                    get => payload;
                    set => payload = value;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA003"]);
    }

    [Test]
    public async Task InitAccessorValue_InheritsThePropertyAnnotation()
    {
        var source =
            """
            public class Holder
            {
                [StringSyntax("Json")]
                string payload = "";

                [StringSyntax("Json")]
                public string Payload
                {
                    get => payload;
                    init => payload = value;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    [Test]
    public async Task IndexerSetterValue_DoesNotBindTheIndexParameter()
    {
        // An indexer's set accessor has the index parameters *and* `value`. Only the last
        // one is the assigned value; binding `index` to the indexer would be wrong.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Json")]
                string payload = "";

                [StringSyntax("Json")]
                public string this[int index]
                {
                    get => payload;
                    set => payload = value;
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEmpty();
    }

    // A collection property's annotation is an element tag, so iterating the setter's
    // `value` has to bind the loop variable to it. The element-flow path resolved `value`
    // as a bare parameter, so the tag was lost and the mismatch below went unreported.
    [Test]
    public async Task CollectionPropertySetterValue_ForeachBindsElementTags()
    {
        var source =
            """
            using System.Collections.Generic;

            public class Holder
            {
                [StringSyntax("Json")]
                List<string> docs = [];

                [StringSyntax("Json")]
                public List<string> Docs
                {
                    get => docs;
                    set
                    {
                        foreach (var doc in value)
                        {
                            TakeXml(doc);
                        }

                        docs = value;
                    }
                }

                static void TakeXml([StringSyntax("Xml")] string xml) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001"]);
    }

    // `params string[]` accepts a null array, so `[UnionSyntax(null)]` is legal C# and
    // legal metadata. ExtractUnionOptions read `Values.Length` off the constant, and for a
    // null array `Values` is a default ImmutableArray — so this threw, surfaced as AD0001,
    // and left every flow involving the symbol unanalyzed.
    [Test]
    public async Task NullUnionSyntaxArgument_IsAnalyzed()
    {
        var source =
            """
            public class Holder
            {
                [UnionSyntax(null)]
                public string Payload { get; set; } = "";

                public static void Take([StringSyntax("Json")] string value) { }

                public void Run() => Take(Payload);
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id).Where(_ => _ == "AD0001")).IsEmpty();
    }

    [Test]
    public async Task NullReturnSyntaxArgument_IsAnalyzed()
    {
        var source =
            """
            public class Holder
            {
                [ReturnSyntax(null)]
                public static string Build() => "{}";

                public static void Take([StringSyntax("Json")] string value) { }

                public void Run() => Take(Build());
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id).Where(_ => _ == "AD0001")).IsEmpty();
    }

    // None of these three compile, but an analyzer sees them constantly: they are what a
    // half-typed rename looks like, and IDEs re-run analyzers on every keystroke. Before
    // the cycle guard in TryResolveLocalInitializer each one recursed until the stack ran
    // out, and a stack overflow cannot be caught — it takes the IDE or build process with
    // it, which is why these were verified in a separate process first.
    //
    // The assertion that matters is that the call returns at all. The reported id is
    // incidental: the initializer yields no usable tag, so the local stays NotPresent and
    // flows into the annotated parameter as an ordinary SSA002.
    [Test]
    public async Task SelfReferentialLocal_Terminates()
    {
        var source =
            """
            public class Holder
            {
                public static void Take([StringSyntax("Json")] string value) { }

                public void Run()
                {
                    string s = s;
                    Take(s);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002"]);
    }

    [Test]
    public async Task SelfReferentialLocalThroughCoalesce_Terminates()
    {
        var source =
            """
            public class Holder
            {
                public static void Take([StringSyntax("Json")] string value) { }

                public void Run()
                {
                    string s = s ?? "";
                    Take(s);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002"]);
    }

    [Test]
    public async Task MutuallyReferentialLocals_Terminate()
    {
        // The cycle spans two locals, so a self-reference check would not catch it —
        // the guard tracks every local already being resolved on the way down.
        var source =
            """
            public class Holder
            {
                public static void Take([StringSyntax("Json")] string value) { }

                public void Run()
                {
                    string a = b;
                    string b = a;
                    Take(a);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source);

        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA002"]);
    }

    static Task<ImmutableArray<Diagnostic>> GetDiagnostics(
        string source,
        string? editorConfig = null,
        bool perTreeOnly = false,
        bool emitShortcutAttributes = false)
    {
        // Run the package's own source generator so test compilations see what real
        // consumers do: the `global using System.Diagnostics.CodeAnalysis;`, the
        // `Syntax` constants class, and the `UnionSyntaxAttribute` type. Tests don't
        // have to declare any of these themselves.
        var syntaxTree = CSharpSyntaxTree.ParseText(source);

        var baseCompilation = CSharpCompilation.Create(
            "Tests",
            [syntaxTree],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));

        var driver = emitShortcutAttributes
            ? CSharpGeneratorDriver.Create(
                generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
                additionalTexts: [],
                parseOptions: null,
                optionsProvider: new OptOutOptionsProvider(
                    emitShortcutAttributesValue: "true"))
            : CSharpGeneratorDriver.Create(new SyntaxConstantsGenerator());
        driver.RunGeneratorsAndUpdateCompilation(baseCompilation, out var compilation, out _);

        var analyzer = new MismatchAnalyzer();
        AnalyzerOptions? analyzerOptions = null;
        if (editorConfig is not null)
        {
            var parsed = ParseEditorConfig(editorConfig);
            AnalyzerConfigOptionsProvider provider = perTreeOnly
                ? new PerTreeConfigOptionsProvider(parsed)
                : new TestConfigOptionsProvider(parsed);
            analyzerOptions = new(additionalFiles: [], optionsProvider: provider);
        }

        return compilation
            .WithAnalyzers([analyzer], analyzerOptions)
            .GetAnalyzerDiagnosticsAsync();
    }

    static Task<ImmutableArray<Diagnostic>> GetCrossAssemblyDiagnostics(
        string messagesSource,
        string consumerSource,
        bool runGeneratorOnLibrary = true)
    {
        var messagesBase = CSharpCompilation.Create(
            "Messages",
            [CSharpSyntaxTree.ParseText(messagesSource)],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));

        // Off for a library that supplies its own StringSyntaxAttribute: the generated
        // `Syntax` class reads its constants off whichever StringSyntaxAttribute binds,
        // and a hand-rolled polyfill declaring only the constructor doesn't have them.
        // A library like that doesn't use this package at all, so not running the
        // generator over it is the accurate setup as well as the working one.
        Compilation messagesCompilation = messagesBase;
        if (runGeneratorOnLibrary)
        {
            CSharpGeneratorDriver
                .Create(new SyntaxConstantsGenerator())
                .RunGeneratorsAndUpdateCompilation(messagesBase, out messagesCompilation, out _);
        }

        using var messagesStream = new MemoryStream();
        var emit = messagesCompilation.Emit(messagesStream);
        if (!emit.Success)
        {
            var errors = string.Join('\n', emit.Diagnostics.Where(_ => _.Severity == DiagnosticSeverity.Error));
            throw new($"Messages compilation failed:\n{errors}");
        }

        messagesStream.Position = 0;
        var messagesReference = MetadataReference.CreateFromStream(messagesStream);

        var consumerBase = CSharpCompilation.Create(
            "Consumer",
            [CSharpSyntaxTree.ParseText(consumerSource)],
            [..TrustedPlatformReferences.All, messagesReference],
            new(OutputKind.DynamicallyLinkedLibrary));
        CSharpGeneratorDriver
            .Create(new SyntaxConstantsGenerator())
            .RunGeneratorsAndUpdateCompilation(consumerBase, out var consumerCompilation, out _);

        return consumerCompilation
            .WithAnalyzers([new MismatchAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();
    }

    static Dictionary<string, string> ParseEditorConfig(string content)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in content.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq < 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (key.Length > 0)
            {
                result[key] = value;
            }
        }

        return result;
    }
}
