public class NameConventionsTests
{
    [Test]
    public async Task Convention_PromotesParameter_AsSource_NoMismatch()
    {
        // `url` matches the Uri convention, so passing it to a `[StringSyntax(Uri)]`
        // parameter should not raise SSA002 — the convention satisfies the target.
        var source =
            """
            class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Uri)] string value) { }
            }

            class Holder
            {
                public string Url { get; set; }

                public void Use(Target target) => target.Consume(Url);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_Disabled_SuppressesMissingFormat_WhenNameMatchesTarget()
    {
        // Name-based suppression of SSA002/003/005 is unconditional — the
        // `name_conventions` opt-in still controls Present promotion for
        // SSA001/008, but a self-documenting name never produces an
        // unfixable "add the attribute we'd then flag as redundant" warning.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Uri)] string value) { }
            }

            public class Holder
            {
                public string Url { get; set; }

                public void Use(Target target) => target.Consume(Url);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: false);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_Disabled_StillFiresMissingFormat_WhenNameMismatchesTarget()
    {
        // Source name `Marker` doesn't match any convention → name-based
        // suppression doesn't apply, so SSA002 still surfaces.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Uri)] string value) { }
            }

            public class Holder
            {
                public string Marker { get; set; }

                public void Use(Target target) => target.Consume(Marker);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: false);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task Convention_PascalCaseSuffix_OnParameterName()
    {
        var source =
            """
            class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Uri)] string value) { }
            }

            class Holder
            {
                public void Use(Target target, string pageUrl) => target.Consume(pageUrl);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_MismatchAcrossConventions_FiresFormatMismatch()
    {
        // Both sides convention-promote, but to different values → SSA001.
        var source =
            """
            class Holder
            {
                public string Url { get; set; }
                public string Html { get; set; }

                public void Copy() => Html = Url;
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA001");
    }

    [Test]
    public async Task Convention_NotPascalBoundary_DoesNotMatch()
    {
        // `myhtml` (lowercase, no boundary) should NOT match the Html convention.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax(StringSyntaxAttribute.Json)] string value) { }
            }

            public class Holder
            {
                public string myhtml { get; set; }

                public void Use(Target target) => target.Consume(myhtml);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA002");
    }

    [Test]
    public async Task Convention_RedundantAttribute_FiresSSA008_OnProperty()
    {
        var source =
            """
            class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Uri)]
                public string Url { get; set; }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA008");
    }

    [Test]
    public async Task Convention_RedundantAttribute_FiresOnParameter()
    {
        var source =
            """
            class Holder
            {
                public void Use([StringSyntax("Html")] string pageHtml) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA008");
    }

    [Test]
    public async Task Convention_RedundantLanguageComment_FiresSSA008()
    {
        var source =
            """
            public class Holder
            {
                public void Use()
                {
                    // language=html
                    string pageHtml = "<p/>";
                    System.Console.WriteLine(pageHtml);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA008");
    }

    [Test]
    public async Task Convention_LocalNameMatchesConvention_NoMissingFormat()
    {
        // local `pageHtml` should convention-promote to Html and satisfy the
        // [Html] target without raising SSA002 or needing //language=.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("Html")] string value) { }
            }

            public class Holder
            {
                public void Use(Target target)
                {
                    string pageHtml = "<p/>";
                    target.Consume(pageHtml);
                }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_MultiDeclaratorField_DoesNotFireSSA008()
    {
        // Regression: `[StringSyntax("Uri")]` on `string url, html;` applies to
        // BOTH declarators. The symbol-level SSA008 check fires only for `url`
        // (its name matches the attribute's value), not `html`. The codefix
        // then strips the whole attribute, silently changing the meaning of
        // the unflagged `html` declarator — its name convention kicks in with
        // a different value. Multi-declarator fields must be skipped, same
        // policy as multi-declarator locals in AnalyzeLocalForRedundantByConvention.
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Uri)]
                public string url, html;
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        var ssa008 = diagnostics.Where(_ => _.Id == "SSA008").ToArray();
        await Assert.That(ssa008.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_AttributeWithDifferentValue_DoesNotFireSSA008()
    {
        // Property `Url` carries `[StringSyntax(Json)]` — value is Json, name
        // matches Uri. Attribute is not redundant (it overrides naming intent).
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Json)]
                public string Url { get; set; }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_BypassesKnownUnannotatedAssemblies_OnTarget()
    {
        // Newtonsoft.Json is in KnownUnannotatedAssemblies, so SSA003 is
        // normally suppressed. But its `JsonConvert.SerializeObject` parameter
        // names happen to be `value` (no convention match). So instead use a
        // proxy: simulate by using a method whose target lives in System (also
        // unannotated). We use System.IO.Path.GetFileName(string path) — `path`
        // does NOT match a convention, so SSA003 stays suppressed.
        var source =
            """
            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Uri)]
                public string Source { get; set; }

                public string Use() => System.IO.Path.GetFileName(Source);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        // `path` doesn't match Uri convention → still suppressed via
        // KnownUnannotatedAssemblies / namespace suppression. No diagnostic.
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_UnderscorePascalField_StillMatches()
    {
        // `_pageHtml` matches with or without trimming — the PascalCase-suffix rule only
        // looks at the `Html` boundary and never sees the prefix. Here as a guard that
        // trimming didn't break the case that already worked.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("Html")] string value) { }
            }

            public class Holder
            {
                string _pageHtml = "";

                public void Use(Target target) => target.Consume(_pageHtml);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_UnderscoreField_WholeNameMatch()
    {
        // The case the trim exists for: `_html` puts the underscore directly against the
        // token, so the suffix rule rejects it (`_` is no word boundary) and the
        // whole-name rule can't see past it. Untrimmed this fires SSA002.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("Html")] string value) { }
            }

            public class Holder
            {
                string _html = "";

                public void Use(Target target) => target.Consume(_html);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_UnderscoreField_FiresSSA008WhenAnnotated()
    {
        // The trim has to reach SSA008 too, or `_html` would be Present-by-name on the
        // flow paths while its explicit annotation went unflagged as redundant.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Html")]
                string _html = "";

                public string Read() => _html;
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Any(_ => _.Id == "SSA008")).IsTrue();
    }

    [Test]
    public async Task Convention_UnderscoreProperty_NotTrimmed()
    {
        // Field-only: a leading underscore has no established meaning on a property, so
        // `_html` is left as-is, matches nothing, and SSA002 fires.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("Html")] string value) { }
            }

            public class Holder
            {
                public string _html { get; set; } = "";

                public void Use(Target target) => target.Consume(_html);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Any(_ => _.Id == "SSA002")).IsTrue();
    }

    [Test]
    public async Task Convention_AllUnderscoreField_NoMatch()
    {
        // Nothing left after trimming, so no convention applies.
        var source =
            """
            public class Target
            {
                public void Consume([StringSyntax("Html")] string value) { }
            }

            public class Holder
            {
                string __ = "";

                public void Use(Target target) => target.Consume(__);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Any(_ => _.Id == "SSA002")).IsTrue();
    }

    [Test]
    public async Task Convention_AnnotatedPublicMember_DoesNotFireSSA008()
    {
        // Callers in other assemblies read the attribute and never the name, so on a
        // member they can see the attribute is not redundant.
        var source =
            """
            public class Holder
            {
                [StringSyntax("Html")]
                public string PageHtml { get; set; } = "";

                public void Use([StringSyntax("Uri")] string url) { }

                protected void Load([StringSyntax("Json")] string json) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_AnnotatedHiddenMemberOfPublicType_FiresSSA008()
    {
        var source =
            """
            public class Holder
            {
                void Use([StringSyntax("Uri")] string url) { }

                internal void Load([StringSyntax("Json")] string json) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008", "SSA008"]);
    }

    [Test]
    public async Task Convention_UnannotatedPublicMember_FiresSSA010()
    {
        var source =
            """
            public class Holder
            {
                public string PageHtml { get; set; } = "";

                public const string DocsUrl = "https://example.com";

                public void Load(string json) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA010", "SSA010", "SSA010"]);
        await Assert.That(diagnostics.Select(_ => _.Properties["StringSyntaxValue"]!)).IsEquivalentTo(["Html", "Uri", "Json"]);
    }

    [Test]
    public async Task Convention_UnannotatedPublicMember_WithoutConventions_NoSSA010()
    {
        var source =
            """
            public class Holder
            {
                public string PageHtml { get; set; } = "";

                public void Load(string json) { }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: false);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_UnannotatedMemberHiddenFromOtherAssemblies_NoSSA010()
    {
        var source =
            """
            public class Holder
            {
                internal string PageHtml { get; set; } = "";

                private protected void Load(string json) { }

                public void Use()
                {
                    System.Action<string> log = url => { };
                    void Local(string xml) { }
                    Local("");
                }
            }

            class Hidden
            {
                public string PageHtml { get; set; } = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_PublicRecordPositionalParameter_FiresSSA010Once()
    {
        // The parameter declares the property too, and an attribute on it covers both, so
        // the property is not reported a second time.
        var source =
            """
            public record Page(string Html);
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(1);
        await Assert.That(diagnostics[0].Id).IsEqualTo("SSA010");
    }

    [Test]
    public async Task Convention_PublicMultiDeclaratorField_NoSSA010()
    {
        // One attribute would tag both declarators, so there is nothing to fix with.
        var source =
            """
            public class Holder
            {
                public string url = "", html = "";
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_MembersHoldingNoText_AreNotTagged()
    {
        // An enum member named `Sql`, a `Uri Url` and a `bool isJson` hold no text, so
        // their names give them no syntax. Each of these calls reported SSA003.
        var source =
            """
            public enum Kind { Sql, Plain }

            class Target
            {
                public void Add(Kind content) { }

                public void Open(System.Uri target) { }

                public void Flag(bool enabled) { }
            }

            class Holder
            {
                System.Uri Url { get; } = new("https://example.com");

                void Use(Target target, bool isJson)
                {
                    target.Add(Kind.Sql);
                    target.Open(Url);
                    target.Flag(isJson);
                }
            }

            public class Settings
            {
                public Kind Sql { get; set; }
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Convention_Utf8Bytes_AreTagged()
    {
        // UTF-8 bytes hold text, and `utf8Json` is the BCL's own name for JSON bytes.
        var source =
            """
            class Target
            {
                public void Parse(System.ReadOnlySpan<byte> utf8Json) { }
            }

            class Holder
            {
                void Use(Target target, System.ReadOnlySpan<byte> payloadXml) =>
                    target.Parse(payloadXml);
            }
            """;

        var diagnostics = await GetDiagnostics(source, conventions: true);
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA001"]);
    }

    // Exe, test project and opted-out library: nothing compiles against any of them, so
    // `public` names no outside caller. Every member is treated as internal: SSA008
    // reports the redundant annotations and SSA010 asks for none.
    const string publicApiSource =
        """
        public class Holder
        {
            [StringSyntax("Html")]
            public string PageHtml { get; set; } = "";

            public void Use([StringSyntax("Uri")] string url) { }

            public string BodyXml { get; set; } = "";

            public void Load(string json) { }
        }
        """;

    [Test]
    public async Task Exe_PublicMembers_TreatedAsInternal()
    {
        var diagnostics = await GetDiagnostics(publicApiSource, conventions: true, OutputKind.ConsoleApplication);
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008", "SSA008"]);
    }

    [Test]
    public async Task WindowsExe_PublicMembers_TreatedAsInternal()
    {
        var diagnostics = await GetDiagnostics(publicApiSource, conventions: true, OutputKind.WindowsApplication);
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008", "SSA008"]);
    }

    [Test]
    public async Task TestProject_PublicMembers_TreatedAsInternal()
    {
        // A test project that builds as a library, as VSTest ones do. Test methods are
        // public for the runner, and their parameters are often named `json` or `url`.
        var diagnostics = await GetDiagnostics(
            publicApiSource,
            conventions: true,
            buildProperties: new()
            {
                ["build_property.IsTestProject"] = "true"
            });
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008", "SSA008"]);
    }

    [Test]
    public async Task PublicApiFalse_PublicMembers_TreatedAsInternal()
    {
        // An MSBuild task, an analyzer or a plugin: a host loads it, nothing compiles
        // against it.
        var diagnostics = await GetDiagnostics(
            publicApiSource,
            conventions: true,
            buildProperties: new()
            {
                ["build_property.StringSyntaxAnalyzer_PublicApi"] = "false"
            });
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008", "SSA008"]);
    }

    [Test]
    public async Task PublicApiTrue_Exe_KeepsPublicMembers()
    {
        // A host exe its plugins compile against opts back in.
        var diagnostics = await GetDiagnostics(
            publicApiSource,
            conventions: true,
            OutputKind.ConsoleApplication,
            new()
            {
                ["build_property.StringSyntaxAnalyzer_PublicApi"] = "True"
            });
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA010", "SSA010"]);
    }

    [Test]
    public async Task PublicApiTrue_TestProject_KeepsPublicMembers()
    {
        var diagnostics = await GetDiagnostics(
            publicApiSource,
            conventions: true,
            buildProperties: new()
            {
                ["build_property.IsTestProject"] = "true",
                ["build_property.StringSyntaxAnalyzer_PublicApi"] = "true"
            });
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA010", "SSA010"]);
    }

    [Test]
    public async Task UnsetBuildProperties_Library_KeepsPublicMembers()
    {
        // MSBuild passes a property the project never set as an empty value.
        var diagnostics = await GetDiagnostics(
            publicApiSource,
            conventions: true,
            buildProperties: new()
            {
                ["build_property.IsTestProject"] = "",
                ["build_property.StringSyntaxAnalyzer_PublicApi"] = ""
            });
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA010", "SSA010"]);
    }

    [Test]
    public async Task UnsetPublicApi_Exe_TreatedAsInternal()
    {
        var diagnostics = await GetDiagnostics(
            publicApiSource,
            conventions: true,
            OutputKind.ConsoleApplication,
            new()
            {
                ["build_property.IsTestProject"] = "false",
                ["build_property.StringSyntaxAnalyzer_PublicApi"] = ""
            });
        await Assert.That(diagnostics.Select(_ => _.Id)).IsEquivalentTo(["SSA008", "SSA008"]);
    }

    [Test]
    public async Task Exe_WithoutConventions_NoDiagnostics()
    {
        // Treating members as internal changes nothing until a name tags something.
        var diagnostics = await GetDiagnostics(publicApiSource, conventions: false, OutputKind.ConsoleApplication);
        await Assert.That(diagnostics.Length).IsEqualTo(0);
    }

    static Task<ImmutableArray<Diagnostic>> GetDiagnostics(
        string source,
        bool conventions,
        OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary,
        Dictionary<string, string>? buildProperties = null)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);

        var baseCompilation = CSharpCompilation.Create(
            "Tests",
            [syntaxTree],
            TrustedPlatformReferences.All,
            new(outputKind));

        CSharpGeneratorDriver
            .Create(new SyntaxConstantsGenerator())
            .RunGeneratorsAndUpdateCompilation(baseCompilation, out var compilation, out _);

        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (conventions)
        {
            dict["stringsyntax.name_conventions"] = "enabled";
        }

        if (buildProperties is not null)
        {
            foreach (var (key, value) in buildProperties)
            {
                dict[key] = value;
            }
        }

        var options = new AnalyzerOptions(
            additionalFiles: [],
            optionsProvider: new TestConfigOptionsProvider(dict));

        return compilation
            .WithAnalyzers([new MismatchAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync();
    }
}
