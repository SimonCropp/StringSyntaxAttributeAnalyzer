// SSA012 codefix path: replace a shortcut attribute that is ambiguous where it stands
// (`[Json]` in a file that also imports System.Text.Json.Serialization) with the long
// form, which no import makes ambiguous. The reverse of ShortcutReplacer.
static class ShortcutExpander
{
    // Kept in sync with MismatchAnalyzer's DiagnosticDescriptor properties.
    const string valueKey = "StringSyntaxValue";

    public static async Task RegisterAsync(CodeFixContext context, Diagnostic diagnostic, bool generatedUsings)
    {
        if (!diagnostic.Properties.TryGetValue(valueKey, out var value) ||
            value is null)
        {
            return;
        }

        var root = await context.Document
            .GetSyntaxRootAsync(context.CancellationToken)
            .ConfigureAwait(false);
        if (root is null ||
            FindAttribute(root, diagnostic.Location) is not { } attribute)
        {
            return;
        }

        var replacement = Build(value, IsOnMethod(attribute), generatedUsings);
        context.RegisterCodeFix(
            CodeAction.Create(
                $"Replace with [{replacement}]",
                cancel => ReplaceAsync(
                    context.Document.Project.Solution,
                    diagnostic.Location,
                    value,
                    generatedUsings,
                    cancel),
                equivalenceKey: $"ReplaceWithLongForm:{value}"),
            diagnostic);
    }

    static AttributeSyntax? FindAttribute(SyntaxNode root, Location location)
    {
        var node = root.FindNode(location.SourceSpan);
        return node as AttributeSyntax ?? node.FirstAncestorOrSelf<AttributeSyntax>();
    }

    // A shortcut on a method is written `[return: Json]`, and its long form is the
    // method's own `[ReturnSyntax(...)]`, since [StringSyntax] cannot target a return.
    static bool IsOnMethod(AttributeSyntax attribute) =>
        attribute.Parent?.Parent is
            MethodDeclarationSyntax or
            LocalFunctionStatementSyntax or
            DelegateDeclarationSyntax;

    // What the SSA002/SSA003 fix writes for the value on this kind of host.
    static AttributeSyntax Build(string value, bool onMethod, bool generatedUsings)
    {
        string attributeName;
        if (onMethod)
        {
            attributeName = AddStringSyntaxCodeFixProvider.Qualify("ReturnSyntax", generatedUsings);
        }
        else
        {
            attributeName = AddStringSyntaxCodeFixProvider.SingleValueAttributeName(generatedUsings);
        }

        var useConstant = generatedUsings && KnownSyntaxConstants.IsKnown(value);
        return AttributeNodeBuilder.StringSyntax(value, attributeName, useConstant);
    }

    static async Task<Solution> ReplaceAsync(
        Solution solution,
        Location location,
        string value,
        bool generatedUsings,
        Cancel cancel)
    {
        var document = solution.GetDocument(location.SourceTree);
        if (document is null)
        {
            return solution;
        }

        var root = await document.GetSyntaxRootAsync(cancel).ConfigureAwait(false);
        if (root is null ||
            FindAttribute(root, location) is not { } attribute ||
            attribute.Parent is not AttributeListSyntax list)
        {
            return solution;
        }

        var onMethod = IsOnMethod(attribute);
        var replacement = Build(value, onMethod, generatedUsings)
            .WithAdditionalAnnotations(Formatter.Annotation);

        SyntaxNode newRoot;
        if (onMethod)
        {
            // `[return: Json]` becomes `[ReturnSyntax(...)]` at the method's own target.
            var methodList = AttributeList(SingletonSeparatedList(replacement))
                .WithAdditionalAnnotations(Formatter.Annotation);
            if (list.Attributes.Count == 1)
            {
                methodList = methodList
                    .WithLeadingTrivia(list.GetLeadingTrivia())
                    .WithTrailingTrivia(list.GetTrailingTrivia());
                newRoot = root.ReplaceNode(list, methodList);
            }
            else
            {
                // The rest of the list keeps its `return:` target.
                var remaining = list.WithAttributes(
                    SeparatedList(list.Attributes.Where(_ => _ != attribute)));
                methodList = methodList.WithLeadingTrivia(list.GetLeadingTrivia());
                newRoot = root.ReplaceNode(list, [methodList, remaining]);
            }
        }
        else
        {
            newRoot = root.ReplaceNode(
                attribute,
                replacement
                    .WithLeadingTrivia(attribute.GetLeadingTrivia())
                    .WithTrailingTrivia(attribute.GetTrailingTrivia()));
        }

        var newDocument = await Formatter
            .FormatAsync(document.WithSyntaxRoot(newRoot), Formatter.Annotation, cancellationToken: cancel)
            .ConfigureAwait(false);
        return newDocument.Project.Solution;
    }
}
