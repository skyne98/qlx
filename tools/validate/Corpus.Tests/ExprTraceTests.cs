// Debug: exact increment-level diff for one method, ours vs sonar.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using QlxMetrics;
using QlxMetrics.Core;
using SonarAnalyzer.CSharp.Metrics;
using Xunit;
using Xunit.Abstractions;

namespace Corpus.Tests;

public class ExprTraceTests
{
    private readonly ITestOutputHelper _out;
    public ExprTraceTests(ITestOutputHelper o) => _out = o;

    [Theory]
    [InlineData("CSharpAdapter.cs", "Expr")]
    [InlineData("VisualBasicAdapter.cs", "Expr")]
    [InlineData("VisualBasicAdapter.cs", "Stmt")]
    [InlineData("VisualBasicAdapter.cs", "LowerMembers")]
    public void Trace(string file, string method)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "qlx-metrics", "qlx-metrics", file));
        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
        var root = tree.GetRoot();
        var m = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
            .First(x => x.Identifier.Text == method);

        var sonarCog = CSharpCognitiveComplexityMetric.GetComplexity(m);
        var sonarCyc = CSharpCyclomaticComplexityMetric.GetComplexity(m);
        _out.WriteLine($"== {file}:{method} ==");
        _out.WriteLine("sonar cognitive increments:");
        foreach (var loc in sonarCog.Locations)
            _out.WriteLine($"  line {loc.Location.GetLineSpan().StartLinePosition.Line + 1}: {loc.Message}");
        _out.WriteLine($"sonar: cog={sonarCog.Complexity} cyclo={sonarCyc.Complexity}");

        var report = Engine.Analyze("t", CSharpAdapter.Lower(tree));
        var f = FindFn(report.Functions, method);
        _out.WriteLine($"ours: cog={f!.Cognitive} cyclo={f.Cyclomatic}");
        void Dump(List<FunctionReport> list, string indent)
        {
            foreach (var x in list)
            {
                _out.WriteLine($"{indent}{x.Kind} {x.Name} line={x.Line} cog={x.Cognitive} cyc={x.Cyclomatic}");
                Dump(x.Children, indent + "  ");
            }
        }
        Dump(f.Children, "  ");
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
