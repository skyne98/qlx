namespace Corpus.Tests;

public static class Battery
{
    public static IEnumerable<(string name, string source)> All() => new List<(string, string)>
    {
        ("if_else_chain", """
            public class C {
              public int F(int x) {
                if (x > 0) return 1;
                else if (x > 5) return 2;
                else if (x > 9) return 3;
                else return 0;
              }
            }
            """),
        ("nested_ifs", """
            public class C {
              public int F(int a, int b, int c) {
                if (a > 0) {
                  if (b > 0) {
                    if (c > 0) return 7;
                  }
                }
                return 0;
              }
            }
            """),
        ("ternaries", """
            public class C {
              public int F(int a, int b, int c) =>
                a > 0 ? (b > 0 ? c : 1) : (c > 0 ? b : 0);
            }
            """),
        ("loops", """
            public class C {
              public int F(int n) {
                int s = 0;
                for (int i = 0; i < n; i++) s += i;
                foreach (var x in new int[] {1,2}) s += x;
                while (s > 100) s--;
                do { s++; } while (s < 10);
                return s;
              }
            }
            """),
        ("switch_statement", """
            public class C {
              public string F(int x) {
                switch (x) {
                  case 0: return "zero";
                  case 1: return "one";
                  case 2: case 3: return "few";
                  default: return "many";
                }
              }
            }
            """),
        ("switch_expression", """
            public class C {
              public string F(int x) => x switch {
                0 => "zero",
                1 or 2 => "low",
                _ => "other"
              };
            }
            """),
        ("logical_ops", """
            public class C {
              public bool F(bool a, bool b, bool c, int? d) =>
                a && b && c || (d ?? 0) > 1;
            }
            """),
        ("null_guards", """
            public class C {
              public int F(string? s) => s?.Trim()?.Length ?? 0;
            }
            """),
        ("catch_finally", """
            public class C {
              public int F() {
                try { return 1; }
                catch (System.Exception e) when (e.Message.Length > 0) { return 2; }
                catch { return 3; }
                finally { System.Console.WriteLine("done"); }
              }
            }
            """),
        ("patterns", """
            public class C {
              public bool F(object o) {
                if (o is int i && i > 0) return true;
                if (o is string s and { Length: > 0 }) return true;
                return o is not null or false;
              }
            }
            """),
        ("lambdas", """
            using System;
            public class C {
              public Func<int, int> F(int n) {
                int baseVal = n;
                return x => {
                  if (x > baseVal) {
                    return x * 2;
                  }
                  return x;
                };
              }
            }
            """),
        ("local_functions", """
            public class C {
              public int F(int n) {
                int Local(int y) {
                  if (y > 0) return y;
                  return 0;
                }
                return Local(n);
              }
            }
            """),
        ("recursion", """
            public class C {
              public int Fib(int n) {
                if (n < 2) return n;
                return Fib(n - 1) + Fib(n - 2);
              }
            }
            """),
        ("goto_labeled", """
            public class C {
              public int F(int n) {
                int i = 0;
              OUTER:
                for (int j = 0; j < n; j++) {
                  if (i > 10) goto DONE;
                  i++;
                }
                goto OUTER;
              DONE:
                return i;
              }
            }
            """),
        ("expression_bodied", """
            public class C {
              public bool A(bool b) => b;
              public int P { get; init; } = 5;
              public int Q => P > 0 ? P : 0;
            }
            """),
        ("coalesce_fold", """
            public class C {
              public int F(int? a, int? b, int? c, int d) {
                int x = a ?? b ?? c ?? d;
                if (x > 0) return x;
                return 0;
              }
            }
            """),
    };
}

public static class VbBattery
{
    public static readonly (string name, string source)[] Samples =
    {
        ("vb_if_else", """
            Module M
              Function F(x As Integer) As Integer
                If x > 0 Then
                  If x > 5 Then
                    Return 2
                  End If
                  Return 1
                ElseIf x > 9 Then
                  Return 3
                Else
                  Return 0
                End If
              End Function
            End Module
            """),
        ("vb_select", """
            Module M
              Function F(x As Integer) As String
                Select Case x
                  Case 0
                    Return "zero"
                  Case 1, 2
                    Return "low"
                  Case Else
                    Return "other"
                End Select
              End Function
            End Module
            """),
        ("vb_loops", """
            Module M
              Function F(n As Integer) As Integer
                Dim s As Integer = 0
                For i As Integer = 0 To n
                  s += i
                Next
                For Each x In {1, 2, 3}
                  s += x
                Next
                While s > 100
                  s -= 1
                End While
                Do While s < 10
                  s += 1
                Loop
                Return s
              End Function
            End Module
            """),
        ("vb_ternary", """
            Module M
              Function F(a As Integer, b As Integer, c As Integer) As Integer
                Return If(a > 0, If(b > 0, c, 1), If(c > 0, b, 0))
              End Function
            End Module
            """),
        ("vb_logical", """
            Module M
              Function F(a As Boolean, b As Boolean, c As Boolean) As Boolean
                Return a AndAlso b AndAlso c
              End Function
            End Module
            """),
        ("vb_catch", """
            Module M
              Function F() As Integer
                Try
                  Return 1
                Catch ex As System.Exception
                  Return 2
                Finally
                End Try
              End Function
            End Module
            """),
        ("vb_recursion", """
            Module M
              Function Fib(n As Integer) As Integer
                If n < 2 Then
                  Return n
                End If
                Return Fib(n - 1) + Fib(n - 2)
              End Function
            End Module
            """),
    };
}
