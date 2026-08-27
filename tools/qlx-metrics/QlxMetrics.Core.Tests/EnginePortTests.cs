using Xunit;

// 1-to-1 ports of cccc's engine unit tests (crates/cccc-core/src/engine.rs).
// Each test here mirrors the Rust #[test] exactly, proving the C# port of the
// engine produces the same scores as cccc on the same IR.

using QlxMetrics.Core;
using Node = QlxMetrics.Core.Node;

namespace QlxMetrics.Core.Tests;

public class EnginePortTests
{
    private static Node.FunctionNode Func(string name, string kind, List<Node> body) => new()
    {
        Name = name,
        Kind = kind,
        Line = 1,
        Body = body,
    };

    private static FileReport Analyze(params Node[] topLevel) => Engine.Analyze("t", topLevel);

    // sumOfPrimes: OUT: for { for { if { continue OUT } } } -> cognitive 7.
    [Fact]
    public void sonar_sum_of_primes_is_7()
    {
        var innerIf = new Node.BranchNode
        {
            Test = new List<Node>(),
            Then = new List<Node> { new Node.JumpNode { Labeled = true } },
        };
        var innerFor = new Node.LoopNode { Body = new List<Node> { innerIf } };
        var outerFor = new Node.LoopNode { Body = new List<Node> { innerFor } };
        var f = Func("sumOfPrimes", "function", new List<Node> { outerFor });
        Assert.Equal(7, Analyze(f).Functions[0].Cognitive);
    }

    [Fact]
    public void sonar_get_words_is_1()
    {
        var sw = new Node.SwitchNode
        {
            Cases = new List<SwitchCase>
            {
                new() { IsDefault = false },
                new() { IsDefault = false },
                new() { IsDefault = true },
            },
        };
        var r = Analyze(Func("getWords", "function", new List<Node> { sw }));
        Assert.Equal(1, r.Functions[0].Cognitive);
        // base 1 + 2 non-default cases = 3
        Assert.Equal(3, r.Functions[0].Cyclomatic);
    }

    [Fact]
    public void nested_if_adds_nesting()
    {
        var deep = new Node.BranchNode
        {
            Test = new List<Node>(),
            Then = new List<Node>
            {
                new Node.BranchNode
                {
                    Test = new List<Node>(),
                    Then = new List<Node>
                    {
                        new Node.BranchNode { Test = new List<Node>(), Then = new List<Node>() },
                    },
                },
            },
        };
        var r = Analyze(Func("f", "function", new List<Node> { deep }));
        Assert.Equal(6, r.Functions[0].Cognitive); // +1 +2 +3
    }

    [Fact]
    public void else_if_else_are_flat()
    {
        var chain = new Node.BranchNode
        {
            Test = new List<Node>(),
            Then = new List<Node>(),
            Alternate = new Node.BranchNode
            {
                Test = new List<Node>(),
                Then = new List<Node>(),
                Alternate = new Node.GroupNode(),
            },
        };
        var r = Analyze(Func("f", "function", new List<Node> { chain }));
        Assert.Equal(3, r.Functions[0].Cognitive); // if +1, else-if +1, else +1
    }

    [Fact]
    public void logical_sequences()
    {
        var innerAnd = new Node.LogicalNode
        {
            Op = LogicalOp.And,
            Operands = new List<Node> { new Node.GroupNode(), new Node.GroupNode(), new Node.GroupNode() },
        };
        var outerOr = new Node.LogicalNode
        {
            Op = LogicalOp.Or,
            Operands = new List<Node> { innerAnd, new Node.GroupNode() },
        };
        var branch = new Node.BranchNode { Test = new List<Node> { outerOr }, Then = new List<Node>() };
        var r = Analyze(Func("f", "function", new List<Node> { branch }));
        Assert.Equal(3, r.Functions[0].Cognitive);
        // cyc: base1 + if1 + (&& has 3 operands => +2) + (|| has 2 => +1) = 5
        Assert.Equal(5, r.Functions[0].Cyclomatic);
    }

    [Fact]
    public void null_guard_adds_only_a_cyclomatic_path()
    {
        var r = Analyze(Func("f", "function", new List<Node>
        {
            new Node.NullGuardNode { Body = new List<Node> { new Node.CallNode() } },
        }));
        Assert.Equal(0, r.Functions[0].Cognitive);
        Assert.Equal(2, r.Functions[0].Cyclomatic); // base 1 + optional path 1
    }

    [Fact]
    public void recursion_adds_one()
    {
        var body = new List<Node>
        {
            new Node.BranchNode { Test = new List<Node>(), Then = new List<Node>() },
            new Node.CallNode { Callee = "fib" },
        };
        var r = Analyze(Func("fib", "function", body));
        Assert.Equal(2, r.Functions[0].Cognitive); // if +1, recursion +1
    }

    [Fact]
    public void nested_function_is_independent_unit()
    {
        var inner = Func("inner", "function", new List<Node>
        {
            new Node.BranchNode { Test = new List<Node>(), Then = new List<Node>() },
        });
        var outer = Func("outer", "function", new List<Node> { inner });
        var r = Analyze(outer);
        Assert.Equal(0, r.Functions[0].Cognitive);                 // child excluded from parent
        Assert.Equal(1, r.Functions[0].Children[0].Cognitive);     // child's own score
    }

    [Fact]
    public void file_total_sums_all_functions()
    {
        var a = Func("a", "function", new List<Node>
        {
            new Node.BranchNode { Test = new List<Node>(), Then = new List<Node>() },
        });
        var b = Func("b", "function", new List<Node>
        {
            new Node.BranchNode { Test = new List<Node>(), Then = new List<Node>() },
        });
        Assert.Equal(2, Analyze(a, b).Cognitive);
    }

    [Fact]
    public void module_level_code_is_scored_too()
    {
        var r = Analyze(new Node.BranchNode { Test = new List<Node>(), Then = new List<Node>() });
        Assert.Equal(1, r.Cognitive);
        Assert.Equal(1, r.Cyclomatic);
        Assert.Empty(r.Functions);
    }
}
