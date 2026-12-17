public class SyntaxConstantsGeneratorTests
{
    [Test]
    public async Task EmitsSyntaxClass()
    {
        var runResult = RunGenerator("public class Dummy {}");

        await Assert.That(runResult.Diagnostics.Length).IsEqualTo(0);

        var typesTree = runResult.GeneratedTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Types.g.cs"));
        var types = typesTree.ToString();
        await Assert.That(types.Contains("static class Syntax")).IsTrue();
        await Assert.That(types.Contains("public const string Json = StringSyntaxAttribute.Json;")).IsTrue();
        await Assert.That(types.Contains("public const string Html = nameof(Html);")).IsTrue();

        var globalsTree = runResult.GeneratedTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Globals.g.cs"));
        await Assert.That(globalsTree.ToString().Contains("global using System.Diagnostics.CodeAnalysis;")).IsTrue();
    }

    [Test]
    public async Task ConsumerCode_NoLocalUsing_CompilesDueToGlobalUsing()
    {
        // No `using System.Diagnostics.CodeAnalysis;` anywhere in the user source —
        // the generator's `global using` should make StringSyntax available.
        var source =
            """
            public class Target
            {
                public static void Consume([StringSyntax("Regex")] string value) { }
            }
            """;

        var compilation = BuildCompilation(source);
        var driver = CSharpGeneratorDriver.Create(new SyntaxConstantsGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var genDiagnostics);

        await Assert.That(genDiagnostics.Length).IsEqualTo(0);

        var errors = updated.GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .ToArray();
        await Assert.That(errors.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ConsumerCodeUsingSyntaxConstants_Compiles()
    {
        var source =
            """
            using System.Diagnostics.CodeAnalysis;
            using StringSyntaxAttributeAnalyzer;

            public class Target
            {
                public static void Consume([StringSyntax(Syntax.Regex)] string value) { }
            }

            public class Holder
            {
                [StringSyntax(Syntax.Regex)]
                public string Pattern { get; set; } = "";

                public void Use() => Target.Consume(Pattern);
            }
            """;

        var compilation = BuildCompilation(source);
        var driver = CSharpGeneratorDriver.Create(new SyntaxConstantsGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var genDiagnostics);

        await Assert.That(genDiagnostics.Length).IsEqualTo(0);

        var errors = updated.GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .ToArray();
        await Assert.That(errors.Length).IsEqualTo(0);
    }

    [Test]
    public async Task EmitGlobalUsings_FalseFromMsBuild_SuppressesGlobalsFile()
    {
        var compilation = BuildCompilation("public class Dummy {}");
        var options = new OptOutOptionsProvider("false");

        var driver = CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: null,
            optionsProvider: options);

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        await Assert.That(runResult.Diagnostics.Length).IsEqualTo(0);
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Types.g.cs"))).IsTrue();
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Globals.g.cs"))).IsFalse();
    }

    [Test]
    public async Task EmitGlobalUsings_OtherValue_StillEmitsGlobals()
    {
        // Only "false" (case-insensitive) opts out; anything else leaves globals on.
        var compilation = BuildCompilation("public class Dummy {}");
        var options = new OptOutOptionsProvider("true");

        var driver = CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: null,
            optionsProvider: options);

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Globals.g.cs"))).IsTrue();
    }

    // Guards against adding a new constant to the generator's Syntax class and
    // forgetting to mirror it in KnownSyntaxConstants — the codefix would silently
    // degrade to emitting a string literal instead of `Syntax.<name>`.
    [Test]
    public async Task KnownSyntaxConstants_MatchesGeneratedSyntaxClass()
    {
        var runResult = RunGenerator("public class Dummy {}");
        var typesTree = runResult.GeneratedTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Types.g.cs"));

        var syntaxClass = (await typesTree.GetRootAsync())
            .DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Single(_ => _.Identifier.Text == "Syntax");

        var generatedNames = syntaxClass.Members
            .OfType<FieldDeclarationSyntax>()
            .SelectMany(_ => _.Declaration.Variables.Select(_ => _.Identifier.Text))
            // `Any` is the wildcard sentinel: its value is "*", not its name, and the
            // codefix never emits `Syntax.Any` (the wildcard suppresses the very
            // diagnostics that drive the codefix). So it is deliberately absent from
            // KnownSyntaxConstants — exclude it from the name-parity check.
            .Where(_ => _ != "Any")
            .ToImmutableHashSet();

        var missing = generatedNames.Except(KnownSyntaxConstants.Names);
        await Assert.That(missing.IsEmpty).IsTrue();

        var stale = KnownSyntaxConstants.Names.Except(generatedNames);
        await Assert.That(stale.IsEmpty).IsTrue();
    }

    [Test]
    public async Task EmitShortcutAttributes_NotSet_NoShortcutsFile()
    {
        var runResult = RunGenerator("public class Dummy {}");
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"))).IsFalse();
    }

    [Test]
    public async Task SkipsTypesEmit_WhenAttributeVisibleFromReference()
    {
        // Simulate an upstream built with an older version of this package, whose
        // StringSyntaxAttributeAnalyzer.UnionSyntaxAttribute has no [Embedded] (public
        // here stands in for InternalsVisibleTo). A second copy would collide with it.
        var upstreamSource =
            """
            namespace StringSyntaxAttributeAnalyzer;
            using System;
            public sealed class UnionSyntaxAttribute(params string[] options) : Attribute;
            public static class Syntax
            {
                public const string Html = nameof(Html);
            }
            """;
        var upstream = CSharpCompilation.Create(
            "Upstream",
            [CSharpSyntaxTree.ParseText(upstreamSource)],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = upstream.Emit(peStream);
        await Assert.That(emitResult.Success).IsTrue();
        peStream.Position = 0;
        var upstreamRef = MetadataReference.CreateFromStream(peStream);

        var compilation = CSharpCompilation.Create(
            "Downstream",
            [CSharpSyntaxTree.ParseText("public class Dummy {}")],
            [.. TrustedPlatformReferences.All, upstreamRef],
            new(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(new SyntaxConstantsGenerator());
        var runResult = driver.RunGenerators(compilation).GetRunResult();

        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Types.g.cs"))).IsFalse();
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Globals.g.cs"))).IsTrue();
    }

    [Test]
    public async Task EmitShortcutAttributes_True_EmitsShortcutsForKnownConstants()
    {
        var compilation = BuildCompilation("public class Dummy {}");
        var options = new OptOutOptionsProvider(emitShortcutAttributesValue: "true");

        var driver = CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: null,
            optionsProvider: options);

        var runResult = driver.RunGenerators(compilation).GetRunResult();

        var shortcutsTree = runResult.GeneratedTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"));
        var text = shortcutsTree.ToString();
        await Assert.That(text.Contains("namespace StringSyntaxAttributeAnalyzer")).IsTrue();
        await Assert.That(text.Contains("sealed class HtmlAttribute")).IsTrue();
        await Assert.That(text.Contains("sealed class JsonAttribute")).IsTrue();
        await Assert.That(text.Contains("sealed class RegexAttribute")).IsTrue();
        // The wildcard's shortcut, documented as the value it stands for.
        await Assert.That(text.Contains("sealed class AnyAttribute")).IsTrue();
        await Assert.That(text.Contains("[StringSyntax(\"*\")]")).IsTrue();
    }

    [Test]
    public async Task Shortcuts_SkipNameThatClashesWithImportedNamespace()
    {
        // `System.Xml.XmlAttribute` and the `[Xml]` shortcut would both be imported, and
        // every unqualified `XmlAttribute` would fail with CS0104.
        var source =
            """
            using System.Xml;

            public class Wrapper
            {
                public XmlAttribute Attribute { get; set; }

                [Json]
                internal string Body { get; set; } = "";
            }
            """;

        var (updated, _) = RunDownstream(source);

        var shortcuts = updated.SyntaxTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"))
            .ToString();
        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(shortcuts.Contains("sealed class JsonAttribute")).IsTrue();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task Shortcuts_SkipNameThatClashesWithGlobalUsing()
    {
        var source =
            """
            global using global::System.Xml;

            public class Wrapper
            {
                public XmlAttribute Attribute { get; set; }
            }
            """;

        var (updated, _) = RunDownstream(source);

        var shortcuts = updated.SyntaxTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"))
            .ToString();
        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task Shortcuts_KeepNameWhenClashingNamespaceIsNotImported()
    {
        // System.Xml is referenced but not imported, and an alias imports no names.
        var source =
            """
            using XmlNodes = System.Xml;

            public class Wrapper
            {
                public XmlNodes.XmlAttribute Attribute { get; set; }

                [Xml]
                internal string Body { get; set; } = "";
            }
            """;

        var (updated, _) = RunDownstream(source);

        var shortcuts = updated.SyntaxTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"))
            .ToString();
        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsTrue();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task Shortcuts_KeepName_WhenTheImportedTypeIsNeverNamed()
    {
        // System.Text.Json.Serialization holds JsonAttribute, the base class of its
        // attributes. Importing it for [JsonPropertyName] names no JsonAttribute, so
        // nothing becomes ambiguous and [Json] stays for the rest of the project.
        var (updated, generatorDiagnostics, shortcuts) = RunFiles(
        [
            ("Dto.cs",
                """
                using System.Text.Json.Serialization;

                public class Dto
                {
                    [JsonPropertyName("body")]
                    public string Body { get; set; } = "";
                }
                """),
            ("Holder.cs",
                """
                class Holder
                {
                    [Json]
                    internal string Payload { get; set; } = "";
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class JsonAttribute")).IsTrue();
        await Assert.That(generatorDiagnostics.Length).IsEqualTo(0);
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // A using inside a namespace is searched before the compilation-unit usings, the
    // generated global one included, so System.Xml.XmlAttribute wins there outright.
    [Test]
    [Arguments(
        """
        namespace App
        {
            using System.Xml;

            public class Wrapper
            {
                public XmlAttribute Attribute { get; set; }
            }
        }
        """)]
    [Arguments(
        """
        namespace App;

        using System.Xml;

        public class Wrapper
        {
            public XmlAttribute Attribute { get; set; }
        }
        """)]
    public async Task Shortcuts_KeepName_WhenTheImportIsInsideANamespace(string wrapper)
    {
        var (updated, _, shortcuts) = RunFiles(
        [
            ("Wrapper.cs", wrapper),
            ("Holder.cs",
                """
                class Holder
                {
                    [Xml]
                    internal string Body { get; set; } = "";
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsTrue();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // Without the generated global usings nothing imports the shortcut namespace
    // alongside System.Xml, so a qualified [Xml] keeps working.
    [Test]
    public async Task Shortcuts_KeepName_WhenTheShortcutNamespaceIsNotImported()
    {
        var (updated, _, shortcuts) = RunFiles(
            [
                ("Wrapper.cs",
                    """
                    using System.Xml;

                    public class Wrapper
                    {
                        public XmlAttribute Attribute { get; set; }

                        [StringSyntaxAttributeAnalyzer.Xml]
                        internal string Body { get; set; } = "";
                    }
                    """)
            ],
            globalUsings: false);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsTrue();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task Shortcuts_SkipName_WhenAFileImportsTheShortcutNamespaceItself()
    {
        var (updated, _, shortcuts) = RunFiles(
            [
                ("Wrapper.cs",
                    """
                    using System.Xml;
                    using StringSyntaxAttributeAnalyzer;

                    public class Wrapper
                    {
                        public XmlAttribute Attribute { get; set; }
                    }
                    """)
            ],
            globalUsings: false);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task Shortcuts_SkipName_ForAnImportWrittenWithTrivia()
    {
        var (updated, _, shortcuts) = RunFiles(
        [
            ("Wrapper.cs",
                """
                using System . /* nodes */ Xml;

                public class Wrapper
                {
                    public XmlAttribute Attribute { get; set; }
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task Shortcuts_SkipName_ForAnExternAliasImport()
    {
        var markup = Library(
            "Markup",
            """
            namespace Markup
            {
                public class XmlAttribute
                {
                }
            }
            """);

        var (updated, _, shortcuts) = RunFiles(
            [
                ("Wrapper.cs",
                    """
                    extern alias markup;

                    using markup::Markup;

                    public class Wrapper
                    {
                        public XmlAttribute Attribute { get; set; }
                    }
                    """)
            ],
            references: [markup.WithAliases(["markup"])]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // The upstream skips [Html], because its own code names Markup.HtmlAttribute, and
    // exposes every other shortcut. Checking for an upstream's shortcuts through
    // HtmlAttribute alone found none, so this project generated a second copy of each
    // and every use reported CS0436.
    [Test]
    public async Task Shortcuts_FromAnUpstream_AreCheckedPerName()
    {
        var upstream = Library(
            "Clashing",
            """
            using Markup;

            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Downstream")]

            namespace Markup
            {
                public class HtmlAttribute
                {
                }
            }

            namespace Clashing
            {
                public static class Api
                {
                    public static HtmlAttribute Node = new HtmlAttribute();

                    [Json]
                    internal static string Shortcut = "{}";
                }
            }
            """,
            shortcuts: true);

        var (updated, generated) = RunDownstream(
            """
            class Consumer
            {
                [Json]
                public string Body { get; set; } = "";

                [Html]
                public string Page { get; set; } = "";
            }
            """,
            embed: false,
            upstream);

        var shortcuts = updated.SyntaxTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"))
            .ToString();
        await Assert.That(generated.Contains("Syntax.Shortcuts.g.cs")).IsTrue();
        await Assert.That(shortcuts.Contains("sealed class HtmlAttribute")).IsTrue();
        await Assert.That(shortcuts.Contains("sealed class JsonAttribute")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task ClashingShortcut_ReportedWhereItIsApplied()
    {
        var (updated, generatorDiagnostics, _) = RunFiles(
        [
            ("Wrapper.cs",
                """
                using System.Xml;

                public class Wrapper
                {
                    public XmlAttribute Attribute { get; set; }
                }
                """),
            ("Holder.cs",
                """
                class Holder
                {
                    [Xml]
                    internal string Body { get; set; } = "";

                    [Json]
                    internal string Payload { get; set; } = "";
                }
                """)
        ]);

        var diagnostic = generatorDiagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("SSA011");
        await Assert.That(diagnostic.Location.SourceTree!.FilePath).IsEqualTo("Holder.cs");
        await Assert.That(diagnostic.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(2);
        var errors = updated
            .GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .Select(_ => _.Id)
            .Distinct();
        await Assert.That(string.Join(",", errors)).IsEqualTo("CS0246");
    }

    // Attribute lookup tries `XmlAttribute` and `XmlAttributeAttribute`, so with
    // System.Xml.Serialization imported, a generated XmlAttribute would make the
    // serializer's `[XmlAttribute("id")]` ambiguous (CS1614).
    [Test]
    public async Task Shortcuts_SkipName_WhenAnAppliedAttributeWouldBecomeAmbiguous()
    {
        var (updated, generatorDiagnostics, shortcuts) = RunFiles(
        [
            ("Dto.cs",
                """
                using System.Xml.Serialization;

                public class Dto
                {
                    [XmlAttribute("id")]
                    public string Id { get; set; } = "";
                }
                """),
            ("Holder.cs",
                """
                class Holder
                {
                    [Xml]
                    internal string Body { get; set; } = "";
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(shortcuts.Contains("sealed class JsonAttribute")).IsTrue();
        var diagnostic = generatorDiagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("SSA011");
        await Assert.That(diagnostic.GetMessage().Contains("(CS1614)")).IsTrue();
        var errors = updated
            .GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .Select(_ => _.Id)
            .Distinct();
        await Assert.That(string.Join(",", errors)).IsEqualTo("CS0246");
    }

    // Written in full or qualified, the serializer's attribute is found by one lookup
    // only, so [Xml] stays.
    [Test]
    [Arguments("[XmlAttributeAttribute(\"id\")]")]
    [Arguments("[System.Xml.Serialization.XmlAttribute(\"id\")]")]
    public async Task Shortcuts_KeepName_WhenTheAppliedAttributeIsUnambiguous(string attribute)
    {
        var (updated, _, shortcuts) = RunFiles(
        [
            ("Dto.cs",
                $$"""
                  using System.Xml.Serialization;

                  public class Dto
                  {
                      {{attribute}}
                      public string Id { get; set; } = "";

                      [Xml]
                      internal string Body { get; set; } = "";
                  }
                  """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsTrue();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // An attribute class of the shortcut's own name, applied as `[Xml]`, binds today and
    // would be ambiguous with a generated one (CS0104).
    [Test]
    public async Task Shortcuts_SkipName_WhenAnAppliedAttributeClassSharesItsName()
    {
        var (updated, generatorDiagnostics, shortcuts) = RunFiles(
        [
            ("Lib.cs",
                """
                namespace Lib
                {
                    public class XmlAttribute : System.Attribute
                    {
                    }
                }
                """),
            ("Holder.cs",
                """
                using Lib;

                class Holder
                {
                    [Xml]
                    internal string Body { get; set; } = "";
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(generatorDiagnostics.Length).IsEqualTo(0);
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // System.Text.Json.Serialization.JsonAttribute is abstract, so `[Json]` next to it
    // never compiled: it failed with CS0653 before the shortcut and fails with CS0104
    // after. Leaving [Json] out would fix nothing there and cost every other file the
    // shortcut, so it stays, and SSA012 reports the ambiguous use.
    [Test]
    public async Task Shortcuts_KeepName_WhenTheSharedNameIsAnAbstractAttribute()
    {
        var (updated, generatorDiagnostics, shortcuts) = RunFiles(
        [
            ("Dto.cs",
                """
                using System.Text.Json.Serialization;

                public class Dto
                {
                    [Json]
                    [JsonPropertyName("payload")]
                    public string Payload { get; set; } = "";
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class JsonAttribute")).IsTrue();
        await Assert.That(generatorDiagnostics.Length).IsEqualTo(0);
        var errors = updated
            .GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .Select(_ => _.Id)
            .Distinct();
        await Assert.That(string.Join(",", errors)).IsEqualTo("CS0104");
    }

    // The project's own Lib.XmlAttribute keeps [Xml] out, and [Xml] binds to it, so it
    // was never a use of the shortcut.
    [Test]
    public async Task ClashingShortcut_NotReported_WhenTheNameBindsElsewhere()
    {
        var (updated, generatorDiagnostics, shortcuts) = RunFiles(
        [
            ("Lib.cs",
                """
                namespace Lib
                {
                    public class XmlAttribute : System.Attribute
                    {
                    }
                }
                """),
            ("Holder.cs",
                """
                using Lib;

                class Holder
                {
                    [Xml]
                    internal string Body { get; set; } = "";

                    internal System.Type Type = typeof(XmlAttribute);
                }
                """)
        ]);

        await Assert.That(shortcuts.Contains("sealed class XmlAttribute")).IsFalse();
        await Assert.That(generatorDiagnostics.Length).IsEqualTo(0);
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    [Test]
    public async Task SkipsPolyfill_WhenStringSyntaxAttributeVisibleFromReference()
    {
        // The BCL reference set for .NET 10 includes StringSyntaxAttribute, so
        // polyfill should be suppressed.
        var runResult = RunGenerator("public class Dummy {}");
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Polyfill.g.cs"))).IsFalse();
    }

    [Test]
    public async Task EmitsPolyfill_WhenStringSyntaxAttributeNotVisible()
    {
        // Filter out any reference that exposes StringSyntaxAttribute to simulate
        // an older TFM (netstandard2.0, net472, net6.0).
        var refsWithoutAttr = TrustedPlatformReferences.All
            .Where(_ =>
            {
                var probe = CSharpCompilation.Create("probe", references: [_]);
                return probe.GetTypesByMetadataName("System.Diagnostics.CodeAnalysis.StringSyntaxAttribute").Length == 0;
            })
            .ToImmutableArray();

        var compilation = CSharpCompilation.Create(
            "Tests",
            [CSharpSyntaxTree.ParseText("public class Dummy {}")],
            refsWithoutAttr,
            new(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(new SyntaxConstantsGenerator());
        var runResult = driver.RunGenerators(compilation).GetRunResult();

        var polyfill = runResult.GeneratedTrees
            .Single(_ => _.FilePath.EndsWith("Syntax.Polyfill.g.cs"));
        var text = polyfill.ToString();
        await Assert.That(text.Contains("namespace System.Diagnostics.CodeAnalysis")).IsTrue();
        await Assert.That(text.Contains("sealed class StringSyntaxAttribute")).IsTrue();
        await Assert.That(text.Contains("public const string Json = nameof(Json)")).IsTrue();
        await Assert.That(text.Contains("Microsoft.CodeAnalysis.Embedded")).IsFalse();
    }

    [Test]
    public async Task UseEmbeddedAttribute_NotSet_MarksNothing()
    {
        var compilation = BuildCompilation("public class Dummy {}");
        var runResult = WithShortcuts(embed: false).RunGenerators(compilation).GetRunResult();

        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Embedded.g.cs"))).IsFalse();
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.ToString().Contains("Microsoft.CodeAnalysis.Embedded"))).IsFalse();
    }

    [Test]
    public async Task UseEmbeddedAttribute_True_MarksEveryType()
    {
        var compilation = BuildCompilation("public class Dummy {}");
        var runResult = WithShortcuts(embed: true).RunGenerators(compilation).GetRunResult();

        var types = runResult.GeneratedTrees.Single(_ => _.FilePath.EndsWith("Syntax.Types.g.cs")).ToString();
        var shortcuts = runResult.GeneratedTrees.Single(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs")).ToString();
        // UnionSyntaxAttribute, ReturnSyntaxAttribute and Syntax, then one per shortcut.
        await Assert.That(Regex.Matches(types, Regex.Escape("[global::Microsoft.CodeAnalysis.Embedded]")).Count).IsEqualTo(3);
        await Assert.That(Regex.Matches(shortcuts, Regex.Escape("[global::Microsoft.CodeAnalysis.Embedded]")).Count).IsEqualTo(20);
        await Assert.That(runResult.GeneratedTrees.Any(_ => _.FilePath.EndsWith("Syntax.Embedded.g.cs"))).IsTrue();
    }

    // An assembly that sees the internals of two consumers of this package sees two
    // copies of every generated type, so [ReturnSyntax], Syntax.X and the shortcuts all
    // fail with CS0433. Where the upstreams opt into [Embedded], the downstream's own
    // copy is the only one it sees. On the 4.11 floor, which these tests compile with,
    // the generated EmbeddedAttribute has to mark itself as well, or it reaches the
    // friend and collides with the friend's own (CS0436).
    [Test]
    public async Task GeneratedTypes_StayPrivate_WhenTwoReferencesGrantInternalsVisibleTo()
    {
        var source =
            """
            public class Consumer
            {
                [StringSyntax(Syntax.Json)]
                public string Body { get; set; }

                [UnionSyntax(Syntax.Json, Syntax.Xml)]
                public string Payload { get; set; }

                [Json]
                public string Shortcut { get; set; }

                [ReturnSyntax(Syntax.Json)]
                public string Both() => First.Api.Get() + Second.Api.Get();

                [return: Json]
                public string Short() => Both();
            }
            """;

        var (updated, generated) = RunDownstream(source, Upstream("First"), Upstream("Second"));

        await Assert.That(generated.Contains("Syntax.Types.g.cs")).IsTrue();
        await Assert.That(generated.Contains("Syntax.Shortcuts.g.cs")).IsTrue();
        await Assert.That(generated.Contains("Syntax.Embedded.g.cs")).IsTrue();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // It is the upstreams that have to opt in: their copies are what the friend would
    // otherwise see. A friend that did not opt in still generates its own.
    [Test]
    public async Task GeneratedTypes_Emitted_WhenOnlyTheUpstreamsOptedIn()
    {
        var source =
            """
            public class Consumer
            {
                [Json]
                public string Shortcut { get; set; }

                [ReturnSyntax(Syntax.Json)]
                public string Both() => First.Api.Get() + Second.Api.Get();
            }
            """;

        var (updated, generated) = RunDownstream(source, embed: false, Upstream("First"), Upstream("Second"));

        await Assert.That(generated.Contains("Syntax.Types.g.cs")).IsTrue();
        await Assert.That(generated.Contains("Syntax.Embedded.g.cs")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // The price of [Embedded]: a friend assembly that does not reference this package
    // can no longer borrow an upstream's copy through InternalsVisibleTo.
    [Test]
    public async Task GeneratedTypes_HiddenFromFriendWithoutThePackage()
    {
        var compilation = CSharpCompilation.Create(
            "Downstream",
            [CSharpSyntaxTree.ParseText("public class Consumer { public string Name = StringSyntaxAttributeAnalyzer.Syntax.Json; }")],
            [.. TrustedPlatformReferences.All, Upstream("First")],
            new(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation
            .GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .Select(_ => _.Id);
        await Assert.That(string.Join(",", errors)).IsEqualTo("CS0234");
    }

    // SSA007 and the shortcut fixes look the shortcuts up by name, which found nothing
    // while two references exposed a copy each. The compilation's own copy now wins.
    [Test]
    public async Task Shortcuts_Found_WhenTwoReferencesGrantInternalsVisibleTo()
    {
        var source =
            """
            class Consumer
            {
                [StringSyntax(Syntax.Json)]
                public string Body { get; set; }
            }
            """;

        var (updated, _) = RunDownstream(source, Upstream("First"), Upstream("Second"));

        var diagnostics = await updated
            .WithAnalyzers([new MismatchAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();
        await Assert.That(string.Join(",", diagnostics.Select(_ => _.Id))).IsEqualTo("SSA007");
    }

    // Polyfill's PolyUseEmbeddedAttribute, or the consumer's own definition. A second
    // one would merge as a partial declaration, but one that is not partial would not.
    [Test]
    public async Task SkipsEmbeddedAttribute_WhenCompilationDeclaresIt()
    {
        var source =
            """
            namespace Microsoft.CodeAnalysis
            {
                sealed class EmbeddedAttribute : System.Attribute
                {
                }
            }

            public class Consumer
            {
                [ReturnSyntax(Syntax.Json)]
                public string Body() => "{}";
            }
            """;

        var (updated, generated) = RunDownstream(source);

        await Assert.That(generated.Contains("Syntax.Embedded.g.cs")).IsFalse();
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    // Roslyn 4.14's AddEmbeddedAttributeDefinition() adds this exact text. Another
    // generator calling it must not break a project that also references this package.
    [Test]
    public async Task EmbeddedAttribute_MergesWithRoslynsDefinition()
    {
        var compilation = CSharpCompilation.Create(
            "Downstream",
            [CSharpSyntaxTree.ParseText("public class Consumer { [ReturnSyntax(Syntax.Json)] public string Body() => \"{}\"; }")],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));

        var driver = CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator(), new RoslynEmbeddedAttributeGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: null,
            optionsProvider: new OptOutOptionsProvider(useEmbeddedAttributeValue: "true"));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);

        await Assert.That(generatorDiagnostics.Length).IsEqualTo(0);
        await Assert.That(Problems(updated)).IsEqualTo("");
    }

    sealed class RoslynEmbeddedAttributeGenerator :
        IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterPostInitializationOutput(_ => _.AddSource(
                "Microsoft.CodeAnalysis.EmbeddedAttribute",
                """
                namespace Microsoft.CodeAnalysis
                {
                    internal sealed partial class EmbeddedAttribute : global::System.Attribute
                    {
                    }
                }
                """));
    }

    // netstandard2.0 and net4x default to C# 7.3, and net6/net7 to C# 10/11 — the exact
    // targets the StringSyntaxAttribute polyfill exists to serve. The generated types
    // previously used primary constructors, bodyless type declarations, a file-scoped
    // namespace and `#nullable`, so none of those consumers could compile the generated
    // file at all, and `[UnionSyntax]` / `[ReturnSyntax]` failed with CS0246.
    [Test]
    [Arguments(LanguageVersion.CSharp7_3)]
    [Arguments(LanguageVersion.CSharp8)]
    [Arguments(LanguageVersion.CSharp9)]
    [Arguments(LanguageVersion.CSharp10)]
    [Arguments(LanguageVersion.CSharp11)]
    [Arguments(LanguageVersion.CSharp12)]
    public async Task GeneratedCode_CompilesAtLanguageVersion(LanguageVersion version)
    {
        var (updated, generatorDiagnostics) = RunAtLanguageVersion(version);

        await Assert.That(generatorDiagnostics.Length).IsEqualTo(0);

        var errors = updated
            .GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .Select(_ => $"{_.Id}: {_.GetMessage()}");
        await Assert.That(string.Join("\n", errors)).IsEqualTo("");
    }

    [Test]
    [Arguments(LanguageVersion.CSharp7_3, false)]
    [Arguments(LanguageVersion.CSharp9, false)]
    [Arguments(LanguageVersion.CSharp10, true)]
    [Arguments(LanguageVersion.CSharp12, true)]
    public async Task GlobalUsings_EmittedOnlyWhereTheLanguageSupportsThem(
        LanguageVersion version,
        bool expected)
    {
        // `global using` is the one emitted construct with no C# 7.3 equivalent, so it is
        // the only output gated on language version. Older consumers write their own
        // usings instead of failing to compile.
        var (updated, _) = RunAtLanguageVersion(version);

        var emitted = updated.SyntaxTrees.Any(_ => _.FilePath.EndsWith("Syntax.Globals.g.cs"));
        await Assert.That(emitted).IsEqualTo(expected);
    }

    static (Compilation Updated, ImmutableArray<Diagnostic> GeneratorDiagnostics) RunAtLanguageVersion(
        LanguageVersion version)
    {
        var parseOptions = new CSharpParseOptions(version);
        var compilation = CSharpCompilation.Create(
            "Tests",
            [CSharpSyntaxTree.ParseText("public class Dummy {}", parseOptions)],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));

        // Shortcuts and [Embedded] opted in so every generated file participates, not just
        // the default two.
        var driver = CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: parseOptions,
            optionsProvider: new OptOutOptionsProvider(emitShortcutAttributesValue: "true", useEmbeddedAttributeValue: "true"));

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);
        return (updated, generatorDiagnostics);
    }

    // A library that ran this generator with shortcuts and [Embedded] on, granting
    // InternalsVisibleTo to the Downstream assembly that RunDownstream compiles.
    static MetadataReference Upstream(string name)
    {
        var source =
            $$"""
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Downstream")]

            namespace {{name}}
            {
                public static class Api
                {
                    [ReturnSyntax(Syntax.Json)]
                    public static string Get() => "{}";

                    [Json]
                    internal static string Shortcut = "{}";
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));
        WithShortcuts(embed: true).RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);

        using var stream = new MemoryStream();
        var emit = updated.Emit(stream);
        if (!emit.Success)
        {
            throw new($"{name} failed to compile:\n{string.Join('\n', emit.Diagnostics)}");
        }

        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    static (Compilation Updated, string[] Generated) RunDownstream(
        string source,
        params MetadataReference[] upstreams) =>
        RunDownstream(source, embed: true, upstreams);

    static (Compilation Updated, string[] Generated) RunDownstream(
        string source,
        bool embed,
        params MetadataReference[] upstreams)
    {
        var compilation = CSharpCompilation.Create(
            "Downstream",
            [CSharpSyntaxTree.ParseText(source)],
            [.. TrustedPlatformReferences.All, .. upstreams],
            new(OutputKind.DynamicallyLinkedLibrary));
        var driver = WithShortcuts(embed).RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);
        var generated = driver
            .GetRunResult()
            .GeneratedTrees
            .Select(_ => Path.GetFileName(_.FilePath))
            .ToArray();
        return (updated, generated);
    }

    // Shortcuts on, one tree per file, so imports are per file and diagnostics have paths.
    static (Compilation Updated, ImmutableArray<Diagnostic> GeneratorDiagnostics, string Shortcuts) RunFiles(
        (string Path, string Source)[] files,
        bool globalUsings = true,
        MetadataReference[]? references = null)
    {
        var compilation = CSharpCompilation.Create(
            "Downstream",
            files.Select(_ => CSharpSyntaxTree.ParseText(_.Source, path: _.Path)),
            [.. TrustedPlatformReferences.All, .. references ?? []],
            new(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: null,
            optionsProvider: new OptOutOptionsProvider(
                emitGlobalUsingsValue: globalUsings ? null : "false",
                emitShortcutAttributesValue: "true"));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);
        var shortcuts = updated.SyntaxTrees
            .SingleOrDefault(_ => _.FilePath.EndsWith("Syntax.Shortcuts.g.cs"))?
            .ToString() ?? "";
        return (updated, generatorDiagnostics, shortcuts);
    }

    // A library compiled on its own, with this generator's shortcuts if asked for, and
    // [Embedded] off so that what it exposes through InternalsVisibleTo stays visible.
    static MetadataReference Library(string name, string source, bool shortcuts = false)
    {
        Compilation compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));
        if (shortcuts)
        {
            WithShortcuts(embed: false).RunGeneratorsAndUpdateCompilation(compilation, out compilation, out _);
        }

        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        if (!emit.Success)
        {
            throw new($"{name} failed to compile:\n{string.Join('\n', emit.Diagnostics)}");
        }

        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    static GeneratorDriver WithShortcuts(bool embed) =>
        CSharpGeneratorDriver.Create(
            generators: [new SyntaxConstantsGenerator().AsSourceGenerator()],
            additionalTexts: [],
            parseOptions: null,
            optionsProvider: new OptOutOptionsProvider(
                emitShortcutAttributesValue: "true",
                useEmbeddedAttributeValue: embed ? "true" : null));

    // Every warning and error, one per line, so a failed assertion shows them all.
    static string Problems(Compilation compilation) =>
        string.Join(
            "\n",
            compilation
                .GetDiagnostics()
                .Where(_ => _.Severity >= DiagnosticSeverity.Warning)
                .Select(_ => $"{_.Id}: {_.GetMessage()}"));

    static GeneratorDriverRunResult RunGenerator(string source)
    {
        var compilation = BuildCompilation(source);

        var driver = CSharpGeneratorDriver.Create(new SyntaxConstantsGenerator());
        return driver.RunGenerators(compilation).GetRunResult();
    }

    static CSharpCompilation BuildCompilation(string source) =>
        CSharpCompilation.Create(
            "Tests",
            [CSharpSyntaxTree.ParseText(source)],
            TrustedPlatformReferences.All,
            new(OutputKind.DynamicallyLinkedLibrary));
}
