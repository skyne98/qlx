// qlx-metrics — Roslyn-backed complexity engine for qlx.
//
// Usage: qlx-metrics <file>...
//
// Reads .cs and .vb source files, lowers them to the shared complexity IR
// (a 1-to-1 port of cccc's engine), and prints JSON on stdout in the same
// shape as cccc, so qlx can merge .NET results with cccc results.

using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.VisualBasic;
using QlxMetrics;
using QlxMetrics.Core;
using Node = QlxMetrics.Core.Node;

if (args.Length == 0)
{
    Console.Error.WriteLine("qlx-metrics: no input files");
    Environment.Exit(2);
}

var results = new List<FileReport>();
foreach (var file in args)
{
    // File.ReadAllText detects byte-order marks, so UTF-8/UTF-16 files parse
    // correctly. Unsupported extensions are reported, not dropped.
    var text = System.IO.File.ReadAllText(file);
    var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
    List<Node>? nodes = null;
    var errors = new List<string>();

    if (ext is ".cs" or ".csx")
    {
        var tree = CSharpSyntaxTree.ParseText(text, path: file);
        errors.AddRange(tree.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString()));
        nodes = CSharpAdapter.Lower(tree);
    }
    else if (ext is ".vb" or ".vbhtml" or ".vbs")
    {
        var tree = VisualBasicSyntaxTree.ParseText(text, path: file);
        errors.AddRange(tree.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString()));
        nodes = VisualBasicAdapter.Lower(tree);
    }
    else
    {
        results.Add(new FileReport { Path = file, ParseErrors = { $"{ext} not supported" } });
        continue;
    }

    results.Add(Engine.Analyze(file, nodes!, errors));
}

// ---- summary stats over per-function cognitive / cyclomatic ----
int FuncCount(List<FunctionReport> fns, Action<FunctionReport> visit)
{
    var n = 0;
    void Walk(List<FunctionReport> list)
    {
        foreach (var f in list) { visit(f); n++; Walk(f.Children); }
    }
    Walk(fns);
    return n;
}

var cogValues = new List<int>();
var cycValues = new List<int>();
var parseErrors = 0;
var parseErrorFiles = new HashSet<string>(StringComparer.Ordinal);
var functionCount = 0;

foreach (var r in results)
{
    if (r.ParseErrors.Count > 0)
    {
        parseErrors += r.ParseErrors.Count;
        parseErrorFiles.Add(r.Path);
    }
    functionCount += FuncCount(r.Functions, f =>
    {
        cogValues.Add(f.Cognitive);
        cycValues.Add(f.Cyclomatic);
    });
}

static Stats StatsOf(List<int> vals)
{
    var sorted = vals.OrderBy(v => v).ToList();
    var count = sorted.Count;
    return new Stats(
        sorted.Sum(),
        count > 0 ? sorted[^1] : 0,
        count > 0 ? sorted[count / 2] : 0,
        count > 0 ? Pct(sorted, 0.90) : 0,
        count > 0 ? Pct(sorted, 0.95) : 0);
}

var payload = new
{
    files = results.Select(r => new
    {
        path = r.Path,
        cognitive = r.Cognitive,
        cyclomatic = r.Cyclomatic,
        functions = Flatten(r.Functions),
    }),
    summary = new
    {
        file_count = results.Count,
        function_count = functionCount,
        parse_error_count = parseErrors,
        parse_error_file_count = parseErrorFiles.Count,
        cognitive = StatsOf(cogValues),
        cyclomatic = StatsOf(cycValues),
    },
};

Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = false }));

static int Pct(List<int> sorted, double p)
{
    if (sorted.Count == 0) return 0;
    var idx = (int)Math.Ceiling(p * sorted.Count) - 1;
    return sorted[Math.Max(0, Math.Min(sorted.Count - 1, idx))];
}

static List<object> Flatten(List<FunctionReport> fns)
{
    var out_ = new List<object>();
    void Walk(List<FunctionReport> list)
    {
        foreach (var f in list)
        {
            out_.Add(new
            {
                name = f.Name,
                kind = f.Kind,
                line = f.Line,
                cognitive = f.Cognitive,
                cyclomatic = f.Cyclomatic,
                children = Flatten(f.Children),
            });
            Walk(f.Children);
        }
    }
    Walk(fns);
    return out_;
}

record Stats(int Sum, int Max, int Median, int P90, int P95);
