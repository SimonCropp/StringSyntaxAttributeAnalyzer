[DiagnosticAnalyzer(LanguageNames.CSharp)]
public class MismatchAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        Rules.All;

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(start =>
        {
            // Stay dormant when the consumer has no StringSyntaxAttribute at all: nothing
            // can be annotated, so nothing can mismatch. Only the type's *presence*
            // matters — annotations themselves are matched by name and namespace rather
            // than against this symbol, because a polyfilled StringSyntaxAttribute is a
            // distinct symbol in every assembly that declares one, and this package's own
            // generator emits one per consumer. See SyntaxAttributeExtensions.IsStringSyntax.
            if (start.Compilation
                    .GetTypeByMetadataName("System.Diagnostics.CodeAnalysis.StringSyntaxAttribute") is null)
            {
                return;
            }

            // Shortcut attributes present in this compilation (empty unless the consumer
            // opted in with `StringSyntaxAnalyzer_EmitShortcutAttributes=true`). Used by
            // SSA007 to offer `[Html]` in place of `[StringSyntax("Html")]`. Keyed by
            // first-char-folded value so `"html"` also resolves to `Html`, matching the
            // case folding used elsewhere (SyntaxValueMatcher, KnownSyntaxConstants),
            // and so `"*"` resolves to `Any`.
            var availableShortcuts = SyntaxAttributeExtensions.ShortcutAttributeNames
                .Where(_ => start.Compilation
                    .GetTypeByMetadataName($"{SyntaxAttributeExtensions.ShortcutAttributeNamespace}.{_}Attribute") is not null)
                .ToImmutableDictionary(_ => SyntaxAttributeExtensions.ShortcutValue(_).FoldShortcutKey(), _ => _);

            var suppression = new NamespaceSuppression(start.Options);
            var conventions = new NameConventionsOption(start.Options);
            var publicApi = new PublicApiOption(start.Compilation, start.Options);
            var linqFlow = new LinqFlow();

            start.RegisterOperationAction(
                _ => AnalyzeArgument(_, suppression, conventions, publicApi, linqFlow),
                OperationKind.Argument);
            start.RegisterOperationAction(
                _ => AnalyzeSimpleAssignment(_, suppression, conventions, publicApi, linqFlow),
                OperationKind.SimpleAssignment);
            start.RegisterOperationAction(
                _ => AnalyzePropertyInitializer(_, suppression, conventions, publicApi, linqFlow),
                OperationKind.PropertyInitializer);
            start.RegisterOperationAction(
                _ => AnalyzeFieldInitializer(_, suppression, conventions, publicApi, linqFlow),
                OperationKind.FieldInitializer);
            start.RegisterOperationAction(
                _ => AnalyzeVariableDeclarator(_, suppression, conventions, publicApi, linqFlow),
                OperationKind.VariableDeclarator);
            start.RegisterOperationAction(
                _ => AnalyzeBinaryOperator(_, suppression, conventions, publicApi, linqFlow),
                OperationKind.BinaryOperator);
            start.RegisterOperationAction(
                _ => AnalyzeLoop(_, linqFlow),
                OperationKind.Loop);
            start.RegisterSymbolAction(
                AnalyzeSymbolForSingletonUnion,
                SymbolKind.Parameter,
                SymbolKind.Property,
                SymbolKind.Field);

            if (availableShortcuts.Count > 0)
            {
                start.RegisterSymbolAction(
                    _ => AnalyzeSymbolForRedundantStringSyntax(_, availableShortcuts, conventions, publicApi),
                    SymbolKind.Parameter,
                    SymbolKind.Property,
                    SymbolKind.Field,
                    SymbolKind.Method);

                // SSA012: a shortcut that is ambiguous where it is applied, because the
                // file also imports an attribute class of the same name. The generator
                // leaves a shortcut out where that would break code that compiles, but an
                // abstract class, like System.Text.Json.Serialization.JsonAttribute, never
                // compiled as an attribute, and a shortcut an upstream exposes cannot be
                // left out at all.
                start.RegisterSyntaxNodeAction(
                    AnalyzeAttributeForAmbiguousShortcut,
                    SyntaxKind.Attribute);
            }

            // SSA008: a name-convention match makes the symbol's StringSyntax (or
            // shortcut / single-value Return/Union) annotation redundant. Only fires
            // when the consumer opts in via `stringsyntax.name_conventions`, shortcuts
            // included: without it a name implies nothing, and deleting the annotation
            // would leave the symbol untagged. Methods
            // and return values are excluded by design — the convention applies to
            // member/local *names* (a method name like `GetUrl` doesn't carry the
            // url through the return value).
            start.RegisterSymbolAction(
                _ => AnalyzeSymbolForRedundantByConvention(_, conventions, publicApi),
                SymbolKind.Parameter,
                SymbolKind.Property,
                SymbolKind.Field);

            // Locals can't be visited via SymbolAction, and `//language=` lives in
            // trivia rather than on the symbol — handle them via a syntax-node
            // walker over local declarations.
            start.RegisterSyntaxNodeAction(
                _ => AnalyzeLocalForRedundantByConvention(_, conventions),
                SyntaxKind.LocalDeclarationStatement);

            // SSA010: the other side of SSA008's line. A member another assembly can
            // see, tagged by its name alone, is tagged for this analyzer only.
            // PublicApiOption draws the line for both rules.
            start.RegisterSymbolAction(
                _ => AnalyzeSymbolForTaggedOnlyByName(_, conventions, publicApi),
                SymbolKind.Parameter,
                SymbolKind.Property,
                SymbolKind.Field);

            // SSA009: a member body whose returns resolve to a Present-tagged
            // source, but the member itself carries no return / property
            // annotation, is silently laundering the tag at the API boundary.
            // Drive this off operation blocks so we see every return statement
            // (expression-body included) and decide once per member. Local
            // functions get bucketed separately by ResolveContainingMethod
            // since Roslyn doesn't fire a separate block callback for them;
            // property getters fire as their own block with MethodKind.PropertyGet.
            start.RegisterOperationBlockAction(_ => AnalyzeBlockForMissingReturnAnnotation(_, publicApi, linqFlow));
        });
    }

    static void AnalyzeSymbolForRedundantStringSyntax(
        SymbolAnalysisContext context,
        ImmutableDictionary<string, string> availableShortcuts,
        NameConventionsOption conventions,
        PublicApiOption publicApi)
    {
        // An annotation SSA008 reports is left to it. SSA008's fix deletes it, so
        // offering to rewrite it as a shortcut too would ask for two fixes to one
        // attribute.
        TryGetConventionValue(context.Symbol, conventions, publicApi, context.CancellationToken, out var conventionValue);

        // On a member other assemblies call, [StringSyntax] is what their tools read
        // (IDE highlighting, the BCL and Roslyn analyzers), and none of them read a
        // shortcut. Rewriting it there would strip the annotation from every consumer
        // but this analyzer, so only [ReturnSyntax], which nothing else reads either, is
        // offered the shortcut.
        var exposed = publicApi.Exposes(context.Symbol);
        foreach (var attribute in context.Symbol.GetAttributes())
        {
            if (conventionValue is not null &&
                IsRedundantByConvention(attribute, conventionValue))
            {
                continue;
            }

            if (exposed &&
                attribute.IsStringSyntax())
            {
                continue;
            }

            TryReportRedundant(context, availableShortcuts, attribute);
        }

        // A `[StringSyntax("X")]` at `[return: ...]` position lives on return-value
        // attributes, not method-target attributes — sweep those too so SSA007 covers
        // the `[return: StringSyntax(...)]` case. `[ReturnSyntax("X")]` itself is
        // already covered by the method-target loop above.
        if (context.Symbol is IMethodSymbol method)
        {
            foreach (var attribute in method.GetReturnTypeAttributes())
            {
                TryReportRedundant(context, availableShortcuts, attribute);
            }
        }
    }

    static void TryReportRedundant(
        SymbolAnalysisContext context,
        ImmutableDictionary<string, string> availableShortcuts,
        AttributeData attribute)
    {
        string value;
        if (attribute.IsStringSyntax())
        {
            if (attribute.ConstructorArguments.Length == 0 ||
                attribute.ConstructorArguments[0].Value is not string s ||
                attribute.CarriesExtraArguments())
            {
                return;
            }

            value = s;
        }
        else if (attribute.IsNamed(SyntaxAttributeExtensions.ReturnSyntaxAttributeName))
        {
            // Only the single-value ReturnSyntax case maps to a shortcut. Multi-value
            // unions can't collapse to a single `[return: X]`.
            var options = attribute.ExtractUnionOptions();
            if (options.Length != 1)
            {
                return;
            }

            value = options[0];
        }
        else
        {
            return;
        }

        // First-char-folded lookup so `"html"` and `"Html"` both resolve to the
        // canonical `Html` shortcut. The canonical form is what we report in the
        // message and put in the properties bag, so the codefix emits `[Html]`.
        if (!availableShortcuts.TryGetValue(value.FoldShortcutKey(), out var canonical))
        {
            return;
        }

        if (attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken) is not { } syntax)
        {
            return;
        }

        // The shortcut has to bind to itself where the annotation is. In a file that also
        // imports an attribute class of the same name, System.Text.Json.Serialization's
        // abstract JsonAttribute say, `[Json]` is ambiguous (CS0104), and under a using
        // inside a namespace it binds that class instead.
        //
        // A symbol action is handed no semantic model. RS1030 objects to building one
        // because it would not be the model the driver analyzes the tree with, but under
        // the driver it is: CompilationWithAnalyzers gives the compilation a caching
        // SemanticModelProvider, which GetSemanticModel returns from. The call is also
        // reached only for an annotation SSA007 is about to report.
#pragma warning disable RS1030
        var model = context.Compilation.GetSemanticModel(syntax.SyntaxTree);
#pragma warning restore RS1030
        if (!ShortcutBindsAt(model, syntax.SpanStart, canonical))
        {
            return;
        }

        Rules.ReportRedundantShortcut(context, syntax.GetLocation(), canonical);
    }

    // Whether `[name]` written at the position would bind to the shortcut. Bound
    // speculatively, so every lookup rule is the compiler's own: usings inside a
    // namespace, aliases, types declared in the enclosing namespaces.
    static bool ShortcutBindsAt(SemanticModel model, int position, string name)
    {
        var bound = model.GetSpeculativeSymbolInfo(position, SyntaxFactory.Attribute(SyntaxFactory.IdentifierName(name))).Symbol;
        var type = bound switch
        {
            IMethodSymbol constructor => constructor.ContainingType,
            INamedTypeSymbol named => named,
            _ => null
        };
        return type is not null &&
               type.Name == $"{name}Attribute" &&
               (name != "Any" || type.IsInShortcutNamespace());
    }

    static void AnalyzeAttributeForAmbiguousShortcut(SyntaxNodeAnalysisContext context)
    {
        // A shortcut takes no arguments, so `[XmlAttribute("id")]` means another attribute.
        var attribute = (AttributeSyntax) context.Node;
        if (attribute.Name is not IdentifierNameSyntax identifier ||
            attribute.ArgumentList is {Arguments.Count: > 0})
        {
            return;
        }

        var written = identifier.Identifier.ValueText;
        var name = written;
        if (written.EndsWith("Attribute", StringComparison.Ordinal))
        {
            name = written.Substring(0, written.Length - "Attribute".Length);
        }

        if (!SyntaxAttributeExtensions.ShortcutAttributeNames.Contains(name))
        {
            return;
        }

        var info = context.SemanticModel.GetSymbolInfo(attribute, context.CancellationToken);
        if (info.Symbol is not null ||
            info.CandidateReason != CandidateReason.Ambiguous)
        {
            return;
        }

        // Only an ambiguity between the shortcut and another class of its own name, which
        // is all an import can cause. One between `XmlAttribute` and
        // `XmlAttributeAttribute` (CS1614) leaves which one was meant open.
        var typeName = $"{name}Attribute";
        var candidates = info.CandidateSymbols
            .Select(_ => _ switch
            {
                IMethodSymbol constructor => constructor.ContainingType,
                INamedTypeSymbol named => named,
                _ => null
            })
            .Distinct(SymbolEqualityComparer.Default)
            .OfType<INamedTypeSymbol>()
            .ToArray();
        if (candidates.Length < 2 ||
            candidates.Any(_ => _.Name != typeName) ||
            !candidates.Any(_ => _.IsInShortcutNamespace()))
        {
            return;
        }

        var other = candidates.First(_ => !_.IsInShortcutNamespace());
        var host = GetAttributeHost(context.SemanticModel, attribute, context.CancellationToken);
        Rules.ReportAmbiguousShortcut(context, attribute.GetLocation(), written, name, other, host);
    }

    // The declaration an attribute list sits on. A field's attributes apply to every
    // declarator, and the message names the first.
    static ISymbol? GetAttributeHost(SemanticModel model, AttributeSyntax attribute, Cancel cancel)
    {
        var declaration = attribute.Parent?.Parent;
        if (declaration is BaseFieldDeclarationSyntax field)
        {
            declaration = field.Declaration.Variables.FirstOrDefault();
        }

        if (declaration is null)
        {
            return null;
        }

        return model.GetDeclaredSymbol(declaration, cancel);
    }

    static void AnalyzeSymbolForRedundantByConvention(
        SymbolAnalysisContext context,
        NameConventionsOption conventions,
        PublicApiOption publicApi)
    {
        if (!TryGetConventionValue(context.Symbol, conventions, publicApi, context.CancellationToken, out var conventionValue))
        {
            return;
        }

        foreach (var attribute in context.Symbol.GetAttributes())
        {
            if (IsRedundantByConvention(attribute, conventionValue))
            {
                ReportRedundantByConvention(context, attribute, conventionValue);
            }
        }
    }

    static bool IsRedundantByConvention(AttributeData attribute, string conventionValue) =>
        TryGetSingleSyntaxValue(attribute, out var value) &&
        SyntaxValueMatcher.SingleValuesMatch(value, conventionValue);

    // The value a symbol's name implies, where SSA008 applies to the symbol: name
    // conventions are on for its tree, and it is a property, field or parameter
    // declared in source that no other assembly can see. Methods are excluded: a
    // method name like `GetUrl` says nothing about the return value.
    //
    // On a member another assembly can see, the annotation is not redundant. This
    // analyzer reads the name, but an IDE highlighting a literal at a call site, and
    // every other analyzer, read only [StringSyntax], so there the annotation is what
    // callers get. SSA010 asks for it on such a member instead. In an assembly nothing
    // compiles against (an exe, a test project, an MSBuild task) no member is visible
    // in that sense, whatever its accessibility: see PublicApiOption.
    static bool TryGetConventionValue(
        ISymbol symbol,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        Cancel cancel,
        [NotNullWhen(true)] out string? conventionValue)
    {
        conventionValue = null;
        if (symbol is IMethodSymbol ||
            publicApi.Exposes(symbol) ||
            !NameConventions.TryMatch(symbol, out var value))
        {
            return false;
        }

        // Per-tree opt-in is keyed off the symbol's declaration tree. If the symbol
        // has no syntax (metadata-only) there's nothing to fix anyway.
        var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (declaration is null ||
            !conventions.IsEnabled(declaration.SyntaxTree))
        {
            return false;
        }

        // Multi-declarator fields (`[StringSyntax("Uri")] string url, html;`)
        // share the attribute across all declarators. SSA008 would only fire for
        // the declarator whose name matches the attribute value, and removing
        // the shared attribute silently changes what the unflagged declarator
        // means. Skip, matching the multi-declarator-local policy in
        // AnalyzeLocalForRedundantByConvention.
        if (symbol is IFieldSymbol &&
            declaration.GetSyntax(cancel)
                is VariableDeclaratorSyntax
                {
                    Parent: VariableDeclarationSyntax
                    {
                        Variables.Count: > 1
                    }
                })
        {
            return false;
        }

        conventionValue = value;
        return true;
    }

    static void AnalyzeLocalForRedundantByConvention(
        SyntaxNodeAnalysisContext context,
        NameConventionsOption conventions)
    {
        if (!conventions.IsEnabled(context.Node.SyntaxTree))
        {
            return;
        }

        var declaration = (LocalDeclarationStatementSyntax) context.Node;

        // Multi-declarator locals share trivia and a single comment maps to all of
        // them — too risky to remove. Skip; SSA008 won't fire for those.
        if (declaration.Declaration.Variables.Count != 1)
        {
            return;
        }

        var variable = declaration.Declaration.Variables[0];
        if (context.SemanticModel.GetDeclaredSymbol(variable, context.CancellationToken)
                is not ILocalSymbol localSymbol ||
            !NameConventions.TryMatch(localSymbol, out var conventionValue) ||
            !LanguageCommentReader.TryRead(localSymbol, out var commentValue))
        {
            return;
        }

        if (!SyntaxValueMatcher.SingleValuesMatch(commentValue, conventionValue))
        {
            return;
        }

        // The fix removes the language comment; the location pinpoints the local
        // declaration so the codefix can locate it. The actual comment trivia is
        // resolved at fix time by re-running the trivia walk.
        Rules.ReportRedundantByConvention(
            context,
            declaration.GetLocation(),
            conventionValue,
            "LanguageComment",
            localSymbol);
    }

    // SSA010. A property, field or parameter another assembly can see, whose syntax
    // comes from its name alone, under name conventions. Callers' tools read only
    // [StringSyntax], so the fix writes it. Never in an assembly nothing compiles
    // against, which has no such callers.
    static void AnalyzeSymbolForTaggedOnlyByName(
        SymbolAnalysisContext context,
        NameConventionsOption conventions,
        PublicApiOption publicApi)
    {
        var symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared ||
            !publicApi.Exposes(symbol) ||
            !NameConventions.TryMatch(symbol, out var value))
        {
            return;
        }

        var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (declaration is null ||
            !conventions.IsEnabled(declaration.SyntaxTree))
        {
            return;
        }

        var node = declaration.GetSyntax(context.CancellationToken);

        // A record's positional property is declared by its parameter, which is
        // reported in its place: the attribute written there covers both.
        if (symbol is IPropertySymbol &&
            node is ParameterSyntax)
        {
            return;
        }

        // An attribute on a multi-declarator field (`public string url, html;`) would
        // tag every declarator, so there is no fix to offer. Same policy as SSA008.
        if (symbol is IFieldSymbol &&
            node is VariableDeclaratorSyntax
            {
                Parent: VariableDeclarationSyntax
                {
                    Variables.Count: > 1
                }
            })
        {
            return;
        }

        if (GetSyntaxFromAttributes(symbol.GetAttributes()).State != SyntaxState.NotPresent)
        {
            return;
        }

        Rules.ReportTaggedOnlyByName(context, symbol, value);
    }

    static void ReportRedundantByConvention(
        SymbolAnalysisContext context,
        AttributeData attribute,
        string conventionValue)
    {
        var location = attribute.ApplicationSyntaxReference?
            .GetSyntax(context.CancellationToken)
            .GetLocation();
        if (location is null)
        {
            return;
        }

        Rules.ReportRedundantByConvention(context, location, conventionValue, "Attribute");
    }

    // For SSA008 we only consider single-valued annotations. UnionSyntax with
    // multiple options can't be replaced by a single name convention without
    // dropping the other values.
    static bool TryGetSingleSyntaxValue(
        AttributeData attribute,
        [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (attribute.IsStringSyntax())
        {
            if (attribute.ConstructorArguments.Length > 0 &&
                attribute.ConstructorArguments[0].Value is string s &&
                !attribute.CarriesExtraArguments())
            {
                value = s;
                return true;
            }

            return false;
        }

        if (attribute.IsNamed(SyntaxAttributeExtensions.UnionSyntaxAttributeName) ||
            attribute.IsNamed(SyntaxAttributeExtensions.ReturnSyntaxAttributeName))
        {
            var options = attribute.ExtractUnionOptions();
            if (options.Length == 1)
            {
                value = options[0];
                return true;
            }

            return false;
        }

        if (attribute.TryMatchShortcutAttribute(out var shortcut))
        {
            value = shortcut;
            return true;
        }

        return false;
    }

    static void AnalyzeArgument(
        OperationAnalysisContext context,
        NamespaceSuppression suppression,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        var argument = (IArgumentOperation) context.Operation;
        var parameter = argument.Parameter;
        if (parameter is null ||
            IsLiteral(argument.Value))
        {
            return;
        }

        var conventionsEnabled = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);
        var targetInfo = GetSyntaxFromAttributes(parameter.GetAttributes());
        targetInfo = ApplyConvention(targetInfo, parameter, conventionsEnabled);
        if (IsInertTarget(parameter, targetInfo))
        {
            return;
        }

        var (sourceSymbol, sourceInfo) = GetSourceInfo(argument.Value, linqFlow, conventionsEnabled);
        Report(
            context,
            argument.Value.Syntax.GetLocation(),
            sourceSymbol,
            sourceInfo,
            parameter,
            targetInfo,
            suppression,
            publicApi,
            suppression.GetPatterns(context.Operation.Syntax.SyntaxTree));
    }

    static void AnalyzeSimpleAssignment(
        OperationAnalysisContext context,
        NamespaceSuppression suppression,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        var assignment = (ISimpleAssignmentOperation) context.Operation;
        if (IsLiteral(assignment.Value))
        {
            return;
        }

        var targetSymbol = GetSymbol(assignment.Target);
        if (targetSymbol is null)
        {
            // Anonymous-type member targets carry no attribute surface, but the
            // author can opt into validation by writing `//language=X` on the
            // member initializer — treat that comment as the target tag and run
            // the normal mismatch / missing-source checks.
            if (assignment.Target is IPropertyReferenceOperation
                {
                    Property: {ContainingType.IsAnonymousType: true} anonProperty
                } &&
                LanguageCommentReader.TryReadFromNode(assignment.Syntax, out var anonValue))
            {
                var anonInfo = BuildCommentInfo(anonValue);
                var conventionsEnabledAnon = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);
                var (anonSourceSymbol, anonSourceInfo) = GetSourceInfo(
                    assignment.Value, linqFlow, conventionsEnabledAnon);
                Report(
                    context,
                    assignment.Value.Syntax.GetLocation(),
                    anonSourceSymbol,
                    anonSourceInfo,
                    anonProperty,
                    anonInfo,
                    suppression,
                    publicApi,
                    suppression.GetPatterns(context.Operation.Syntax.SyntaxTree));
            }

            return;
        }

        var conventionsEnabled = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);
        var targetInfo = GetSyntax(targetSymbol, conventionsEnabled);
        if (IsInertTarget(targetSymbol, targetInfo))
        {
            return;
        }

        var (sourceSymbol, sourceInfo) = GetSourceInfo(assignment.Value, linqFlow, conventionsEnabled);
        Report(
            context,
            assignment.Value.Syntax.GetLocation(),
            sourceSymbol,
            sourceInfo,
            targetSymbol,
            targetInfo,
            suppression,
            publicApi,
            suppression.GetPatterns(context.Operation.Syntax.SyntaxTree));
    }

    // A local's `//language=` comment states what it holds, and the initializer is the
    // first thing that has to agree with it. No operation action covered this: the flow
    // rules see arguments, assignments and member initializers, and a declaration with an
    // initializer is none of those — so `// language=xml` above `var x = JsonProp;` was
    // silent while the same code split into a declaration and an assignment reported.
    //
    // Only runs when the comment exists. Without one the initializer *supplies* the
    // local's tag (see TryResolveLocalInitializer), so there is nothing to disagree with
    // and checking it would report every inferred local against itself.
    static void AnalyzeVariableDeclarator(
        OperationAnalysisContext context,
        NamespaceSuppression suppression,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        var declarator = (IVariableDeclaratorOperation) context.Operation;

        // The literal check goes before the comment read, which scans every comment in
        // the declaration statement and runs for every local with an initializer.
        if (declarator.Initializer?.Value is not { } initializer ||
            IsLiteral(initializer) ||
            !LanguageCommentReader.TryRead(declarator.Symbol, out _))
        {
            return;
        }

        var conventionsEnabled = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);
        var targetInfo = GetSyntax(declarator.Symbol, conventionsEnabled);
        if (IsInertTarget(declarator.Symbol, targetInfo))
        {
            return;
        }

        var (sourceSymbol, sourceInfo) = GetSourceInfo(initializer, linqFlow, conventionsEnabled);
        Report(
            context,
            initializer.Syntax.GetLocation(),
            sourceSymbol,
            sourceInfo,
            declarator.Symbol,
            targetInfo,
            suppression,
            publicApi,
            suppression.GetPatterns(context.Operation.Syntax.SyntaxTree));
    }

    static void AnalyzePropertyInitializer(
        OperationAnalysisContext context,
        NamespaceSuppression suppression,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        var init = (IPropertyInitializerOperation) context.Operation;
        if (IsLiteral(init.Value))
        {
            return;
        }

        var conventionsEnabled = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);
        var (sourceSymbol, sourceInfo) = GetSourceInfo(init.Value, linqFlow, conventionsEnabled);
        var patterns = suppression.GetPatterns(context.Operation.Syntax.SyntaxTree);
        foreach (var property in init.InitializedProperties)
        {
            // Anonymous-type properties can't host StringSyntax attributes —
            // firing SSA002/003 on `new { _.Tagged }` projections would be
            // unfixable. Tag propagation is handled on the read side via
            // GetSourceInfo/GetSymbol instead.
            if (property.ContainingType?.IsAnonymousType == true)
            {
                continue;
            }

            var targetInfo = GetSyntax(property, conventionsEnabled);
            Report(
                context,
                init.Value.Syntax.GetLocation(),
                sourceSymbol,
                sourceInfo,
                property,
                targetInfo,
                suppression,
                publicApi,
                patterns);
        }
    }

    static void AnalyzeFieldInitializer(
        OperationAnalysisContext context,
        NamespaceSuppression suppression,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        var init = (IFieldInitializerOperation) context.Operation;
        if (IsLiteral(init.Value))
        {
            return;
        }

        var conventionsEnabled = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);
        var (sourceSymbol, sourceInfo) = GetSourceInfo(init.Value, linqFlow, conventionsEnabled);
        var patterns = suppression.GetPatterns(context.Operation.Syntax.SyntaxTree);
        foreach (var field in init.InitializedFields)
        {
            var targetInfo = ApplyConvention(
                GetSyntaxFromAttributes(field.GetAttributes()),
                field,
                conventionsEnabled);
            Report(
                context,
                init.Value.Syntax.GetLocation(),
                sourceSymbol,
                sourceInfo,
                field,
                targetInfo,
                suppression,
                publicApi,
                patterns);
        }
    }

    static void AnalyzeSymbolForSingletonUnion(SymbolAnalysisContext context)
    {
        foreach (var attribute in context.Symbol.GetAttributes())
        {
            if (!attribute.IsNamed(SyntaxAttributeExtensions.UnionSyntaxAttributeName))
            {
                continue;
            }

            var options = attribute.ExtractUnionOptions();
            // Only the exact singleton case is redundant. Empty `[UnionSyntax()]`
            // is a different shape of user error — "has only one option" would
            // lie, and the codefix would emit `[StringSyntax("")]`, which is
            // worse than staying silent.
            if (options.Length != 1)
            {
                return;
            }

            var location = attribute.ApplicationSyntaxReference?
                .GetSyntax(context.CancellationToken)
                .GetLocation();
            if (location is null)
            {
                return;
            }

            Rules.ReportSingletonUnion(context, location, options[0]);
            return;
        }
    }

    // SSA009 — a member whose body returns a Present-tagged value but whose own
    // signature carries no [return: <Shortcut>] / [ReturnSyntax] / [Markdown]-style
    // annotation (or, for property getters, no [StringSyntax]-style attribute on
    // the property itself) is silently dropping the tag at the API boundary. The
    // diagnostic fires on the member identifier with the resolved tag in the
    // property bag, so the existing AddStringSyntaxCodeFixProvider path applies
    // the fix — `[ReturnSyntax]` for methods, `[StringSyntax]` (or shortcut) for
    // properties.
    //
    // Conservative firing rules to keep noise down:
    //   * Only ordinary methods / local functions / property getters (skip ctors,
    //     setters, lambdas, indexers).
    //   * Only scalar string-returning shapes: `string`, `Task<string>`,
    //     `ValueTask<string>`. Collection-element and IAsyncEnumerable shapes are
    //     deliberately out of scope for the first iteration.
    //   * Skip if the member already carries a tag — for methods that's a
    //     method-level attribute or `[return: ...]`; for properties that's a
    //     property-level attribute (the natural place for `[StringSyntax]` per its
    //     AttributeUsage).
    //   * Fire only when every return whose source we can resolve agrees on a
    //     single tag. A `NotPresent` source (known-untagged member) suppresses,
    //     since that's a within-body mismatch SSA001/002/003 already covers and
    //     adding a return tag would be wrong. `Unknown` sources (literals,
    //     opaque invocations) are silently tolerated — they don't contradict a
    //     tagged return.
    static void AnalyzeBlockForMissingReturnAnnotation(
        OperationBlockAnalysisContext blockContext,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        if (blockContext.OwningSymbol is not IMethodSymbol owner)
        {
            return;
        }

        if (owner.MethodKind is not (
            MethodKind.Ordinary or
            MethodKind.LocalFunction or
            MethodKind.PropertyGet))
        {
            return;
        }

        // Local functions don't get a separate block callback — they're nested
        // operations inside the enclosing method's block. Bucket returns by the
        // method symbol they actually belong to so a tagged local function
        // surfaces its own SSA009 even when the outer method has untagged returns.
        var perMethod = new Dictionary<IMethodSymbol, ReturnAccumulator>(SymbolEqualityComparer.Default);

        foreach (var rootOp in blockContext.OperationBlocks)
        {
            foreach (var op in rootOp.DescendantsAndSelf())
            {
                if (op is not IReturnOperation {ReturnedValue: { } returnedValue} returnOp)
                {
                    continue;
                }

                var containing = ResolveContainingMethod(returnOp, owner);

                if (!perMethod.TryGetValue(containing, out var acc))
                {
                    acc = new(FindReturnAnnotationHost(containing));
                    perMethod[containing] = acc;
                }

                // A method that can never be reported needs none of its returns
                // resolved. That is most of them: every lambda body is a return, and
                // most methods return something other than a string.
                if (acc.Host is null ||
                    acc.Contradicted)
                {
                    continue;
                }

                var (_, info) = GetSourceInfo(returnedValue, linqFlow, conventionsEnabled: false);
                if (info.State == SyntaxState.Present)
                {
                    acc.Collected.Add(info);
                }
                else if (info.State == SyntaxState.NotPresent)
                {
                    acc.Contradicted = true;
                }
            }
        }

        foreach (var acc in perMethod.Values)
        {
            if (acc.Host is null ||
                acc.Contradicted ||
                acc.Collected.Count == 0)
            {
                continue;
            }

            if (acc.Collected[0].Values.Length != 1)
            {
                continue;
            }

            var value = acc.Collected[0].Values[0];
            var allAgree = true;
            foreach (var info in acc.Collected)
            {
                if (info.Values.Length != 1 ||
                    info.Values[0] != value)
                {
                    allAgree = false;
                    break;
                }
            }

            if (!allAgree)
            {
                continue;
            }

            ReportMissingReturnAnnotation(blockContext, acc.Host, value, publicApi);
        }
    }

    // The symbol SSA009 would annotate for a method's returns, or null when it can never
    // report the method. None of this depends on what the method returns, so it is
    // decided once per method, before any of its returns is resolved.
    static ISymbol? FindReturnAnnotationHost(IMethodSymbol method)
    {
        // For property getters the attribute home is the IPropertySymbol —
        // `[StringSyntax]` lives on the property per its AttributeUsage, not
        // on the synthesized getter method. Indexers are out of scope: their
        // declaration syntax (IndexerDeclarationSyntax) has no plain
        // identifier to anchor the diagnostic on.
        ISymbol host;
        ITypeSymbol returnType;
        if (method.MethodKind == MethodKind.PropertyGet)
        {
            if (method.AssociatedSymbol is
                not IPropertySymbol {IsIndexer: false} property)
            {
                return null;
            }

            host = property;
            returnType = property.Type;
        }
        else if (method.MethodKind is
                 MethodKind.Ordinary or
                 MethodKind.LocalFunction)
        {
            host = method;
            returnType = method.ReturnType;
        }
        else
        {
            return null;
        }

        if (!returnType.IsTaggableScalar())
        {
            return null;
        }

        // Present or an explicit `[StringSyntax("*")]` (Any) both count as already
        // annotated — the author has stated the return syntax (or that any is
        // acceptable), so don't demand a return tag.
        if (GetSyntaxFromAttributes(host.GetAttributes()).State is
            SyntaxState.Present or
            SyntaxState.Any)
        {
            return null;
        }

        // `[return: ...]` only applies to methods/local functions — for
        // property getters the property's own attributes are authoritative.
        if (host is IMethodSymbol asMethod &&
            GetSyntaxFromAttributes(asMethod.GetReturnTypeAttributes()).State is
                SyntaxState.Present or
                SyntaxState.Any)
        {
            return null;
        }

        return host;
    }

    // Returns nested in a lambda, local function, or query clause belong to that
    // inner symbol, not the outer method's body. Walk operation parents until we
    // hit a function-like operation; if none, the return belongs to the outer.
    static IMethodSymbol ResolveContainingMethod(IOperation returnOp, IMethodSymbol outer)
    {
        for (var cur = returnOp.Parent; cur is not null; cur = cur.Parent)
        {
            if (cur is IAnonymousFunctionOperation anon)
            {
                return anon.Symbol;
            }

            if (cur is ILocalFunctionOperation local)
            {
                return local.Symbol;
            }
        }

        return outer;
    }

    sealed class ReturnAccumulator(ISymbol? host)
    {
        // What SSA009 would annotate; null when the method can never be reported.
        public ISymbol? Host { get; } = host;
        public List<SyntaxInfo> Collected { get; } = [];
        public bool Contradicted { get; set; }
    }

    static void ReportMissingReturnAnnotation(
        OperationBlockAnalysisContext context,
        ISymbol symbol,
        string value,
        PublicApiOption publicApi)
    {
        var declRef = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (declRef is null)
        {
            return;
        }

        var declSyntax = declRef.GetSyntax(context.CancellationToken);
        var identifierLocation = declSyntax switch
        {
            MethodDeclarationSyntax method => method.Identifier.GetLocation(),
            LocalFunctionStatementSyntax localFunction => localFunction.Identifier.GetLocation(),
            PropertyDeclarationSyntax property => property.Identifier.GetLocation(),
            _ => null
        };
        if (identifierLocation is null)
        {
            return;
        }

        // A property's fix would otherwise write a shortcut, which callers in other
        // assemblies cannot read. A method's fix never does, but the flag costs nothing.
        Rules.ReportMissingReturnAnnotation(
            context,
            identifierLocation,
            declSyntax.GetLocation(),
            symbol,
            value,
            publicApi.Exposes(symbol));
    }

    static void AnalyzeBinaryOperator(
        OperationAnalysisContext context,
        NamespaceSuppression suppression,
        NameConventionsOption conventions,
        PublicApiOption publicApi,
        LinqFlow linqFlow)
    {
        var binary = (IBinaryOperation) context.Operation;
        if (binary.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals) ||
            IsLiteral(binary.LeftOperand) ||
            IsLiteral(binary.RightOperand))
        {
            return;
        }

        var conventionsEnabled = conventions.IsEnabled(context.Operation.Syntax.SyntaxTree);

        // Unknown side (literal, concatenation, await) — suppress. Comparing to a literal
        // is common and fine; the analyzer can't infer intent from an opaque expression.
        // Method invocations are NotPresent (fixable via [ReturnSyntax]), and so are
        // locals that can host a `//language=` comment — both have a fix site, which is
        // the whole line between NotPresent and Unknown. An explicit `[StringSyntax("*")]`
        // wildcard (Any) likewise accepts any syntax, so a comparison against it can never
        // be a mismatch. Each side is checked as soon as it is resolved, so an opaque left
        // side never pays for resolving the right.
        var (leftSymbol, leftInfo) = GetSourceInfo(binary.LeftOperand, linqFlow, conventionsEnabled);
        if (leftInfo.State is SyntaxState.Unknown or SyntaxState.Any)
        {
            return;
        }

        var (rightSymbol, rightInfo) = GetSourceInfo(binary.RightOperand, linqFlow, conventionsEnabled);
        if (rightInfo.State is SyntaxState.Unknown or SyntaxState.Any)
        {
            return;
        }

        var suppressedNamespaces = suppression.GetPatterns(context.Operation.Syntax.SyntaxTree);

        if (leftInfo.State == SyntaxState.Present && rightInfo.State == SyntaxState.Present)
        {
            if (SyntaxValueMatcher.ValuesMatch(leftInfo.Values, rightInfo.Values))
            {
                return;
            }

            // Both sides have attributes, values differ — no codefix (picking which side
            // is wrong requires judgement, same reasoning as SSA001).
            Rules.ReportEqualityMismatch(
                context,
                binary.Syntax.GetLocation(),
                leftSymbol,
                leftInfo,
                rightSymbol,
                rightInfo);
            return;
        }

        // One side Present, the other NotPresent — fixable: add the present side's
        // StringSyntax value to the bare side's declaration. Suppress when the bare side
        // is an object/T slot or lives in a suppressed namespace (BCL etc.).
        if (leftInfo.State == SyntaxState.Present && rightInfo.State == SyntaxState.NotPresent)
        {
            if (rightSymbol!.GetTargetType().IsGenericValueSlot() ||
                AcceptsPlainText(leftInfo) ||
                suppression.Matches(rightSymbol, suppressedNamespaces) ||
                KnownUnannotatedAssemblies.Contains(rightSymbol) ||
                NameConventionMatches(rightSymbol, leftInfo.Values))
            {
                return;
            }

            Rules.ReportEqualityMissing(
                context,
                binary.Syntax.GetLocation(),
                attributedSymbol: leftSymbol,
                attributedInfo: leftInfo,
                bareSymbol: rightSymbol,
                bareExposed: publicApi.Exposes(rightSymbol));
        }
        else if (rightInfo.State == SyntaxState.Present &&
                 leftInfo.State == SyntaxState.NotPresent)
        {
            if (leftSymbol!.GetTargetType().IsGenericValueSlot() ||
                AcceptsPlainText(rightInfo) ||
                suppression.Matches(leftSymbol, suppressedNamespaces) ||
                KnownUnannotatedAssemblies.Contains(leftSymbol) ||
                NameConventionMatches(leftSymbol, rightInfo.Values))
            {
                return;
            }

            Rules.ReportEqualityMissing(
                context,
                binary.Syntax.GetLocation(),
                attributedSymbol: rightSymbol,
                attributedInfo: rightInfo,
                bareSymbol: leftSymbol,
                bareExposed: publicApi.Exposes(leftSymbol));
        }
    }

    static ISymbol? GetSymbol(IOperation operation)
    {
        operation = operation.UnwrapConversions();
        var symbol = operation switch
        {
            // Anonymous-type properties can't host StringSyntax attributes, so a
            // read of one carries no usable metadata. Return null so GetSyntax
            // maps it to Unknown and SSA002/003 don't fire on values read from
            // `.Select(_ => new { _.Tagged })` projections.
            IPropertyReferenceOperation {Property.ContainingType.IsAnonymousType: true} => null,
            IPropertyReferenceOperation prop => prop.Property,
            IFieldReferenceOperation field => field.Field.ResolveBackingField(),
            IParameterReferenceOperation param => param.Parameter.ResolveAccessorValue(),
            IInvocationOperation invocation => invocation.TargetMethod,
            ILocalReferenceOperation local => local.Local,
            _ => null
        };

        // A member declared as `T`, or as a Task/ValueTask of one, can't be usefully
        // attributed — the annotation would apply to every substitution rather than the
        // string one at this call site, so the fix would change the wrong thing. Mapping
        // to null makes GetSyntax read Unknown, which keeps SSA002/SSA003 quiet. Applied
        // after the switch so it covers properties, fields, parameters and returns alike;
        // it used to guard only a method returning a bare `T`.
        if (symbol is not null &&
            symbol.IsGenericValueSource())
        {
            return null;
        }

        return symbol;
    }

    static SyntaxInfo GetSyntax(ISymbol? symbol, bool conventionsEnabled)
    {
        if (symbol is null)
        {
            return SyntaxInfo.Unknown;
        }

        // Locals can't carry attributes in C#. Instead we honour the JetBrains / Rider
        // `//language=<name>` comment convention on the declaration (or inline before
        // the initializer): an annotated local is Present, an unannotated local falls
        // through to NotPresent so SSA002 fires with a codefix that inserts the comment.
        // Doc: https://www.jetbrains.com/help/rider/Language_Injections.html
        if (symbol is ILocalSymbol local)
        {
            if (LanguageCommentReader.TryRead(local, out var comment))
            {
                if (comment.IndexOf('|') >= 0)
                {
                    return SyntaxInfo.PresentUnion(
                        [.. comment.Split('|', StringSplitOptions.RemoveEmptyEntries)]);
                }

                return SyntaxInfo.Present(comment);
            }

            if (conventionsEnabled && NameConventions.TryMatch(local, out var conventionValue))
            {
                return SyntaxInfo.Present(conventionValue);
            }

            // `out var x`, `is string s`, `foreach (var x in ...)` and other
            // pattern/designation locals aren't declared via a LocalDeclarationStatement,
            // so there's no place for the codefix to attach `// language=<name>`. Treat
            // them as Unknown rather than NotPresent — same reasoning as invocation
            // results: the source isn't attributable, so SSA002 would be an unfixable
            // warning. Only keep NotPresent for locals that can actually host the fix.
            if (!local.CanHostLanguageComment())
            {
                return SyntaxInfo.Unknown;
            }

            return SyntaxInfo.NotPresent;
        }

        var info = GetSyntaxFromAttributes(symbol.GetAttributes());
        // Present and Any are both authoritative author intent — return immediately so
        // neither the method-return fallback, the record-parameter fallback, nor name-
        // convention promotion can override an explicit `[StringSyntax("*")]`.
        if (info.State is SyntaxState.Present or SyntaxState.Any)
        {
            return info;
        }

        // `[return: Json]` (and other shortcut attributes) lives on the method's return
        // value, not the method symbol — `IMethodSymbol.GetAttributes()` won't surface it.
        // Check `GetReturnTypeAttributes()` as a fallback so `[return: Json]` is treated
        // the same as `[ReturnSyntax(Syntax.Json)]`.
        if (symbol is IMethodSymbol method)
        {
            var returnInfo = GetSyntaxFromAttributes(method.GetReturnTypeAttributes());
            if (returnInfo.State is SyntaxState.Present or SyntaxState.Any)
            {
                return returnInfo;
            }

            // `ReturnSyntaxAttribute` targets Method | Delegate, and on a delegate
            // declaration the default target is the delegate *type* — so the annotation
            // never lands on the Invoke method an invocation resolves to. Read it off
            // the containing type, otherwise `[ReturnSyntax(Syntax.Json)] delegate string
            // Producer();` is invisible at the call site and the codefix that writes it
            // never clears its own diagnostic.
            if (method is {MethodKind: MethodKind.DelegateInvoke, ContainingType: { } delegateType})
            {
                var delegateInfo = GetSyntaxFromAttributes(delegateType.GetAttributes());
                if (delegateInfo.State is SyntaxState.Present or SyntaxState.Any)
                {
                    return delegateInfo;
                }
            }
        }

        // Records: a primary-constructor parameter with [StringSyntax] doesn't
        // propagate the attribute to the synthesized property (the default
        // attribute target for such parameters is the parameter itself). Treat
        // the parameter's attribute as also applying to the generated property.
        if (symbol is IPropertySymbol property &&
            property.FindPrimaryConstructorParameter() is { } parameter)
        {
            var paramInfo = GetSyntaxFromAttributes(parameter.GetAttributes());
            if (paramInfo.State == SyntaxState.Present)
            {
                return paramInfo;
            }

            info = paramInfo;
        }

        return ApplyConvention(info, symbol, conventionsEnabled);
    }

    // Promote NotPresent → Present(value) when the symbol's name matches a known
    // convention and the consumer has opted in. Convention-promotion overrides
    // the KnownUnannotatedAssemblies short-circuit further down — a Present
    // state never trips that path.
    static SyntaxInfo ApplyConvention(SyntaxInfo info, ISymbol symbol, bool conventionsEnabled)
    {
        if (!conventionsEnabled || info.State != SyntaxState.NotPresent)
        {
            return info;
        }

        if (symbol is IMethodSymbol)
        {
            return info;
        }

        if (NameConventions.TryMatch(symbol, out var value))
        {
            return SyntaxInfo.Present(value);
        }

        return info;
    }

    static SyntaxInfo GetSyntaxFromAttributes(ImmutableArray<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.IsStringSyntax())
            {
                if (attribute.ConstructorArguments.Length > 0 &&
                    attribute.ConstructorArguments[0].Value is string s)
                {
                    return SyntaxInfo.Present(s);
                }

                return new(SyntaxState.Present, []);
            }

            if (attribute.IsNamed(SyntaxAttributeExtensions.UnionSyntaxAttributeName))
            {
                var values = attribute.ExtractUnionOptions();
                return SyntaxInfo.PresentUnion(values);
            }

            if (attribute.IsNamed(SyntaxAttributeExtensions.ReturnSyntaxAttributeName))
            {
                var values = attribute.ExtractUnionOptions();
                if (values.Length == 1)
                {
                    return SyntaxInfo.Present(values[0]);
                }

                return SyntaxInfo.PresentUnion(values);
            }

            if (attribute.TryMatchShortcutAttribute(out var shortcutValue))
            {
                return SyntaxInfo.Present(shortcutValue);
            }
        }

        return SyntaxInfo.NotPresent;
    }

    static void Report(
        OperationAnalysisContext context,
        Location location,
        ISymbol? sourceSymbol,
        SyntaxInfo source,
        ISymbol targetSymbol,
        SyntaxInfo target,
        NamespaceSuppression suppression,
        PublicApiOption publicApi,
        string[] suppressedNamespaces)
    {
        // An Unknown side has nothing to compare, and a `[StringSyntax("*")]` wildcard on
        // either side accepts any syntax — no mismatch (SSA001), no missing source
        // (SSA002), no dropped format (SSA003). IsInertTarget covers the target side.
        if (source.State is SyntaxState.Unknown or SyntaxState.Any ||
            IsInertTarget(targetSymbol, target))
        {
            return;
        }

        if (source.State == SyntaxState.Present &&
            target.State == SyntaxState.Present)
        {
            if (!SyntaxValueMatcher.ValuesMatch(source.Values, target.Values))
            {
                Rules.ReportMismatch(context, location, sourceSymbol, source, targetSymbol, target);
            }

            return;
        }

        if (source.State == SyntaxState.NotPresent &&
            target.State == SyntaxState.Present)
        {
            // Source in a suppressed namespace (BCL etc.) can't be annotated by the
            // consumer — skip rather than surfacing an unfixable SSA002. Mirrors the
            // target-side check on the SSA003 branch below. Same reasoning for
            // assemblies the generator confirmed have zero [StringSyntax] anywhere
            // (third-party libs that haven't adopted the attribute).
            if (suppression.Matches(sourceSymbol, suppressedNamespaces) ||
                KnownUnannotatedAssemblies.Contains(sourceSymbol))
            {
                return;
            }

            // A source whose name already implies the target's syntax (e.g. parameter
            // `html` flowing into `[StringSyntax("Html")]`) is self-documenting — the
            // analyzer suppresses the diagnostic regardless of whether the consumer
            // opted in to `name_conventions`, since asking them to add the attribute
            // would just produce an annotation SSA008 would then flag as redundant.
            if (NameConventionMatches(sourceSymbol, target.Values))
            {
                return;
            }

            if (AcceptsPlainText(target))
            {
                return;
            }

            // Fix site is the source symbol's declaration: add [StringSyntax] to a
            // field/property/parameter, or [ReturnSyntax] to a method.
            Rules.ReportMissingSource(context, location, sourceSymbol, targetSymbol, target, publicApi.Exposes(sourceSymbol));
            return;
        }

        if (source.State == SyntaxState.Present &&
            target.State == SyntaxState.NotPresent)
        {
            // SSA003: the target can't be fixed if it's in a namespace the user can't
            // edit (BCL by default), or in an assembly the generator confirmed has
            // no [StringSyntax] annotations at all.
            if (suppression.Matches(targetSymbol, suppressedNamespaces) ||
                KnownUnannotatedAssemblies.Contains(targetSymbol))
            {
                return;
            }

            // Target whose name matches the source's syntax convention (e.g. source
            // `[Html]` → parameter named `html`) is treated as self-annotating. See
            // NameConventionMatches; same rationale as the SSA002 branch above.
            if (NameConventionMatches(targetSymbol, source.Values))
            {
                return;
            }

            // Fix site is the target symbol's declaration (add StringSyntax matching source).
            Rules.ReportDropped(context, location, sourceSymbol, targetSymbol, source, publicApi.Exposes(targetSymbol));
        }
    }

    // The target half of Report's early exits: a target nothing flowing into it can be
    // reported against. Unknown has nothing to compare and Any accepts every syntax. An
    // untagged object/T/params object[] slot (log methods, collections, println,
    // ToString-ers) takes strings as plain values, so a source's syntax isn't being
    // meaningfully "dropped" there. The flow rules ask this before resolving the source,
    // which is the expensive half, so `list.Add(x)` never resolves `x`.
    static bool IsInertTarget(ISymbol targetSymbol, SyntaxInfo target) =>
        target.State is SyntaxState.Unknown or SyntaxState.Any ||
        (target.State == SyntaxState.NotPresent &&
         targetSymbol.GetTargetType().IsGenericValueSlot());

    // A literal resolves to no symbol, so GetSourceInfo reads it as Unknown and nothing
    // can be reported. `null`, `0`, `""` and `true` are the commonest values there are,
    // so the flow rules check for one before resolving anything else. Unwrapped the way
    // GetSourceInfo unwraps, so `(object) null` counts as a literal and `x ?? ""` does
    // not, matching what it reads.
    static bool IsLiteral(IOperation operation) =>
        operation.Unwrap() is ILiteralOperation;

    // `[UnionSyntax(..., "Text", ...)]` declares that the slot also accepts plain text,
    // and an untagged value IS plain text — annotating it wouldn't make it more correct,
    // just noisier. Scoped to unions (>1 value) so a strict `[StringSyntax("Text")]` still
    // reports.
    //
    // Shared by the flow rules and the equality rules rather than written out at each
    // site: SSA002 had it and SSA005 did not, so the same pair of declarations was
    // accepted as an argument and reported as a comparison.
    static bool AcceptsPlainText(SyntaxInfo info) =>
        info.Values.Length > 1 &&
        ContainsTextOption(info.Values);

    // True when one of the union options is "Text" (case-folded first char, same
    // rule SyntaxValueMatcher uses elsewhere).
    static bool ContainsTextOption(ImmutableArray<string> values)
    {
        foreach (var value in values)
        {
            if (SyntaxValueMatcher.SingleValuesMatch(value, "Text"))
            {
                return true;
            }
        }

        return false;
    }

    // Suppresses SSA002/SSA003/SSA005 when the unattributed side's symbol name
    // matches a known convention whose value aligns with the attributed side.
    // Intentionally runs regardless of the `name_conventions` opt-in: this is
    // "don't warn when the name speaks for itself", not "promote to Present".
    // The broader promote-on-convention behaviour that affects SSA001/SSA008
    // still needs the opt-in — see NameConventionsOption.
    static bool NameConventionMatches(ISymbol? symbol, ImmutableArray<string> attributedValues)
    {
        if (symbol is null ||
            attributedValues.IsDefaultOrEmpty)
        {
            return false;
        }

        // Underscore-trimmed for fields, so `_modifiedBy` and `modifiedBy` reach the
        // same verdict — see NameConventions.ConventionName.
        var name = NameConventions.ConventionName(symbol);

        // Exact name ↔ value match (case-insensitive): a field `ModifiedBy` flowing
        // into `[StringSyntax("ModifiedBy")]` is self-documenting and never needs
        // the attribute. Runs regardless of the `name_conventions` opt-in for the
        // same reason as the convention branch below.
        foreach (var value in attributedValues)
        {
            if (string.Equals(name, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!NameConventions.TryMatch(name, out var conventionValue))
        {
            return false;
        }

        foreach (var value in attributedValues)
        {
            if (SyntaxValueMatcher.SingleValuesMatch(conventionValue, value))
            {
                return true;
            }
        }

        return false;
    }

    // Per-compilation bag for foreach loop-variable → element syntax bindings.
    // Locals don't support attributes in C#, so the only way a syntax value flows
    // through a foreach is by looking the loop local up here at use-sites.
    //
    // KvpBindings handles the key/value position split for foreach over a
    // key-value stream (Dictionary, IGrouping, IEnumerable<KeyValuePair<,>>,
    // etc). A single loop-variable can be in at most one of the two maps.
    //
    // Reassignments rides along because every path that infers a local's tag from its
    // initializer already carries this bag, and it is per-compilation state too.
    sealed class LinqFlow
    {
        public ConcurrentDictionary<ILocalSymbol, ImmutableArray<string>> LocalBindings { get; } =
            new(SymbolEqualityComparer.Default);

        public ConcurrentDictionary<ILocalSymbol, KvpBinding> KvpBindings { get; } =
            new(SymbolEqualityComparer.Default);

        public ReassignmentIndex Reassignments { get; } = new();
    }

    enum KvpPosition
    {
        Key,
        Value
    }

    // A tagged element-position binding for KV-shaped streams. At most one of
    // Key/Value is Present: StringSyntax attributes don't carry a position
    // themselves, so ClassifyKvpPosition infers which side the tag applies to
    // from the symbol's type arguments.
    sealed class KvpBinding(SyntaxInfo key, SyntaxInfo value)
    {
        public SyntaxInfo Value { get; } = value;

        public SyntaxInfo Pick(KvpPosition position)
        {
            if (position == KvpPosition.Key)
            {
                return key;
            }

            return Value;
        }
    }

    // Position-assignment rule:
    //   * Exactly one of K / V is string → tag applies to that side.
    //   * Both K and V are string → Value (empirically dominant; Key-side
    //     tagging on this shape is explicitly unsupported).
    //   * Neither is string → no position can legitimately hold a StringSyntax
    //     value; classification returns null and the attribute is silently
    //     ignored on this declaration.
    static KvpPosition? ClassifyKvpPosition(ITypeSymbol? symbolType)
    {
        if (!symbolType.TryGetKvpTypeArgs(out var key, out var value))
        {
            return null;
        }

        var keyIsString = key.SpecialType == SpecialType.System_String;
        var valueIsString = value.SpecialType == SpecialType.System_String;

        if (valueIsString)
        {
            return KvpPosition.Value;
        }

        if (keyIsString)
        {
            return KvpPosition.Key;
        }

        return null;
    }

    // Reads attributes off a KV-shaped symbol and lifts them into a KvpBinding
    // positioned by ClassifyKvpPosition. Returns null when the symbol's type
    // isn't KV-shaped, no position is tag-eligible, or no attribute resolves.
    static KvpBinding? GetKvpBinding(ISymbol symbol)
    {
        var position = ClassifyKvpPosition(symbol.GetDeclaredType());
        if (position is null)
        {
            return null;
        }

        var info = GetExplicitCollectionTags(symbol);
        if (info.State != SyntaxState.Present)
        {
            return null;
        }

        if (position == KvpPosition.Key)
        {
            return new(info, SyntaxInfo.NotPresent);
        }

        return new(SyntaxInfo.NotPresent, info);
    }

    // Walks element-preserving LINQ calls back through a KV-shaped stream to
    // the tagged source symbol. Select/SelectMany (reshaping) and Dictionary-
    // specific entry points (.Keys/.Values — handled separately in the single-T
    // path) break out of the walk. Returns null if the chain doesn't bottom out
    // at a KV-tagged symbol.
    static KvpBinding? GetReceiverKvpTags(IOperation receiver, LinqFlow linqFlow)
    {
        while (true)
        {
            receiver = receiver.Unwrap();

            if (receiver is IInvocationOperation inv &&
                inv.TargetMethod.IsElementPreserving())
            {
                var next = inv.GetLinqReceiver();
                if (next is null)
                {
                    return null;
                }

                receiver = next;
                continue;
            }

            if (receiver is ILocalReferenceOperation localRef &&
                linqFlow.KvpBindings.TryGetValue(localRef.Local, out var bound))
            {
                return bound;
            }

            var symbol = receiver.GetReferencedSymbol();
            if (symbol is null)
            {
                return null;
            }

            return GetKvpBinding(symbol);
        }
    }

    // Resolves the KvpBinding for the expression that PRODUCED a KeyValuePair
    // (or IGrouping) — used when we see a `.Key` / `.Value` (or `grouping.Key`)
    // access and need to find where the enclosing KV came from. Handles three
    // shapes: foreach-bound local, element-returning LINQ on a KV stream
    // (`dict.First()` et al), and a direct reference to a KV-typed symbol.
    static KvpBinding? GetKvpBindingFromOperation(
        IOperation operation,
        LinqFlow linqFlow)
    {
        operation = operation.Unwrap();

        if (operation is ILocalReferenceOperation localRef &&
            linqFlow.KvpBindings.TryGetValue(localRef.Local, out var bound))
        {
            return bound;
        }

        if (operation is IInvocationOperation inv &&
            inv.TargetMethod.IsLinqMethod() &&
            LinqExtensions.IsElementReturningLinq(inv.TargetMethod.Name))
        {
            var receiver = inv.GetLinqReceiver();
            if (receiver is not null)
            {
                return GetReceiverKvpTags(receiver, linqFlow);
            }
        }

        var symbol = operation.GetReferencedSymbol();
        if (symbol is null)
        {
            return null;
        }

        return GetKvpBinding(symbol);
    }

    // dict[k] read. Fires when the indexer is declared on a KV-shaped type and
    // its return type matches that type's Value-position. Value-side tag is
    // picked because an indexer returning V *is* a Value read by definition.
    // Kept narrow: doesn't claim indexers on non-dict-shaped types.
    static bool TryResolveDictionaryIndexer(
        IPropertyReferenceOperation indexerRef,
        LinqFlow linqFlow,
        out SyntaxInfo info)
    {
        info = SyntaxInfo.Unknown;

        var containing = indexerRef.Property.ContainingType;
        if (containing is null)
        {
            return false;
        }

        if (!containing.TryGetKvpTypeArgs(out _, out var value))
        {
            return false;
        }

        // Indexer return type must be V — filters out multi-indexer types that
        // also happen to be KV-shaped.
        if (!SymbolEqualityComparer.Default.Equals(indexerRef.Property.Type, value))
        {
            return false;
        }

        var binding = GetKvpBindingFromOperation(indexerRef.Instance!, linqFlow);
        if (binding is null ||
            binding.Value.State != SyntaxState.Present)
        {
            return false;
        }

        info = binding.Value;
        return true;
    }

    // dict.Keys / dict.Values as element-flow sources. `.Keys.First()` and
    // `.Values.First()` are common patterns; this hook intercepts the property
    // access in GetReceiverElementTags so the element syntax picked is the
    // matching side of the dict's KvpBinding (rather than NotPresent from the
    // BCL-declared Keys / Values property, which has no attributes).
    //
    // Returns true with `info` filled when the receiver is a tagged .Keys /
    // .Values; returns false to let the caller fall through to the standard
    // element-flow path.
    static bool TryResolveKvpCollectionView(
        IOperation receiver,
        LinqFlow linqFlow,
        out SyntaxInfo info)
    {
        info = SyntaxInfo.Unknown;

        if (receiver is not IPropertyReferenceOperation
            {
                Instance: { } instance,
                Property: {Name: "Keys" or "Values", ContainingType: { } propOwner} prop
            })
        {
            return false;
        }

        if (!propOwner.TryGetKvpTypeArgs(out _, out _))
        {
            return false;
        }

        var binding = GetKvpBindingFromOperation(instance, linqFlow);
        if (binding is null)
        {
            return false;
        }

        var side = prop.Name == "Keys" ? KvpPosition.Key : KvpPosition.Value;
        var picked = binding.Pick(side);
        if (picked.State != SyntaxState.Present)
        {
            return false;
        }

        info = picked;
        return true;
    }

    // Recognises .Key / .Value on a KeyValuePair<K,V> and .Key on an
    // IGrouping<K,T>. Callers pair this with GetKvpBindingFromOperation to
    // resolve the tag for the specific position being read.
    static bool IsKvpOrGroupingMember(ISymbol member, out KvpPosition side)
    {
        side = default;
        if (member.ContainingType is not { } containing)
        {
            return false;
        }

        if (Extensions.IsSystemCollectionsGenericKvp(containing))
        {
            if (member.Name == "Key")
            {
                side = KvpPosition.Key;
                return true;
            }

            if (member.Name == "Value")
            {
                side = KvpPosition.Value;
                return true;
            }
        }

        if (Extensions.IsSystemLinqIGrouping(containing) && member.Name == "Key")
        {
            side = KvpPosition.Key;
            return true;
        }

        return false;
    }

    // Resolves the source-side (read) operation's SyntaxInfo. First tries LINQ /
    // foreach element-flow paths (lambda parameter in a LINQ-shape extension,
    // element-returning LINQ invocation, foreach-bound local, array indexer), and
    // falls back to the scalar path (symbol + attributes + convention) otherwise.
    // The scalar path also has collection-tag suppression applied so passing a
    // tagged collection into a bare receiver slot doesn't spuriously fire SSA003.
    // `tracing` carries the locals whose initializers are already being resolved further
    // up this descent, so a self- or mutually-referential declaration terminates instead
    // of recursing forever. Null at every entry point: only TryResolveLocalInitializer
    // allocates it, and only once it actually descends. See the comment there.
    static (ISymbol? symbol, SyntaxInfo info) GetSourceInfo(
        IOperation operation,
        LinqFlow linqFlow,
        bool conventionsEnabled,
        List<ISymbol>? tracing = null)
    {
        var unwrapped = operation.Unwrap();

        if (unwrapped is ILocalReferenceOperation localRef &&
            linqFlow.LocalBindings.TryGetValue(localRef.Local, out var boundValues))
        {
            return (localRef.Local, SyntaxInfo.PresentUnion(boundValues));
        }

        // kv.Key / kv.Value on a KeyValuePair, or grouping.Key on IGrouping —
        // resolve via the KV binding of whatever produced the enclosing KV
        // (foreach-bound local, element-returning LINQ, direct KV-typed ref).
        if (unwrapped is IPropertyReferenceOperation
            {
                Instance: not null
            } kvpProp &&
            IsKvpOrGroupingMember(kvpProp.Property, out var kvpSide))
        {
            var kvpBinding = GetKvpBindingFromOperation(kvpProp.Instance, linqFlow);
            if (kvpBinding is not null)
            {
                var picked = kvpBinding.Pick(kvpSide);
                if (picked.State == SyntaxState.Present)
                {
                    return (kvpProp.Property, picked);
                }
            }
        }

        // dict[k] indexer — returns the Value side of the enclosing KV shape.
        if (unwrapped is IPropertyReferenceOperation
            {
                Property.IsIndexer: true,
                Instance: not null
            } indexerRef &&
            TryResolveDictionaryIndexer(indexerRef, linqFlow, out var indexerInfo))
        {
            return (indexerRef.Property, indexerInfo);
        }

        if (unwrapped is IInvocationOperation inv &&
            TryResolveLinqElementReturn(inv, linqFlow, out var linqInfo))
        {
            return (inv.TargetMethod, linqInfo);
        }

        // Anon-type property read — honour `//language=X` written on the
        // originating member initializer (e.g. `new { /*language=Json*/ _.Data }`).
        // Only fires when the originating `new { … }` is reachable via unwrap +
        // local-init + element-returning LINQ / Select tracing.
        if (unwrapped is IPropertyReferenceOperation
            {
                Property.ContainingType.IsAnonymousType: true,
                Instance: { } anonInstance
            } anonReadRef &&
            TryResolveAnonymousMemberRead(anonReadRef, anonInstance, linqFlow, conventionsEnabled, tracing, out var anonReadInfo))
        {
            return (anonReadRef.Property, anonReadInfo);
        }

        // Locals inherit the tag of their initializer expression when the
        // initializer resolves to a Present (e.g. `var x = await q.Select(_ => _.Tagged)
        // .SingleAsync()`). A language-injection comment still wins via GetSyntax;
        // this path only kicks in when the local itself has no comment but its
        // initializer carries a discoverable tag.
        if (unwrapped is ILocalReferenceOperation localRefInit &&
            TryResolveLocalInitializer(localRefInit, linqFlow, conventionsEnabled, tracing, out var initInfo))
        {
            return (localRefInit.Local, initInfo);
        }

        if (unwrapped is IParameterReferenceOperation param &&
            TryResolveLambdaParameterFromLinq(param, linqFlow, out var lambdaInfo))
        {
            return (param.Parameter, lambdaInfo);
        }

        if (unwrapped is IArrayElementReferenceOperation arrayElement)
        {
            var arrayInfo = GetReceiverElementTags(arrayElement.ArrayReference, linqFlow);
            if (arrayInfo.State == SyntaxState.Present)
            {
                return (null, arrayInfo);
            }
        }

        // Scalar path: existing symbol → attributes resolution, plus collection-tag
        // suppression for members typed as single-T enumerables. Resolve from the
        // unwrapped operation so that conversions, `await`, and `??` peel away
        // before the symbol lookup.
        var symbol = GetSymbol(unwrapped);
        var info = GetSyntax(symbol, conventionsEnabled);
        info = SuppressCollectionTag(symbol?.GetDeclaredType(), info);
        return (symbol, info);
    }

    // If the symbol's declared type is a single-T enumerable, any StringSyntax on
    // it is semantically an element-tag — not meaningful in scalar contexts. Drop
    // to Unknown so SSA001/SSA003 don't fire when a tagged collection is passed
    // into an untagged collection receiver slot (e.g. a LINQ-shape extension's
    // `this IEnumerable<T>` parameter). Element-tag consumers (foreach / .First() /
    // lambda params) bypass this via GetReceiverElementTags.
    static SyntaxInfo SuppressCollectionTag(ITypeSymbol? type, SyntaxInfo info)
    {
        if (info.State != SyntaxState.Present)
        {
            return info;
        }

        if (type.TryGetEnumerableElementType() is not null)
        {
            return SyntaxInfo.Unknown;
        }

        return info;
    }

    // `foreach (var x in collection)` binds `x` to the collection's element
    // syntax. Nested foreach over a tagged source works too because the receiver
    // resolution recurses through element-preserving calls.
    //
    // For KV-shaped streams (Dictionary, IGrouping, IEnumerable<KVP>) the
    // loop variable is a KeyValuePair; the tag lives on one position (Key or
    // Value, per ClassifyKvpPosition) and is recovered when `.Key` / `.Value`
    // is read inside the loop body.
    static void AnalyzeLoop(OperationAnalysisContext context, LinqFlow linqFlow)
    {
        if (context.Operation is not IForEachLoopOperation forEach)
        {
            return;
        }

        var loopVar = forEach.LoopControlVariable.ExtractLoopLocal();
        if (loopVar is null)
        {
            return;
        }

        var info = GetReceiverElementTags(forEach.Collection, linqFlow);
        if (info.State == SyntaxState.Present)
        {
            linqFlow.LocalBindings.TryAdd(loopVar, info.Values);
            return;
        }

        var kvp = GetReceiverKvpTags(forEach.Collection, linqFlow);
        if (kvp is not null)
        {
            linqFlow.KvpBindings.TryAdd(loopVar, kvp);
        }
    }

    // Bind a LINQ lambda parameter to the element syntax its receiver carries. This
    // is what lets `docs.Any(d => d == literal)` resolve `d` without an attribute on
    // the lambda parameter — attributes aren't even legal inside expression trees
    // (CS8972), so inference is the only way IQueryable predicates work.
    static bool TryResolveLambdaParameterFromLinq(
        IParameterReferenceOperation param,
        LinqFlow linqFlow,
        out SyntaxInfo info)
    {
        info = SyntaxInfo.Unknown;

        var receiver = param.GetLinqLambdaReceiver();
        if (receiver is null)
        {
            return false;
        }

        var elementInfo = GetReceiverElementTags(receiver, linqFlow);
        if (elementInfo.State != SyntaxState.Present)
        {
            return false;
        }

        info = elementInfo;
        return true;
    }

    // Parses a `//language=X` (optionally pipe-delimited union) value into a
    // SyntaxInfo for use as either a target tag on an anon-member write or a
    // propagated source tag on an anon-member read.
    static SyntaxInfo BuildCommentInfo(string value)
    {
        if (value.IndexOf('|') < 0)
        {
            return SyntaxInfo.Present(value);
        }

        var parts = value.Split('|', StringSplitOptions.RemoveEmptyEntries);
        return SyntaxInfo.PresentUnion([.. parts]);
    }

    // For a read of `anon.Prop`, find the originating `new { … }` that produced
    // the anon instance and resolve the member's effective syntax. A
    // `//language=X` comment on the member initializer wins (authoritative
    // author intent); otherwise the member inherits the tag of the assigned
    // expression (`_.Tagged` flows through the anon without requiring a
    // comment). The instance trace walks await/conversion wrappers, unwraps
    // locals to their initializer, peels element-returning LINQ (sync + async)
    // and element-preserving LINQ, and unwraps `.Select(_ => new { … })`.
    static bool TryResolveAnonymousMemberRead(
        IPropertyReferenceOperation anonProp,
        IOperation instance,
        LinqFlow linqFlow,
        bool conventionsEnabled,
        List<ISymbol>? tracing,
        out SyntaxInfo info)
    {
        info = SyntaxInfo.Unknown;
        var creation = FindOriginatingAnonymousCreation(instance);
        if (creation is null)
        {
            return false;
        }

        var name = anonProp.Property.Name;
        foreach (var initializer in creation.Initializers)
        {
            if (initializer is not ISimpleAssignmentOperation
                {
                    Target: IPropertyReferenceOperation targetProp
                } assignment ||
                !string.Equals(targetProp.Property.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (LanguageCommentReader.TryReadFromNode(assignment.Syntax, out var commentValue))
            {
                info = BuildCommentInfo(commentValue);
                return true;
            }

            var (_, resolved) = GetSourceInfo(assignment.Value, linqFlow, conventionsEnabled, tracing);
            if (resolved.State == SyntaxState.Present)
            {
                info = resolved;
                return true;
            }

            return false;
        }

        return false;
    }

    // Walks instance → anon creation through: direct creation, local-init
    // chasing, foreach iter local → collection, element-returning LINQ/async,
    // element-preserving LINQ, and .Select projecting to an anon creation.
    // Returns null if the origin can't be pinned down syntactically (method
    // return, non-lambda parameter, etc.).
    static IAnonymousObjectCreationOperation? FindOriginatingAnonymousCreation(IOperation operation)
    {
        var visited = 0;
        while (visited++ < 32)
        {
            operation = operation.Unwrap();

            if (operation is IAnonymousObjectCreationOperation anon)
            {
                return anon;
            }

            if (operation is ILocalReferenceOperation localRef)
            {
                var syntax = localRef.Local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
                var sourceSyntax = syntax switch
                {
                    VariableDeclaratorSyntax {Initializer.Value: { } init} => init,
                    ForEachStatementSyntax forEach => forEach.Expression,
                    _ => null
                };

                if (sourceSyntax is null ||
                    localRef.SemanticModel?.GetOperation(sourceSyntax) is not { } sourceOp)
                {
                    return null;
                }

                operation = sourceOp;
                continue;
            }

            // `rows.Select(row => … row.Member …)` — the lambda parameter stands
            // for one element of the receiver, so the creation behind the receiver
            // is the creation behind the parameter. Following the receiver rather
            // than stopping here is what lets a projection be consumed by a
            // Select/Where lambda instead of a foreach.
            if (operation is IParameterReferenceOperation paramRef)
            {
                if (paramRef.GetLinqLambdaReceiver() is not { } lambdaSource)
                {
                    return null;
                }

                operation = lambdaSource;
                continue;
            }

            if (operation is IInvocationOperation invocation)
            {
                var methodName = invocation.TargetMethod.Name;
                var baseName = methodName.Length > 5 &&
                               methodName.EndsWith("Async", StringComparison.Ordinal)
                    ? methodName.Substring(0, methodName.Length - 5)
                    : methodName;

                if (LinqExtensions.IsElementReturningLinq(baseName) || LinqExtensions.IsElementPreservingLinq(baseName))
                {
                    var receiver = invocation.GetLinqReceiver();
                    if (receiver is null)
                    {
                        return null;
                    }

                    operation = receiver;
                    continue;
                }

                if (invocation.TargetMethod.IsSelectCall())
                {
                    var selector = invocation.FindSelectorArgument();
                    if (selector is null)
                    {
                        return null;
                    }

                    selector = selector.Unwrap();
                    var lambda = selector switch
                    {
                        IDelegateCreationOperation creation => creation.Target.Unwrap() as IAnonymousFunctionOperation,
                        IAnonymousFunctionOperation anonFunc => anonFunc,
                        _ => null
                    };

                    if (lambda is null)
                    {
                        return null;
                    }

                    var body = lambda.GetSingleReturnExpression();
                    if (body is null)
                    {
                        return null;
                    }

                    operation = body;
                    continue;
                }
            }

            return null;
        }

        return null;
    }

    // `var x = <expr>;` — trace <expr>'s SyntaxInfo and bind it to `x`. Only
    // Present results propagate; NotPresent/Unknown fall through so existing
    // local-level logic (language-injection comments, SSA002 codefix) still
    // drives. Language-injection on the local takes precedence — this helper
    // only fills the gap when the author has not commented the local.
    static bool TryResolveLocalInitializer(
        ILocalReferenceOperation localRef,
        LinqFlow linqFlow,
        bool conventionsEnabled,
        List<ISymbol>? tracing,
        out SyntaxInfo info)
    {
        info = SyntaxInfo.Unknown;

        if (LanguageCommentReader.TryRead(localRef.Local, out _))
        {
            return false;
        }

        var reference = localRef.Local.DeclaringSyntaxReferences.FirstOrDefault();
        if (reference is null)
        {
            return false;
        }

        if (reference.GetSyntax() is not VariableDeclaratorSyntax
            {
                Initializer.Value: { } initializerSyntax
            })
        {
            return false;
        }

        var semanticModel = localRef.SemanticModel;
        if (semanticModel is null)
        {
            return false;
        }

        var initializerOp = semanticModel.GetOperation(initializerSyntax);
        if (initializerOp is null)
        {
            return false;
        }

        // `string s = s;` does not compile, but an analyzer sees it constantly — it is
        // what a half-typed rename looks like, and IDEs re-run analyzers on every
        // keystroke. Resolving `s` means resolving its initializer, which is `s`, so
        // without this the descent below and GetSourceInfo call each other until the
        // stack runs out. A stack overflow cannot be caught, so it takes the whole IDE
        // or build process down with it.
        //
        // Keyed on the symbol rather than checking for self-reference, because the cycle
        // can span several locals (`string a = b; string b = a;`).
        if (tracing is not null)
        {
            foreach (var traced in tracing)
            {
                if (SymbolEqualityComparer.Default.Equals(traced, localRef.Local))
                {
                    return false;
                }
            }
        }

        // Allocated on first descent into an initializer rather than per GetSourceInfo
        // call — every argument, assignment and initializer in the compilation goes
        // through that, and almost none of them reach here.
        tracing ??= [];
        tracing.Add(localRef.Local);
        SyntaxInfo resolved;
        try
        {
            (_, resolved) = GetSourceInfo(initializerOp, linqFlow, conventionsEnabled, tracing);
        }
        finally
        {
            tracing.RemoveAt(tracing.Count - 1);
        }

        // Reassignment only matters once the initializer tags the local, and almost no
        // initializer does, so it is asked last. See ReassignmentIndex for why it is
        // asked at all.
        if (resolved.State != SyntaxState.Present ||
            linqFlow.Reassignments.IsReassigned(localRef))
        {
            return false;
        }

        info = resolved;
        return true;
    }

    // For element-returning LINQ (`.First()`, `.Single()`, `.ElementAt()` etc.)
    // surface the receiver's element syntax as the invocation's result syntax —
    // so `jsonDocs.First()` is treated as a single Json-tagged string. Async
    // variants (EF Core `FirstAsync`, `SingleAsync`, …) participate by shape:
    // an element-returning name + "Async" returning Task<T> / ValueTask<T>
    // where T matches the receiver's element type.
    static bool TryResolveLinqElementReturn(
        IInvocationOperation invocation,
        LinqFlow linqFlow,
        out SyntaxInfo info)
    {
        info = SyntaxInfo.Unknown;

        var targetMethod = invocation.TargetMethod;
        var name = targetMethod.Name;
        var isAsync = false;

        if (targetMethod.IsLinqMethod() && LinqExtensions.IsElementReturningLinq(name))
        {
            // sync System.Linq variant
        }
        else if (name.Length > 5 &&
                 name.EndsWith("Async", StringComparison.Ordinal) &&
                 LinqExtensions.IsElementReturningLinq(name.Substring(0, name.Length - 5)))
        {
            isAsync = true;
        }
        else
        {
            return false;
        }

        var receiver = invocation.GetLinqReceiver();
        if (receiver is null)
        {
            return false;
        }

        var resultType = invocation.Type;
        if (isAsync)
        {
            if (resultType is INamedTypeSymbol
                {
                    IsGenericType: true,
                    TypeArguments.Length: 1,
                    Name: "Task" or "ValueTask"
                } task)
            {
                resultType = task.TypeArguments[0];
            }
            else
            {
                return false;
            }
        }

        var element = receiver.Type.TryGetEnumerableElementType();
        if (element is null ||
            !SymbolEqualityComparer.Default.Equals(element, resultType))
        {
            return false;
        }

        var elementInfo = GetReceiverElementTags(receiver, linqFlow);
        if (elementInfo.State != SyntaxState.Present)
        {
            return false;
        }

        info = elementInfo;
        return true;
    }

    // Walk element-preserving calls backwards until we hit an expression whose
    // symbol (property/field/parameter/return) carries explicit StringSyntax /
    // UnionSyntax / ReturnSyntax attributes on a collection-typed declaration.
    // Convention tagging and shortcut attributes participate via the shared
    // attribute lookup, but the receiver must be explicitly tagged — generic
    // collections without any attribute never propagate.
    //
    // Select / SelectMany get their own handling (GetSelectElementTags) because
    // the result element type can differ from the source — the selector decides
    // the new syntax.
    static SyntaxInfo GetReceiverElementTags(IOperation receiver, LinqFlow linqFlow)
    {
        // Iterates element-preserving LINQ chains instead of recursing — long
        // method chains (common in query-heavy code) would otherwise grow the
        // stack linearly with chain length.
        while (true)
        {
            receiver = receiver.Unwrap();

            if (TryResolveKvpCollectionView(receiver, linqFlow, out var kvpView))
            {
                return kvpView;
            }

            if (receiver is IInvocationOperation inv)
            {
                var targetMethod = inv.TargetMethod;

                if (targetMethod.IsSelectCall())
                {
                    return GetSelectElementTags(inv, linqFlow);
                }

                if (targetMethod.IsElementPreserving())
                {
                    var next = inv.GetLinqReceiver();
                    if (next is null)
                    {
                        return SyntaxInfo.Unknown;
                    }

                    receiver = next;
                    continue;
                }
            }

            var symbol = receiver.GetReferencedSymbol();
            if (symbol is null)
            {
                return SyntaxInfo.Unknown;
            }

            var symbolType = symbol.GetDeclaredType();

            // KV-shaped sources route via position classification. An attribute
            // on a Dictionary / IEnumerable<KVP> / IGrouping tags ONE position;
            // a scalar element tag is only appropriate when the enumeration
            // actually yields that position:
            //   * Dictionary / IEnumerable<KVP>: element is KVP — never a
            //     scalar tag. Return Unknown here; kv.Key / kv.Value / dict[k]
            //     / dict.Keys / dict.Values carry the tag instead.
            //   * IGrouping<K, T> with Value-position rule: elements are T, so
            //     the single-T tag flows to them.
            //   * IGrouping<K, T> with Key-position rule: elements are T, not
            //     tagged; the tag only surfaces on `grouping.Key`.
            if (symbolType.TryGetKvpTypeArgs(out _, out _))
            {
                var position = ClassifyKvpPosition(symbolType);
                if (position is null)
                {
                    return SyntaxInfo.Unknown;
                }

                var element = symbolType.TryGetEnumerableElementType();
                if (element is not null && element.TryGetKvpTypeArgs(out _, out _))
                {
                    // Elements are themselves KV-shaped (KVP or IGrouping). A
                    // scalar element tag would lie about the element's shape;
                    // the tag surfaces through .Key / .Value / .Keys / .Values
                    // reads on the individual elements instead.
                    return SyntaxInfo.Unknown;
                }

                if (position == KvpPosition.Value)
                {
                    return GetExplicitCollectionTags(symbol);
                }

                return SyntaxInfo.Unknown;
            }

            if (symbolType.TryGetEnumerableElementType() is null)
            {
                return SyntaxInfo.Unknown;
            }

            return GetExplicitCollectionTags(symbol);
        }
    }

    // Resolve StringSyntax/UnionSyntax/ReturnSyntax (and shortcut attributes) for
    // a collection-typed symbol, walking the override and interface-implementation
    // chain so an interface-declared tag flows through its implementations. Name-
    // convention tagging is deliberately skipped — a collection-typed member whose
    // name happens to match the convention would spuriously acquire a tag no
    // caller can opt out of.
    static SyntaxInfo GetExplicitCollectionTags(ISymbol symbol)
    {
        var direct = GetSyntaxFromAttributes(symbol.GetAttributes());
        if (direct.State == SyntaxState.Present)
        {
            return direct;
        }

        if (symbol is IMethodSymbol method)
        {
            var returnInfo = GetMethodSyntax(method);
            if (returnInfo.State == SyntaxState.Present)
            {
                return returnInfo;
            }

            var overridden = method.OverriddenMethod;
            while (overridden is not null)
            {
                var info = GetMethodSyntax(overridden);
                if (info.State == SyntaxState.Present)
                {
                    return info;
                }

                overridden = overridden.OverriddenMethod;
            }

            foreach (var iface in method.ContainingType?.AllInterfaces ?? [])
            {
                foreach (var ifaceMember in iface.GetMembers(method.Name).OfType<IMethodSymbol>())
                {
                    var impl = method.ContainingType!.FindImplementationForInterfaceMember(ifaceMember);
                    if (!SymbolEqualityComparer.Default.Equals(impl, method))
                    {
                        continue;
                    }

                    var info = GetMethodSyntax(ifaceMember);
                    if (info.State == SyntaxState.Present)
                    {
                        return info;
                    }
                }
            }

            return SyntaxInfo.NotPresent;
        }

        if (symbol is IPropertySymbol property)
        {
            var inherited = GetPropertyFromHierarchy(property);
            if (inherited.State == SyntaxState.Present)
            {
                return inherited;
            }

            // Record primary-ctor parameters carry their [StringSyntax] on the
            // parameter itself, not the synthesized property. Surface them here so
            // element-flow through a record's collection property works.
            if (property.FindPrimaryConstructorParameter() is { } recordParam)
            {
                var fromParam = GetSyntaxFromAttributes(recordParam.GetAttributes());
                if (fromParam.State == SyntaxState.Present)
                {
                    return fromParam;
                }
            }
        }

        return SyntaxInfo.NotPresent;
    }

    // [ReturnSyntax] lives on the method symbol itself; [return: StringSyntax] /
    // [return: Html] live on the method's return-value attribute set. Callers that
    // want the method's effective return-syntax need to check both.
    static SyntaxInfo GetMethodSyntax(IMethodSymbol method)
    {
        var direct = GetSyntaxFromAttributes(method.GetAttributes());
        if (direct.State == SyntaxState.Present)
        {
            return direct;
        }

        return GetSyntaxFromAttributes(method.GetReturnTypeAttributes());
    }

    static SyntaxInfo GetPropertyFromHierarchy(IPropertySymbol property)
    {
        var overridden = property.OverriddenProperty;
        while (overridden is not null)
        {
            var info = GetSyntaxFromAttributes(overridden.GetAttributes());
            if (info.State == SyntaxState.Present)
            {
                return info;
            }

            overridden = overridden.OverriddenProperty;
        }

        foreach (var ifaceMember in property.ExplicitInterfaceImplementations)
        {
            var info = GetSyntaxFromAttributes(ifaceMember.GetAttributes());
            if (info.State == SyntaxState.Present)
            {
                return info;
            }
        }

        var containingType = property.ContainingType;
        if (containingType is null)
        {
            return SyntaxInfo.NotPresent;
        }

        foreach (var iface in containingType.AllInterfaces)
        {
            foreach (var ifaceMember in iface.GetMembers(property.Name).OfType<IPropertySymbol>())
            {
                var impl = containingType.FindImplementationForInterfaceMember(ifaceMember);
                if (!SymbolEqualityComparer.Default.Equals(impl, property))
                {
                    continue;
                }

                var info = GetSyntaxFromAttributes(ifaceMember.GetAttributes());
                if (info.State == SyntaxState.Present)
                {
                    return info;
                }
            }
        }

        return SyntaxInfo.NotPresent;
    }

    // Select/SelectMany can preserve, transform, or drop the syntax depending on
    // the selector. Three shapes are recognised, all statically inspectable:
    //   1. Identity lambda `x => x` — result element syntax = receiver's.
    //   2. Method group `.Select(SomeMethod)` — result = method's [return: ...].
    //   3. Expression-bodied lambda whose body resolves to a known syntax.
    // Other selector shapes (multi-statement lambdas, untagged expressions) drop.
    static SyntaxInfo GetSelectElementTags(IInvocationOperation invocation, LinqFlow linqFlow)
    {
        var selector = invocation.FindSelectorArgument();
        if (selector is null)
        {
            return SyntaxInfo.Unknown;
        }

        selector = selector.Unwrap();

        // IEnumerable<T>.Select passes a Func<T,R> — the lambda sits inside an
        // IDelegateCreationOperation. IQueryable<T>.Select passes an
        // Expression<Func<T,R>> — the lambda surfaces directly after unwrap.
        // Peel either wrapper so method-group and expression-tree selectors flow
        // through the same analysis.
        var target = selector switch
        {
            IDelegateCreationOperation creation => creation.Target.Unwrap(),
            IAnonymousFunctionOperation or IMethodReferenceOperation => selector,
            _ => null
        };

        if (target is IMethodReferenceOperation methodRef)
        {
            // [ReturnSyntax] is applied to the method symbol; [return: StringSyntax]
            // / [return: Html] live on the return-value attribute set. Check both so
            // either form drives the element syntax out of the Select.
            var methodInfo = GetSyntaxFromAttributes(methodRef.Method.GetAttributes());
            if (methodInfo.State == SyntaxState.Present)
            {
                return methodInfo;
            }

            var returnInfo = GetSyntaxFromAttributes(
                methodRef.Method.GetReturnTypeAttributes());
            if (returnInfo.State == SyntaxState.Present)
            {
                return returnInfo;
            }

            return SyntaxInfo.Unknown;
        }

        if (target is IAnonymousFunctionOperation lambda)
        {
            var body = lambda.GetSingleReturnExpression();
            if (body is null)
            {
                return SyntaxInfo.Unknown;
            }

            if (body.IsIdentityReference(lambda))
            {
                var next = invocation.GetLinqReceiver();
                if (next is null)
                {
                    return SyntaxInfo.Unknown;
                }

                return GetReceiverElementTags(next, linqFlow);
            }

            // Fall back to a scalar-source resolution of the body — a tagged
            // invocation or property access inside the lambda body becomes the
            // new element syntax.
            var (_, info) = GetSourceInfo(body, linqFlow, conventionsEnabled: false);
            if (info.State == SyntaxState.Present)
            {
                return info;
            }

            return SyntaxInfo.Unknown;
        }

        return SyntaxInfo.Unknown;
    }
}
