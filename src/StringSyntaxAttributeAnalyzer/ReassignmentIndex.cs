// Whether a local is assigned again after its declaration.
//
// A local that is assigned again no longer holds what its initializer held, so
// inferring a tag from the initializer states something untrue of every use after the
// assignment. On `var current = Json; current = Xml; TakeXml(current);` that produced a
// pair no single edit could satisfy: SSA003 asking for `current` to be tagged xml, and
// SSA001 insisting it was Json.
//
// Saying what the tag is at each individual use would take flow analysis. Declining to
// infer is the honest answer, and leaves the local NotPresent — so the `//language=`
// path and its codefix still apply, and what remains all points at the same edit.
//
// The question is asked once per reference to a local whose initializer is tagged.
// Answering it by walking the local's block every time made each such reference cost
// the size of its method, so analysis time grew with the square of method length. Each
// block is walked once instead, and what it assigns kept here for the compilation.

sealed class ReassignmentIndex
{
    // Assignment targets in a block, by name. Syntax only: telling apart two locals that
    // share a name takes the semantic model, which is left to the query.
    ConcurrentDictionary<SyntaxNode, Dictionary<string, List<IdentifierNameSyntax>>> scopes = new();

    public bool IsReassigned(ILocalReferenceOperation localRef)
    {
        // A local's scope is the block enclosing its declaration, so every assignment to
        // it — including inside nested blocks and lambdas — is a descendant of that node.
        if (localRef.Local.FindDeclarationStatement()?.Parent is not { } scope ||
            localRef.SemanticModel is not { } semanticModel)
        {
            return false;
        }

        // Name first: the symbol lookup is the expensive half, and only runs for the
        // handful of nodes that could possibly refer to this local.
        if (!scopes.GetOrAdd(scope, Index).TryGetValue(localRef.Local.Name, out var targets))
        {
            return false;
        }

        foreach (var target in targets)
        {
            if (SymbolEqualityComparer.Default.Equals(
                    semanticModel.GetSymbolInfo(target).Symbol,
                    localRef.Local))
            {
                return true;
            }
        }

        return false;
    }

    static Dictionary<string, List<IdentifierNameSyntax>> Index(SyntaxNode scope)
    {
        var targets = new Dictionary<string, List<IdentifierNameSyntax>>(StringComparer.Ordinal);
        foreach (var node in scope.DescendantNodes())
        {
            IdentifierNameSyntax? identifier;
            if (node is AssignmentExpressionSyntax assignment)
            {
                // Covers `=` and the compound forms alike; both replace the value.
                identifier = assignment.Left as IdentifierNameSyntax;
            }
            else if (node is ArgumentSyntax argument &&
                     !argument.RefKindKeyword.IsKind(SyntaxKind.None))
            {
                // `Try(out current)` and `ref current` rebind it just as much. An
                // `out var` declares a *new* local, and is a DeclarationExpressionSyntax
                // rather than an identifier, so it falls out here.
                identifier = argument.Expression as IdentifierNameSyntax;
            }
            else
            {
                continue;
            }

            if (identifier is null)
            {
                continue;
            }

            var name = identifier.Identifier.ValueText;
            if (!targets.TryGetValue(name, out var named))
            {
                named = [];
                targets[name] = named;
            }

            named.Add(identifier);
        }

        return targets;
    }
}
