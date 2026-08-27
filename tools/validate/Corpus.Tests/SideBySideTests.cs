// Full side-by-side trace: for each file, print ours vs sonar (cog + cyclo)
// for every method-like unit, so remaining deltas are visible in one place.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using QlxMetrics;
using QlxMetrics.Core;
using SonarAnalyzer.CSharp.Metrics;
using Xunit;
using Xunit.Abstractions;

namespace Corpus.Tests;

public class SideBySideTests
{
    private readonly ITestOutputHelper _out;
    public SideBySideTests(ITestOutputHelper o) => _out = o;

    [Theory]
    [InlineData("CSharpAdapter.cs")]
    [InlineData("VisualBasicAdapter.cs")]
    [InlineData("Program.cs")]
    public void Side_by_side(string fileName)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "qlx-metrics", "qlx-metrics", fileName));
        var src = File.ReadAllText(path);
        var tree = CSharpSyntaxTree.ParseText(src);
        var root = tree.GetRoot();
        var report = Engine.Analyze(fileName, CSharpAdapter.Lower(tree));

        var ours = new Dictionary<(string, int), (int cog, int cyc)>();
        void Walk(List<FunctionReport> list)
        {
            foreach (var f in list) { ours[(f.Name, f.Line)] = (f.Cognitive, f.Cyclomatic); Walk(f.Children); }
        }
        Walk(report.Functions);

        var lines = new List<string>();
        foreach (var m in root.DescendantNodesAndSelf().OfType<MethodDeclarationSyntax>())
        {
            var name = m.Identifier.Text;
            var line = m.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var key = (name, line);
            var cog = CSharpCognitiveComplexityMetric.GetComplexity(m).Complexity;
            var cyc = CSharpCyclomaticComplexityMetric.GetComplexity(m).Complexity;
            var ok = ours.TryGetValue(key, out var o);
            lines.Add($"{fileName}:{line} {name,-18} cog ours={(ok ? o.cog.ToString() : "-")} sonar={cog}   cyclo ours={(ok ? o.cyc.ToString() : "-")} sonar={cyc}");
        }
        _out.WriteLine(string.Join("\n", lines));
    }
}
