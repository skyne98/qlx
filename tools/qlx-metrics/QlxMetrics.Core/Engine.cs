// 1-to-1 port of cccc's scoring engine (crates/cccc-core/src/engine.rs).
//
// Cognitive Complexity (SonarSource / G. Ann Campbell):
//   - +1 and +nesting bonus for: branch, ternary, switch, loop, catch.
//   - +1 flat (no bonus) for: else / else-if, labelled jumps, each logical
//     sequence, and recursion (a call to the nearest enclosing function).
//   - Nesting increases inside branch/ternary/switch/loop/catch bodies and
//     nested function bodies.
// Cyclomatic Complexity (McCabe):
//   - Base 1 per function; +1 for each branch, ternary, loop, non-default
//     case, catch, explicit null guard, and each logical operator (one per
//     extra operand in a Logical node).

namespace QlxMetrics.Core;

public sealed class FunctionReport
{
    public string Name = "";
    public string Kind = "";
    public int Line;
    public int Cognitive;
    public int Cyclomatic;
    public List<FunctionReport> Children = new();
}

public sealed class FileReport
{
    public string Path = "";
    public int Cognitive;
    public int Cyclomatic;
    public List<FunctionReport> Functions = new();
    public List<string> ParseErrors = new();
}

/// An in-progress accumulator for one function-like unit (or the module root).
internal sealed class Frame
{
    public string Name = "";
    public string Kind = "";
    public int Line;
    public int Cognitive;
    public int Cyclomatic;
    public int Nesting;
    /// Sonar .NET counts recursion once per function (a consumed flag),
    /// not once per recursive call site.
    public bool RecursionCounted;
    public List<FunctionReport> Children = new();
}

public sealed class Engine
{
    /// stack[0] is always the module frame; deeper entries are functions.
    private readonly List<Frame> _stack = new();

    public Engine()
    {
        _stack.Add(new Frame { Name = "<module>", Kind = "module", Line = 1 });
    }

    private Frame Top => _stack[^1];
    private int TopNesting => _stack[^1].Nesting;

    private void AddCognitive(int amount) => Top.Cognitive += amount;
    private void AddCyclomatic() => Top.Cyclomatic += 1;
    private void EnterNesting() => Top.Nesting += 1;
    private void LeaveNesting() => Top.Nesting -= 1;

    private void Walk(IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes) Visit(node);
    }

    /// The structural increment shared by loops, switch, and catch: +1 plus the
    /// nesting bonus to cognitive, optionally a cyclomatic point, then the body
    /// with nesting raised by one. (switch passes false — the switch itself is
    /// not a McCabe decision point; its cases are.)
    private void Nested(bool addCyclomatic, IReadOnlyList<Node> body)
    {
        var n = TopNesting;
        AddCognitive(1 + n);
        if (addCyclomatic) AddCyclomatic();
        EnterNesting();
        Walk(body);
        LeaveNesting();
    }

    private void Visit(Node node)
    {
        switch (node)
        {
            case Node.FunctionNode f:
                VisitFunction(f);
                break;
            case Node.BranchNode b:
                VisitBranch(b);
                break;
            case Node.ConditionalNode c:
            {
                var n = TopNesting;
                AddCognitive(1 + n);
                AddCyclomatic();
                Walk(c.Test);
                EnterNesting();
                Walk(c.Then);
                Walk(c.Alternate);
                LeaveNesting();
                break;
            }
            case Node.LoopNode l:
                Nested(true, l.Body);
                break;
            case Node.CatchNode c:
                Nested(c.CountCyclomatic, c.Body);
                break;
            case Node.GotoNode:
                AddCognitive(1 + TopNesting);
                break;
            case Node.NestingNode n:
                EnterNesting();
                Walk(n.Body);
                LeaveNesting();
                break;
            case Node.SwitchNode s:
            {
                var n = TopNesting;
                AddCognitive(1 + n);
                EnterNesting();
                foreach (var case_ in s.Cases)
                {
                    if (!case_.IsDefault) AddCyclomatic(); // a non-default case is a decision point
                    Walk(case_.Body);
                }
                LeaveNesting();
                break;
            }
            case Node.JumpNode j:
                if (j.Labeled) AddCognitive(1);
                break;
            case Node.LogicalNode lg:
                VisitLogical(lg);
                break;
            case Node.NullGuardNode ng:
                AddCyclomatic();
                Walk(ng.Body);
                break;
            case Node.CallNode call:
                VisitCall(call.Callee);
                break;
            case Node.GroupNode g:
                Walk(g.Children);
                break;
            default:
                throw new InvalidOperationException($"unknown node {node.GetType()}");
        }
    }

    private void VisitFunction(Node.FunctionNode func)
    {
        _stack.Add(new Frame
        {
            Name = func.Name,
            Kind = func.Kind,
            Line = func.Line,
            Cyclomatic = 1, // McCabe base
        });
        Walk(func.Body);
        var frame = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        var report = new FunctionReport
        {
            Name = frame.Name,
            Kind = frame.Kind,
            Line = frame.Line,
            Cognitive = frame.Cognitive,
            Cyclomatic = frame.Cyclomatic,
            Children = frame.Children,
        };
        Top.Children.Add(report);
    }

    /// if consequent gets a nesting bonus; the alternate (else / else-if) is
    /// scored flat — one cognitive point, no bonus.
    private void VisitBranch(Node.BranchNode branch)
    {
        var n = TopNesting;
        AddCognitive(1 + n);
        AddCyclomatic();
        Walk(branch.Test);
        EnterNesting();
        Walk(branch.Then);
        LeaveNesting();
        VisitAlternate(branch.Alternate);
    }

    private void VisitAlternate(Node? alternate)
    {
        if (alternate is null) return;
        if (alternate is Node.BranchNode branch)
        {
            // else-if: its own decision (cyclomatic +1), flat cognitive +1.
            AddCognitive(1);
            AddCyclomatic();
            Walk(branch.Test);
            EnterNesting();
            Walk(branch.Then);
            LeaveNesting();
            VisitAlternate(branch.Alternate);
        }
        else
        {
            // plain else: flat cognitive +1, body nested.
            AddCognitive(1);
            EnterNesting();
            Visit(alternate);
            LeaveNesting();
        }
    }

    /// One cognitive point for the sequence; one cyclomatic point per operator
    /// (i.e. per extra operand). Operands are walked for nested constructs.
    private void VisitLogical(Node.LogicalNode logical)
    {
        AddCognitive(1);
        for (var i = 1; i < logical.Operands.Count; i++) AddCyclomatic();
        Walk(logical.Operands);
    }

    private void VisitCall(string? callee)
    {
        if (callee is not null && Top.Kind != "module" && Top.Name == callee && !Top.RecursionCounted)
        {
            AddCognitive(1); // recursion, counted once per function (Sonar .NET)
            Top.RecursionCounted = true;
        }
    }

    /// Score a module's worth of IR (nodes is module-level code). Equivalent to
    /// cccc's `analyze` (crates/cccc-core/src/engine.rs).
    public static FileReport Analyze(string path, IReadOnlyList<Node> nodes, List<string>? parseErrors = null)
    {
        var engine = new Engine();
        engine.Walk(nodes);

        var module = engine._stack[0];
        var functions = module.Children;
        var cognitive = module.Cognitive;
        var cyclomatic = module.Cyclomatic;
        SumTree(functions, ref cognitive, ref cyclomatic);

        return new FileReport
        {
            Path = path,
            Cognitive = cognitive,
            Cyclomatic = cyclomatic,
            Functions = functions,
            ParseErrors = parseErrors ?? new List<string>(),
        };
    }

    /// Sum every function (all depths) into the running totals.
    private static void SumTree(IReadOnlyList<FunctionReport> fns, ref int cog, ref int cyc)
    {
        foreach (var f in fns)
        {
            cog += f.Cognitive;
            cyc += f.Cyclomatic;
            SumTree(f.Children, ref cog, ref cyc);
        }
    }
}
