[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddStringSyntaxCodeFixProvider))]
[Shared]
public class AddStringSyntaxCodeFixProvider : CodeFixProvider
{
    // Kept in sync with MismatchAnalyzer. Duplicated instead of shared to keep
    // the analyzer project free of a back-reference from the codefix project.
    const string valueKey = "StringSyntaxValue";
    const string exposedKey = "Exposed";
    const string missingSourceFormatId = "SSA002";
    const string droppedFormatId = "SSA003";
    const string equalityMissingFormatId = "SSA005";
    const string redundantStringSyntaxId = "SSA007";
    const string missingReturnAnnotationId = "SSA009";
    const string taggedOnlyByNameId = "SSA010";
    const string ambiguousShortcutId = "SSA012";

    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        missingSourceFormatId,
        droppedFormatId,
        equalityMissingFormatId,
        redundantStringSyntaxId,
        missingReturnAnnotationId,
        taggedOnlyByNameId,
        ambiguousShortcutId
    ];

    public override FixAllProvider GetFixAllProvider() =>
        WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var compilation = await context.Document.Project
            .GetCompilationAsync(context.CancellationToken)
            .ConfigureAwait(false);
        var generatedUsings = HasGeneratedUsings(compilation);

        foreach (var diagnostic in context.Diagnostics)
        {
            if (diagnostic.Id == redundantStringSyntaxId)
            {
                await ShortcutReplacer.RegisterAsync(context, diagnostic).ConfigureAwait(false);
                continue;
            }

            if (diagnostic.Id == ambiguousShortcutId)
            {
                await ShortcutExpander.RegisterAsync(context, diagnostic, generatedUsings).ConfigureAwait(false);
                continue;
            }

            if (diagnostic.AdditionalLocations.Count == 0)
            {
                continue;
            }

            if (!diagnostic.Properties.TryGetValue(valueKey, out var value) ||
                value is null)
            {
                continue;
            }

            var declarationLocation = diagnostic.AdditionalLocations[0];
            if (!declarationLocation.IsInSource)
            {
                continue;
            }

            var declarationTree = declarationLocation.SourceTree;
            if (declarationTree is null)
            {
                continue;
            }

            var declarationRoot = await declarationTree
                .GetRootAsync(context.CancellationToken)
                .ConfigureAwait(false);
            var declarationNode = declarationRoot.FindNode(declarationLocation.SourceSpan);

            var host = AttributeHost.Find(declarationNode);
            if (host is null)
            {
                continue;
            }

            // Normalize each raw value to its canonical PascalCase form (e.g. `"html"`
            // → `"Html"`) so downstream `IsKnown`/shortcut/`Syntax.X` lookups succeed
            // for case-insensitive variants. Unknown values pass through unchanged so
            // custom format strings still emit as literals.
            var values = value
                .Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(_ =>
                {
                    if (KnownSyntaxConstants.TryGetCanonical(_, out var canonical))
                    {
                        return canonical;
                    }

                    return _;
                })
                .ToArray();

            // Other tools read [StringSyntax] but not a shortcut. SSA010 is about what
            // they read, and a declaration the analyzer marked exposed is one they read,
            // so neither fix writes a shortcut.
            var allowShortcut = diagnostic.Id != taggedOnlyByNameId &&
                                !diagnostic.Properties.ContainsKey(exposedKey);

            // For a union source (multiple values), offer one fix per option — and, when
            // the host can carry UnionSyntax (property/field/parameter), an additional
            // "matching union" fix that emits all options. Method/return and local
            // language-comment hosts can't express a union, so we only surface the
            // per-value fixes there.
            if (values.Length > 1 && AttributeHost.CanHostUnion(host))
            {
                var (unionTitle, unionKey) = BuildUnionFixMetadata(host, values, generatedUsings);
                context.RegisterCodeFix(
                    CodeAction.Create(
                        unionTitle,
                        cancel => AddAttributeAsync(
                            context.Document.Project.Solution,
                            declarationLocation,
                            values,
                            cancel),
                        equivalenceKey: unionKey),
                    diagnostic);
            }

            var model = compilation?.GetSemanticModel(declarationTree);
            foreach (var singleValue in values)
            {
                var useShortcut = allowShortcut && CanUseShortcut(model, host, singleValue);
                var (title, equivalenceKey) = BuildFixMetadata(host, singleValue, generatedUsings, useShortcut);
                context.RegisterCodeFix(
                    CodeAction.Create(
                        title,
                        cancel => AddAttributeAsync(
                            context.Document.Project.Solution,
                            declarationLocation,
                            [singleValue],
                            cancel,
                            allowShortcut),
                        equivalenceKey: equivalenceKey),
                    diagnostic);
            }
        }
    }

    static async Task<Solution> AddAttributeAsync(
        Solution solution,
        Location location,
        string[] values,
        Cancel cancel,
        bool allowShortcut = true)
    {
        var document = solution.GetDocument(location.SourceTree);
        if (document is null)
        {
            return solution;
        }

        var root = await document
            .GetSyntaxRootAsync(cancel)
            .ConfigureAwait(false);
        if (root is null)
        {
            return solution;
        }

        var declarationNode = root.FindNode(location.SourceSpan);
        var targetNode = AttributeHost.Find(declarationNode);
        if (targetNode is null)
        {
            return solution;
        }

        var compilation = await document.Project.GetCompilationAsync(cancel).ConfigureAwait(false);
        var generatedUsings = HasGeneratedUsings(compilation);
        var model = await document.GetSemanticModelAsync(cancel).ConfigureAwait(false);

        SyntaxNode? newTargetNode;
        if (targetNode is LocalDeclarationStatementSyntax localHost)
        {
            newTargetNode = AttributeNodeBuilder.AddLanguageCommentToLocal(localHost, values);
        }
        else if (values.Length > 1)
        {
            // Both UnionSyntax and ReturnSyntax come from the generated namespace, so
            // without the global usings they need qualifying — and `Syntax.X` with them.
            var attributeName = Qualify(
                AttributeHost.IsMethod(targetNode) ? "ReturnSyntax" : "UnionSyntax",
                generatedUsings);
            newTargetNode = AttributeNodeBuilder.AddUnionSyntax(
                targetNode,
                values,
                attributeName,
                generatedUsings);
        }
        else if (allowShortcut && CanUseShortcut(model, targetNode, values[0]))
        {
            // Shortcut attributes (`[Html]`, `[Regex]`, ...) are source-generated
            // into the consumer's compilation when they opt in with
            // `StringSyntaxAnalyzer_EmitShortcutAttributes=true`. When available,
            // prefer them — they are what the user configured the project to use.
            newTargetNode = AttributeNodeBuilder.AddParameterless(targetNode, values[0]);
        }
        else
        {
            // `StringSyntax` is the one name that resolves without the generated usings,
            // via the consumer's own `using System.Diagnostics.CodeAnalysis;`.
            var attributeName = AttributeHost.IsMethod(targetNode)
                ? Qualify("ReturnSyntax", generatedUsings)
                : SingleValueAttributeName(generatedUsings);
            // Emit `Syntax.X` only when the short alias is available — the `Syntax`
            // class lives in the StringSyntaxAttributeAnalyzer namespace, which the
            // generator's global usings bring into scope alongside the alias. When
            // the consumer has opted out of globals, fall back to a literal so the
            // output compiles without a manual using directive.
            var useConstant = generatedUsings && KnownSyntaxConstants.IsKnown(values[0]);
            newTargetNode = AttributeNodeBuilder.AddStringSyntax(targetNode, values[0], attributeName, useConstant);
        }

        if (newTargetNode is null)
        {
            return solution;
        }

        var newRoot = root.ReplaceNode(targetNode, newTargetNode);
        var newDocument = document.WithSyntaxRoot(newRoot);

        // Deliberately no ImportAdder / Simplifier pass. The attribute is inserted as the
        // short name `StringSyntax` and resolves via whatever using (file-local or
        // `global using`) the consumer already has. Adding an explicit using here was
        // fighting with Rider/VS "remove unnecessary usings" cleanup when a global using
        // was in scope — each successive fix left behind a blank line of trivia where the
        // redundant local using had been.
        newDocument = await Formatter
            .FormatAsync(newDocument, Formatter.Annotation, cancellationToken: cancel)
            .ConfigureAwait(false);

        return newDocument.Project.Solution;
    }

    static (string Title, string EquivalenceKey) BuildFixMetadata(
        SyntaxNode? host,
        string value,
        bool generatedUsings,
        bool useShortcut = false)
    {
        var description = host is null ? "declaration" : HostDescription.Describe(host);
        // The shortcut shares the long form's key. Which one a declaration gets depends on
        // whether other assemblies see it, so Fix All started from either form writes
        // the right one on each declaration instead of skipping the other kind.
        if (useShortcut)
        {
            return (
                $"Add [{value}] to {description}",
                $"AddSyntax:{value}");
        }

        var argument = FormatArgument(value, generatedUsings);
        return host switch
        {
            LocalDeclarationStatementSyntax => (
                $"Add //language={AttributeNodeBuilder.ToRiderToken(value)} to {description}",
                $"AddLanguageComment:{value}"),
            _ when AttributeHost.IsMethod(host) => (
                $"Add [ReturnSyntax({argument})] to {description}",
                $"AddReturnSyntax:{value}"),
            _ => (
                $"Add [{SingleValueAttributeName(generatedUsings)}({argument})] to {description}",
                $"AddSyntax:{value}")
        };
    }

    static (string Title, string EquivalenceKey) BuildUnionFixMetadata(
        SyntaxNode? host,
        string[] values,
        bool generatedUsings)
    {
        var description = host is null ? "declaration" : HostDescription.Describe(host);
        if (host is LocalDeclarationStatementSyntax)
        {
            var token = string.Join('|', values.Select(AttributeNodeBuilder.ToRiderToken));
            return (
                $"Add //language={token} to {description}",
                $"AddLanguageCommentUnion:{string.Join('|', values)}");
        }

        var argumentList = string.Join(", ", values.Select(_ => FormatArgument(_, generatedUsings)));
        var attributeName = AttributeHost.IsMethod(host) ? "ReturnSyntax" : "UnionSyntax";
        return (
            $"Add [{attributeName}({argumentList})] to {description}",
            $"Add{attributeName}:{string.Join('|', values)}");
    }

    // Known values surface as `Syntax.X` so the user gets a named constant rather than a
    // bare string literal; unknown values (e.g. "custom-format") fall back to a literal,
    // and so does everything once the generated usings are gone — the `Syntax` class is
    // no more in scope than the attributes are. Titles mirror what the fix writes.
    static string FormatArgument(string value, bool generatedUsings)
    {
        if (generatedUsings)
        {
            return AttributeNodeBuilder.FormatArgument(value);
        }

        return $"\"{value}\"";
    }

    // A shortcut attribute like `[Html]` is usable when:
    //   - the consumer opted in, so the generator emitted the type (detected by
    //     looking up `StringSyntaxAttributeAnalyzer.<Name>Attribute` in the
    //     compilation);
    //   - the host can carry an attribute whose target is Field/Property/Parameter
    //     (the shortcut's AttributeUsage doesn't include methods or return values);
    //   - the value is a known constant (shortcuts are only generated for those);
    //   - `[Name]` binds to the shortcut at the host. In a file that also imports an
    //     attribute class of the same name, System.Text.Json.Serialization's abstract
    //     JsonAttribute say, it is ambiguous (CS0104), and under a using inside a
    //     namespace it binds that class instead. Bound speculatively, so the lookup is
    //     the compiler's own. MismatchAnalyzer's SSA007 makes the same check.
    static bool CanUseShortcut(SemanticModel? model, SyntaxNode? host, string value)
    {
        if (model is null)
        {
            return false;
        }

        if (host is null ||
            AttributeHost.IsMethod(host) ||
            host is LocalDeclarationStatementSyntax)
        {
            return false;
        }

        if (!KnownSyntaxConstants.IsKnown(value))
        {
            return false;
        }

        if (model.Compilation.GetTypeByMetadataName($"{AttributeNodeBuilder.GeneratedNamespace}.{value}Attribute") is null)
        {
            return false;
        }

        var bound = model.GetSpeculativeSymbolInfo(host.SpanStart, Attribute(IdentifierName(value))).Symbol;
        var type = bound switch
        {
            IMethodSymbol constructor => constructor.ContainingType,
            INamedTypeSymbol named => named,
            _ => null
        };
        return type?.Name == $"{value}Attribute";
    }

    internal static string SingleValueAttributeName(bool generatedUsings)
    {
        if (generatedUsings)
        {
            return "Syntax";
        }

        return "StringSyntax";
    }

    // Names from the generated namespace resolve unqualified only while the generator's
    // global usings are in scope.
    internal static string Qualify(string name, bool generatedUsings)
    {
        if (generatedUsings)
        {
            return name;
        }

        return $"{AttributeNodeBuilder.GeneratedNamespace}.{name}";
    }

    // The generator's `global using SyntaxAttribute = ...` alias doubles as the signal
    // that the rest of its global usings are in scope — including the one importing
    // UnionSyntax, ReturnSyntax and the `Syntax` constants. Without it the fix writes
    // `[StringSyntax("…")]` and qualifies anything from the generated namespace.
    static bool HasGeneratedUsings(Compilation? compilation)
    {
        if (compilation is null)
        {
            return false;
        }

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            foreach (var directive in root
                         .DescendantNodes(_ => _ is
                             CompilationUnitSyntax or
                             NamespaceDeclarationSyntax or
                             FileScopedNamespaceDeclarationSyntax)
                         .OfType<UsingDirectiveSyntax>())
            {
                if (directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) &&
                    directive.Alias?.Name.Identifier.ValueText == "SyntaxAttribute")
                {
                    return true;
                }
            }
        }

        return false;
    }
}
