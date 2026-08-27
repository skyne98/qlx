// Validation harness: diffs qlx's C#/VB complexity port against SonarSource's
// own public metric helpers (CSharpCognitiveComplexityMetric /
// VisualBasicCognitiveComplexityMetric). The Sonar helpers are the oracle.
//
// IMPORTANT: this project is DEV-ONLY. It references SonarAnalyzer packages
// (Source-Available License) and is never shipped or used at qlx runtime.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;
using QlxMetrics;
using QlxMetrics.Core;
using SonarAnalyzer.CSharp.Metrics;
using SonarAnalyzer.VisualBasic.Metrics;
using S = SonarAnalyzer;
using Xunit;
using FunctionReport = QlxMetrics.Core.FunctionReport;

namespace Corpus.Tests;

public class SonarDiffTests
{
    // ---- corpus ---------------------------------------------------------
    public static IEnumerable<object[]> CsFiles() =>
        Directory.EnumerateFiles(RepoToolsPath(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains("obj") && !f.Contains("bin"))
            .Select(f => new object[] { f });

    private static string RepoToolsPath() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));

    // ---- helpers --------------------------------------------------------
    private static Dictionary<(string, int), int> ComputeOursCsharp(List<FunctionReport> functions, bool cyclomatic)
    {
        var map = new Dictionary<(string, int), int>();
        void Walk(List<FunctionReport> list)
        {
            foreach (var f in list)
            {
                map[(f.Name, f.Line)] = cyclomatic ? f.Cyclomatic : f.Cognitive;
                Walk(f.Children);
            }
        }
        Walk(functions);
        return map;
    }

    private static Dictionary<(string, int), int> ComputeSonarCsharp(SyntaxTree tree)
    {
        var map = new Dictionary<(string, int), int>();
        var root = tree.GetRoot();

        void Add(SyntaxNode node, string name)
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            map[(name, line)] = CSharpCognitiveComplexityMetric.GetComplexity(node).Complexity;
        }

        foreach (var node in root.DescendantNodesAndSelf().OfType<MemberDeclarationSyntax>())
        {
            switch (node)
            {
                case MethodDeclarationSyntax m:
                    Add(m, m.Identifier.Text);
                    break;
                case ConstructorDeclarationSyntax c:
                    Add(c, c.Identifier.Text);
                    break;
                case DestructorDeclarationSyntax d:
                    Add(d, "~" + d.Identifier.Text);
                    break;
                case OperatorDeclarationSyntax o:
                    Add(o, "op_" + o.OperatorToken.Text);
                    break;
                case ConversionOperatorDeclarationSyntax cv:
                    Add(cv, "conversion");
                    break;
                case PropertyDeclarationSyntax p when p.AccessorList != null:
                    foreach (var a in p.AccessorList.Accessors)
                        Add(a.Body ?? (SyntaxNode)a.ExpressionBody ?? p, $"{p.Identifier.Text}.{a.Keyword.Text}");
                    break;
            }
        }
        foreach (var lf in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            Add(lf, lf.Identifier.Text);
        // expression-bodied properties (no accessor list): scored as their own unit
        foreach (var p in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
        {
            if (p.AccessorList == null && p.ExpressionBody != null)
            {
                var line = p.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                map[($"{p.Identifier.Text}.get", line)] = CSharpCognitiveComplexityMetric.GetComplexity(p).Complexity;
            }
        }
        return map;
    }

    private static Dictionary<(string, int), int> ComputeSonarCsharpCyclo(SyntaxTree tree)
    {
        var map = new Dictionary<(string, int), int>();
        var root = tree.GetRoot();
        void Add(SyntaxNode node, string name)
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            map[(name, line)] = CSharpCyclomaticComplexityMetric.GetComplexity(node).Complexity;
        }
        foreach (var node in root.DescendantNodesAndSelf().OfType<MemberDeclarationSyntax>())
        {
            switch (node)
            {
                case MethodDeclarationSyntax m: Add(m, m.Identifier.Text); break;
                case ConstructorDeclarationSyntax c: Add(c, c.Identifier.Text); break;
                case DestructorDeclarationSyntax d: Add(d, "~" + d.Identifier.Text); break;
                case OperatorDeclarationSyntax o: Add(o, "op_" + o.OperatorToken.Text); break;
                case ConversionOperatorDeclarationSyntax cv: Add(cv, "conversion"); break;
                case PropertyDeclarationSyntax p when p.AccessorList != null:
                    foreach (var a in p.AccessorList.Accessors)
                        Add(a.Body ?? (SyntaxNode)a.ExpressionBody ?? p, $"{p.Identifier.Text}.{a.Keyword.Text}");
                    break;
            }
        }
        foreach (var lf in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            Add(lf, lf.Identifier.Text);
        return map;
    }

    private static List<string> DiffCsharp(string source, string label)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var report = Engine.Analyze(label, CSharpAdapter.Lower(tree));
        var oursCog = ComputeOursCsharp(report.Functions, cyclomatic: false);
        var oursCyclo = ComputeOursCsharp(report.Functions, cyclomatic: true);
        var sonarCog = ComputeSonarCsharp(tree);
        var sonarCyclo = ComputeSonarCsharpCyclo(tree);
        var diffs = new List<string>();
        foreach (var (key, sonarValue) in sonarCog.OrderBy(kv => kv.Key.Item2).ThenBy(kv => kv.Key.Item1))
        {
            var ok = oursCog.TryGetValue(key, out var oursValue);
            if (!ok)
                diffs.Add($"{label}:{key.Item2} [{key.Item1}] MISSING in ours (sonar cog={sonarValue})");
            else if (oursValue != sonarValue)
                diffs.Add($"{label}:{key.Item2} [{key.Item1}] ours cog={oursValue} sonar cog={sonarValue}");
        }
        foreach (var (key, sonarValue) in sonarCyclo.OrderBy(kv => kv.Key.Item2).ThenBy(kv => kv.Key.Item1))
        {
            var ok = oursCyclo.TryGetValue(key, out var oursValue);
            if (!ok)
                diffs.Add($"{label}:{key.Item2} [{key.Item1}] MISSING cyclo (sonar={sonarValue})");
            else if (oursValue != sonarValue)
                diffs.Add($"{label}:{key.Item2} [{key.Item1}] ours cyclo={oursValue} sonar cyclo={sonarValue}");
        }
        foreach (var (key, oursValue) in oursCyclo)
        {
            if (!sonarCog.ContainsKey(key) && !sonarCyclo.ContainsKey(key))
                diffs.Add($"{label}:{key.Item2} [{key.Item1}] EXTRA in ours (ours cyclo={oursValue})");
        }
        return diffs;
    }

    // ---- real corpus ----------------------------------------------------
    [Theory]
    [MemberData(nameof(CsFiles))]
    public void Real_csharp_matches_sonar(string path)
    {
        var source = File.ReadAllText(path);
        var diffs = DiffCsharp(source, Path.GetFileName(path));
        Assert.True(diffs.Count == 0, string.Join("\n", diffs));
    }

    // ---- battery of constructs -----------------------------------------
    [Fact]
    public void Battery_matches_sonar()
    {
        var diffs = new List<string>();
        foreach (var (src, name) in Battery.All())
        {
            diffs.AddRange(DiffCsharp(src, name));
            diffs.AddRange(DiffVisualBasic(VbBattery.Samples.FirstOrDefault(x => x.name == name).source ?? "", name));
        }
        Assert.True(diffs.Count == 0, string.Join("\n", diffs));
    }

    private static List<string> DiffVisualBasic(string source, string label)
    {
        if (string.IsNullOrEmpty(source)) return new List<string>();
        var tree = VisualBasicSyntaxTree.ParseText(source);
        var oursMap = new Dictionary<(string, int), int>();
        void Walk(List<FunctionReport> list)
        {
            foreach (var f in list) { oursMap[(f.Name, f.Line)] = f.Cognitive; Walk(f.Children); }
        }
        Walk(Engine.Analyze(label, VisualBasicAdapter.Lower(tree)).Functions);

        var diffs = new List<string>();
        var root = tree.GetRoot();
        void Check(SyntaxNode node, string name)
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var sonar = VisualBasicCognitiveComplexityMetric.GetComplexity(node).Complexity;
            var ok = oursMap.TryGetValue((name, line), out var ours);
            if (!ok) diffs.Add($"{label}:{line} [{name}] MISSING (sonar={sonar})");
            else if (ours != sonar) diffs.Add($"{label}:{line} [{name}] ours={ours} sonar={sonar}");
        }

        foreach (var m in root.DescendantNodes().OfType<MethodBlockSyntax>())
            Check(m, m.SubOrFunctionStatement.Identifier.Text);
        foreach (var c in root.DescendantNodes().OfType<ConstructorBlockSyntax>())
            Check(c, "New");
        return diffs;
    }
}
