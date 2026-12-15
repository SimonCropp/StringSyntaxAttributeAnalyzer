namespace StringSyntaxAttributeAnalyzer.Benchmarks;

// The other benchmarks flow members straight into members, one statement each. Real
// method bodies are mostly locals, lambdas, loops and returns, and those reach paths the
// member-to-member shapes never touch: a local reference resolves its initializer and
// checks the enclosing block for reassignment, a lambda body is a return the SSA009 block
// action resolves, and a foreach binds its variable to the collection's element tag.
//
// Everything lives in one long method so the per-reference cost of a local shows up
// against the size of the block it is declared in. Steps of 4x make the scaling legible:
// linear work grows 4x per step, work proportional to block size per reference 16x.
//
// The source is clean, so Analyze reports nothing. Setup fails if it does: a diagnostic
// means the source no longer measures the paths it was written for.
[MemoryDiagnoser]
public class MethodBodyBenchmarks
{
    [Params(25, 100, 400)]
    public int Groups;

    CSharpCompilation compilation = null!;
    ImmutableArray<DiagnosticAnalyzer> analyzers;

    [GlobalSetup]
    public void Setup()
    {
        var tree = CSharpSyntaxTree.ParseText(BuildSource(Groups));
        var references = ((string) AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(_ => _.Length > 0)
            .Select(MetadataReference (_) => MetadataReference.CreateFromFile(_))
            .ToArray();

        compilation = CSharpCompilation.Create(
            "MethodBodyBench",
            [tree],
            references,
            new(OutputKind.DynamicallyLinkedLibrary));

        analyzers = [new MismatchAnalyzer()];

        var errors = compilation
            .GetDiagnostics()
            .Where(_ => _.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(
                "Benchmark source does not compile: " +
                string.Join(Environment.NewLine, errors));
        }

        var reported = Run();
        if (reported.Length > 0)
        {
            throw new InvalidOperationException(
                "Benchmark source is expected to be clean: " +
                string.Join(Environment.NewLine, reported));
        }
    }

    // See AnalyzerBenchmarks.Cleanup.
    [GlobalCleanup]
    public void Cleanup()
    {
        compilation = null!;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // A clone, because the compilation caches its diagnostics after Setup's call and
    // would otherwise measure a lookup. WithAnalyzers binds a fresh copy too, so the
    // difference between the two is what the analyzer adds.
    [Benchmark(Baseline = true)]
    public int CompileOnly() =>
        compilation.Clone().GetDiagnostics().Length;

    [Benchmark]
    public int Analyze() =>
        Run().Length;

    ImmutableArray<Diagnostic> Run() =>
        compilation
            .WithAnalyzers(analyzers)
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();

    static string BuildSource(int groups)
    {
        var builder = new StringBuilder();
        builder.AppendLine(
            """
            using System;
            using System.Collections.Generic;
            using System.Diagnostics.CodeAnalysis;
            using System.Linq;
            using System.Text;

            public class Target
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string Pattern { get; set; } = "";
                public void ConsumeRegex([StringSyntax(StringSyntaxAttribute.Regex)] string value) { }
            }

            public class Holder
            {
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public string RegexValue { get; set; } = "";
                [StringSyntax(StringSyntaxAttribute.Regex)]
                public List<string> RegexValues { get; } = [];
                public string Untyped { get; set; } = "";
                public List<string> Items { get; } = [];
            }

            public class Body
            {
                public void Run(Target target, Holder holder)
                {
                    var builder = new StringBuilder();
                    var names = new List<string>();
            """);
        for (var i = 0; i < groups; i++)
        {
            builder.AppendLine(
                $$"""
                          // group {{i}}
                          var pattern{{i}} = holder.RegexValue;
                          target.ConsumeRegex(pattern{{i}});
                          var name{{i}} = holder.Untyped.Trim();
                          names.Add(name{{i}});
                          builder.Append(name{{i}});
                          var count{{i}} = names.Count;
                          if (count{{i}} == 0 || name{{i}} == null)
                          {
                              Console.WriteLine(name{{i}});
                          }
                          var first{{i}} = holder.Items.Where(_ => _.Length > {{i}}).Select(_ => _.Trim()).FirstOrDefault();
                          foreach (var item in holder.RegexValues)
                          {
                              target.ConsumeRegex(item);
                          }
                  """);
        }

        builder.AppendLine("    }");

        // Small members beside the long one: returns of locals, of an untagged member
        // and of a non-string value, the shapes the SSA009 block action sees most.
        for (var i = 0; i < groups; i++)
        {
            builder.AppendLine(
                $$"""

                      public string Describe{{i}}(Holder holder)
                      {
                          var text = holder.Untyped;
                          return text;
                      }

                      public int Count{{i}}(Holder holder)
                      {
                          var total = holder.Items.Count + {{i}};
                          return total;
                      }

                      public bool Has{{i}}(string value) =>
                          value.Length > {{i}};
                  """);
        }

        builder.AppendLine("}");
        return builder.ToString();
    }
}
