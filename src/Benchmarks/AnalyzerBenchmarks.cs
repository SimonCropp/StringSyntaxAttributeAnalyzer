namespace StringSyntaxAttributeAnalyzer.Benchmarks;

[MemoryDiagnoser]
public class AnalyzerBenchmarks
{
    [Params(10, 100, 500)]
    public int CallSites;

    CSharpCompilation compilation = null!;
    ImmutableArray<DiagnosticAnalyzer> analyzers;

    [GlobalSetup]
    public void Setup()
    {
        var source = SourceBuilder.Build(CallSites);

        var tree = CSharpSyntaxTree.ParseText(source);
        var references = ((string) AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(_ => _.Length > 0)
            .Select(MetadataReference (_) => MetadataReference.CreateFromFile(_))
            .ToArray();

        compilation = CSharpCompilation.Create(
            "Bench",
            [tree],
            references,
            new(OutputKind.DynamicallyLinkedLibrary));

        analyzers = [new MismatchAnalyzer()];
    }

    // The benchmarks run --inProcess (out-of-process restore fails with NU1109:
    // BenchmarkDotNet wants a newer Roslyn than the repo pins), so every case shares
    // one heap, and the compilations a case leaves behind, CompileOnly's clones above
    // all, can slow down whichever case runs next. Dropping the compilation and forcing
    // a full collection starts each case on a clean heap, so a case measures the same
    // in a full run as it does alone. Every benchmark class does the same.
    [GlobalCleanup]
    public void Cleanup()
    {
        compilation = null!;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // Baseline: compiler work with no analyzer attached. Subtracting this from
    // Analyze shows the marginal cost the analyzer itself adds. A clone, because a
    // compilation keeps its diagnostics after the first call, so every later
    // iteration would measure a lookup. WithAnalyzers binds a fresh copy too.
    [Benchmark(Baseline = true)]
    public int CompileOnly() =>
        compilation.Clone().GetDiagnostics().Length;

    [Benchmark]
    public int Analyze() =>
        compilation
            .WithAnalyzers(analyzers)
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult()
            .Length;
}
