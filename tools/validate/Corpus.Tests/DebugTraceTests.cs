// Debug harness: prints Sonar's exact increment locations for a given source
// next to qlx's lowering, for precise diffing during reconciliation.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using QlxMetrics;
using QlxMetrics.Core;
using SonarAnalyzer.CSharp.Metrics;
using Xunit;
using Xunit.Abstractions;

namespace Corpus.Tests;

public class DebugTraceTests
{
    private readonly ITestOutputHelper _out;
    public DebugTraceTests(ITestOutputHelper o) => _out = o;

    [Fact]
    public void Trace_accessors_method()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "qlx-metrics", "qlx-metrics", "VisualBasicAdapter.cs"));
        var src = File.ReadAllText(path);
        var tree = CSharpSyntaxTree.ParseText(src);
        var root = tree.GetRoot();

        // find the Accessors method
        var m = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .First(x => x.Identifier.Text == "Accessors");

        var sonarCog = CSharpCognitiveComplexityMetric.GetComplexity(m);
        var sonarCyclo = CSharpCyclomaticComplexityMetric.GetComplexity(m);
        _out.WriteLine("== SONAR cognitive increments ==");
        foreach (var loc in sonarCog.Locations)
            _out.WriteLine($"  line {loc.Location.GetLineSpan().StartLinePosition.Line + 1}: {loc.Message}");
        _out.WriteLine($"sonar cog total: {sonarCog.Complexity}");
        _out.WriteLine($"sonar cyclo total: {sonarCyclo.Complexity}");

        var ours = Engine.Analyze("t", CSharpAdapter.Lower(tree));
        var f = FindFn(ours.Functions, "Accessors");
        _out.WriteLine($"ours cyclo: {f!.Cyclomatic}");
    }

    private static FunctionReport? FindFn(List<FunctionReport> list, string name)
    {
        foreach (var f in list)
        {
            if (f.Name == name) return f;
            var c = FindFn(f.Children, name);
            if (c != null) return c;
        }
        return null;
    }
}
