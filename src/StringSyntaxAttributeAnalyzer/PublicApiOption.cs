// Whether other assemblies compile against this one. SSA008 and SSA010 split members
// on that line: only this analyzer reads names, and an IDE highlighting a literal at a
// call site, like every other analyzer, reads [StringSyntax] alone. So on a member
// another assembly calls, the attribute is what that caller gets, SSA008 leaves it be
// and SSA010 asks for it where only the name tags the member.
//
// Accessibility answers that only for a library others reference. Nothing compiles
// against:
//   * an exe. Its public API is public for its tests, which a friend assembly's
//     reasoning already covers: built by the same people, with this analyzer.
//   * a test project (`IsTestProject=true`). Test classes and their methods are public
//     for the runner, which calls them by reflection.
//   * a library that sets `StringSyntaxAnalyzer_PublicApi=false`: an MSBuild task, an
//     analyzer, a plugin, anything a host loads rather than compiles against.
// There every member counts as internal. `StringSyntaxAnalyzer_PublicApi=true` puts an
// exe or test project back on the library side, for a host its plugins compile against.

sealed class PublicApiOption(Compilation compilation, AnalyzerOptions options)
{
    bool hasPublicApi = Resolve(compilation, options.AnalyzerConfigOptionsProvider.GlobalOptions);

    // True when another assembly can call the symbol. SSA007, SSA008 (through
    // TryGetConventionValue) and SSA010 all ask this, so none of them disagree about a
    // member. The fixable flow rules and SSA009 ask it too, so their fix writes
    // [StringSyntax] rather than a shortcut on a member other tools read.
    public bool Exposes(ISymbol? symbol) =>
        symbol is not null &&
        hasPublicApi &&
        IsVisibleOutsideAssembly(symbol);

    static bool Resolve(Compilation compilation, AnalyzerConfigOptions options)
    {
        if (TryReadBool(options, "build_property.StringSyntaxAnalyzer_PublicApi", out var configured))
        {
            return configured;
        }

        if (TryReadBool(options, "build_property.IsTestProject", out var isTestProject) &&
            isTestProject)
        {
            return false;
        }

        return compilation.Options.OutputKind is not (
            OutputKind.ConsoleApplication or
            OutputKind.WindowsApplication or
            OutputKind.WindowsRuntimeApplication);
    }

    // An MSBuild property the project never set still arrives, as an empty value, so
    // anything that is not a bool counts as unset.
    static bool TryReadBool(AnalyzerConfigOptions options, string key, out bool value)
    {
        value = false;
        return options.TryGetValue(key, out var raw) &&
               bool.TryParse(raw.Trim(), out value);
    }

    // True when another assembly can reach the symbol: it and every type around it
    // are public, protected or protected internal. A parameter is as visible as the
    // member it belongs to, so a lambda's or a local function's never is. Internal
    // counts as hidden even where InternalsVisibleTo opens it: a friend assembly is
    // built by the same people, usually with this analyzer.
    static bool IsVisibleOutsideAssembly(ISymbol symbol)
    {
        var current = symbol;
        if (current is IParameterSymbol parameter)
        {
            current = parameter.ContainingSymbol;
        }

        while (current is not null and not INamespaceSymbol)
        {
            if (current.DeclaredAccessibility is not (
                Accessibility.Public or
                Accessibility.Protected or
                Accessibility.ProtectedOrInternal))
            {
                return false;
            }

            current = current.ContainingSymbol;
        }

        return true;
    }
}
