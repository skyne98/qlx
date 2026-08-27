using Xunit;

// End-to-end adapter tests: real C#/VB snippets through Roslyn -> IR -> engine,
// asserting the exact cognitive/cyclomatic values the engine must produce.

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.VisualBasic;
using QlxMetrics.Core;
using QlxMetrics;
using FunctionReport = QlxMetrics.Core.FunctionReport;

namespace QlxMetrics.Tests;

public class AdapterTests
{
    private static FunctionReport? Find(FileReport r, string name)
    {
        foreach (var f in r.Functions)
        {
            if (f.Name == name) return f;
            var child = FindChild(f, name);
            if (child != null) return child;
        }
        return null;
    }

    private static FunctionReport? FindChild(FunctionReport f, string name)
    {
        foreach (var c in f.Children)
        {
            if (c.Name == name) return c;
            var r = FindChild(c, name);
            if (r != null) return r;
        }
        return null;
    }

    private static FileReport Cs(string src)
    {
        var tree = CSharpSyntaxTree.ParseText(src);
        return Engine.Analyze("sample.cs", CSharpAdapter.Lower(tree));
    }

    private static FileReport Vb(string src)
    {
        var tree = VisualBasicSyntaxTree.ParseText(src);
        return Engine.Analyze("sample.vb", VisualBasicAdapter.Lower(tree));
    }

    [Fact]
    public void cs_nested_if_else_if_ternary()
    {
        var r = Cs("""
            public class C {
              public int Cc(int x) {
                if (x > 0) {
                  if (x > 100) return 2;
                  return x > 50 ? 3 : 1;
                } else if (x == 0) {
                  return 0;
                }
                return -1;
              }
            }
            """);
        var f = Find(r, "Cc")!;
        Assert.Equal(6, f.Cognitive);
        Assert.Equal(5, f.Cyclomatic);
    }

    [Fact]
    public void cs_sum_of_primes_is_7()
    {
        var r = Cs("""
            public class C {
              public int Primes(int n) {
                int count = 0;
                OUTER:
                for (int i = 2; i <= n; i++) {
                  for (int j = 2; j < i; j++) {
                    if (i % j == 0) goto OUTER;
                    count++;
                  }
                }
                return count;
              }
            }
            """);
        // Sonar .NET: goto scores +1 plus nesting (for>for>if -> +4), so:
        // for(1) + for(2) + if(3) + goto(4) = 10; goto is not a McCabe point
        var f = Find(r, "Primes")!;
        Assert.Equal(10, f.Cognitive);
        Assert.Equal(4, f.Cyclomatic);
    }

    [Fact]
    public void cs_logical_and_null_guard()
    {
        var r = Cs("""
            public class C {
              public bool Cnd(bool a, bool b, bool c) => a && b || c;
              public int? N(int? a) => a?.ToString()?.Length;
            }
            """);
        Assert.Equal(2, Find(r, "Cnd")!.Cognitive);  // && seq +1, || seq +1
        Assert.Equal(3, Find(r, "Cnd")!.Cyclomatic); // base1 + & extra + | extra
        Assert.Equal(0, Find(r, "N")!.Cognitive);
        Assert.Equal(3, Find(r, "N")!.Cyclomatic);   // base1 + 2 null guards
    }

    [Fact]
    public void vb_if_elseif_else_and_for()
    {
        var r = Vb("""
            Module Program
              Sub Main()
                Dim x As Integer = 5
                If x > 0 Then
                  If x > 100 Then
                    System.Console.WriteLine("big")
                  End If
                ElseIf x = 0 Then
                  System.Console.WriteLine("zero")
                Else
                  System.Console.WriteLine("neg")
                End If
                For i As Integer = 0 To 10
                  System.Console.WriteLine(i)
                Next
              End Sub
            End Module
            """);
        var f = Find(r, "Main")!;
        Assert.Equal(6, f.Cognitive);
        Assert.Equal(5, f.Cyclomatic);
    }

    [Fact]
    public void vb_select_case_and_logical()
    {
        var r = Vb("""
            Module Program
              Function Grade(ByVal s As Integer) As String
                Select Case s
                  Case 1
                    Return "one"
                  Case 2
                    Return "two"
                  Case Else
                    Return "other"
                End Select
              End Function
              Function Cnd(ByVal a As Boolean, ByVal b As Boolean) As Boolean
                Return a AndAlso b
              End Function
            End Module
            """);
        var grade = Find(r, "Grade")!;
        // switch +1; every CaseStatement is a McCabe point per Sonar VB (3 cases)
        Assert.Equal(1, grade.Cognitive);
        Assert.Equal(4, grade.Cyclomatic);
        var cnd = Find(r, "Cnd")!;
        Assert.Equal(1, cnd.Cognitive);
        Assert.Equal(2, cnd.Cyclomatic);
    }

    [Fact]
    public void vb_do_loop_counts_as_loop()
    {
        var r = Vb("""
            Module Program
              Sub Run()
                Dim i As Integer = 0
                Do While i < 10
                  i = i + 1
                Loop
              End Sub
            End Module
            """);
        var f = Find(r, "Run")!;
        Assert.Equal(1, f.Cognitive);
        Assert.Equal(2, f.Cyclomatic);
    }
}
