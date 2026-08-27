// Lowers C# syntax trees into the shared complexity IR.
// Mirrors what the cccc TypeScript/JavaScript front-end (cccc-es) does, but on
// Roslyn C# syntax. Only constructs that affect Cognitive/Cyclomatic complexity
// are emitted; everything else collapses into Group.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using QlxMetrics.Core;
using Node = QlxMetrics.Core.Node;

namespace QlxMetrics;

public static class CSharpAdapter
{
    public static List<Node> Lower(Microsoft.CodeAnalysis.SyntaxTree tree)
    {
        var root = (CompilationUnitSyntax)tree.GetRoot();
        var nodes = new Lowerer().Members(root.Members);
        // Top-level local functions fold into the module frame (Sonar .NET model).
        foreach (var member in root.Members)
        {
            if (member is GlobalStatementSyntax gs && gs.Statement is LocalFunctionStatementSyntax lf)
            {
                nodes.Add(new Node.NestingNode
                {
                    Body = lf.Body != null
                        ? new Lowerer().Stmts(lf.Body.Statements)
                        : lf.ExpressionBody != null
                            ? new List<Node> { new Lowerer().Expr(lf.ExpressionBody.Expression) }
                            : new List<Node>(),
                });
            }
        }
        return nodes;
    }

    internal sealed class Lowerer
    {
        // ---- members -----------------------------------------------------
        public List<Node> Members(IEnumerable<MemberDeclarationSyntax> members)
        {
            var nodes = new List<Node>();
            foreach (var m in members)
            {
                switch (m)
                {
                    case MethodDeclarationSyntax fn:
                        nodes.Add(Function(fn.Identifier.Text, "method", fn, fn.Body, fn.ExpressionBody, fn.GetLocation()));
                        break;
                    case ConstructorDeclarationSyntax ctor:
                        nodes.Add(Function(ctor.Identifier.Text, "constructor", ctor, ctor.Body, ctor.ExpressionBody, ctor.GetLocation()));
                        break;
                    case DestructorDeclarationSyntax dtor:
                        nodes.Add(Function(dtor.Identifier.Text, "destructor", dtor, dtor.Body, dtor.ExpressionBody, dtor.GetLocation()));
                        break;
                    case OperatorDeclarationSyntax op:
                        nodes.Add(Function("op_" + op.OperatorToken.Text, "operator", op, op.Body, op.ExpressionBody, op.GetLocation()));
                        break;
                    case ConversionOperatorDeclarationSyntax conv:
                        nodes.Add(Function("conversion", "operator", conv, conv.Body, conv.ExpressionBody, conv.GetLocation()));
                        break;
                    case PropertyDeclarationSyntax prop:
                        nodes.AddRange(Accessors(prop.Identifier.Text, prop.AccessorList, prop.ExpressionBody, prop));
                        break;
                    case IndexerDeclarationSyntax idx:
                        nodes.AddRange(Accessors("this[]", idx.AccessorList, idx.ExpressionBody, idx));
                        break;
                    default:
                        nodes.Add(Group(m.ChildNodes()));
                        break;
                }
            }
            return nodes;
        }

        private IEnumerable<Node> Accessors(string name, AccessorListSyntax? list, ArrowExpressionClauseSyntax? expr, MemberDeclarationSyntax owner)
        {
            if (list != null && list.Accessors.Count > 0)
            {
                foreach (var acc in list.Accessors)
                {
                    var which = acc.Keyword.Text == "get" ? "get" : "set";
                    var nodes = acc.Body != null
                        ? Stmts(acc.Body.Statements)
                        : acc.ExpressionBody != null
                            ? new List<Node> { Expr(acc.ExpressionBody.Expression) }
                            : new List<Node>();
                    yield return new Node.FunctionNode
                    {
                        Name = $"{name}.{which}",
                        Kind = "accessor",
                        Line = Line(acc),
                        Body = nodes,
                    };
                }
            }
            else if (expr != null)
            {
                yield return new Node.FunctionNode
                {
                    Name = $"{name}.get",
                    Kind = "accessor",
                    Line = Line(owner),
                    Body = new List<Node> { Expr(expr.Expression) },
                };
            }
        }

        internal Node.FunctionNode Function(string name, string kind, SyntaxNode decl,
            BlockSyntax? body, ArrowExpressionClauseSyntax? expr, Microsoft.CodeAnalysis.Location loc)
        {
            var nodes = body is { } b
                ? Stmts(b.Statements)
                : expr != null
                    ? new List<Node> { Expr(expr.Expression) }
                    : new List<Node>();
            return new Node.FunctionNode { Name = name, Kind = kind, Line = Line(loc), Body = nodes };
        }

        // ---- statements --------------------------------------------------
        public List<Node> Stmts(IEnumerable<StatementSyntax> stmts)
        {
            var nodes = new List<Node>();
            foreach (var s in stmts) nodes.Add(Stmt(s));
            return nodes;
        }

        private Node Stmt(StatementSyntax s)
        {
            switch (s)
            {
                case BlockSyntax b:
                    return Group(b.Statements);
                case IfStatementSyntax ifs:
                    return new Node.BranchNode
                    {
                        Test = new List<Node> { Expr(ifs.Condition) },
                        Then = Wrap(ifs.Statement),
                        Alternate = ifs.Else == null ? null : ElseAlt(ifs.Else),
                    };
                case ForStatementSyntax f:
                    return new Node.LoopNode { Body = Wrap(f.Statement) };
                case ForEachStatementSyntax fe:
                    return new Node.LoopNode { Body = Wrap(fe.Statement) };
                case WhileStatementSyntax w:
                    return new Node.LoopNode { Body = Wrap(w.Statement) };
                case DoStatementSyntax d:
                    return new Node.LoopNode { Body = Wrap(d.Statement) };
                case SwitchStatementSyntax sw:
                    return new Node.SwitchNode
                    {
                        // Sonar .NET cyclomatic: each CONSTANT case label is a decision
                        // point; pattern labels are not (their and/or combinators are
                        // scored as logical ops). The section body is walked once.
                        Cases = sw.Sections.SelectMany(sec =>
                            sec.Labels.Select((label, i) =>
                            {
                                var body = new List<Node>();
                                if (i == 0) body.AddRange(Stmts(sec.Statements));
                                if (label is CasePatternSwitchLabelSyntax pat)
                                    body.Insert(0, Pattern(pat.Pattern));
                                return new SwitchCase
                                {
                                    IsDefault = label is not CaseSwitchLabelSyntax,
                                    Body = body,
                                };
                            })).ToList(),
                    };
                case TryStatementSyntax t:
                {
                    var list = new List<Node> { Group(t.Block.Statements) };
                    foreach (var c in t.Catches)
                    {
                        var body = new List<Node>();
                        if (c.Filter != null) body.Add(Expr(c.Filter.FilterExpression));
                        body.AddRange(Stmts(c.Block.Statements));
                        list.Add(new Node.CatchNode { Body = body, CountCyclomatic = false });
                    }
                    if (t.Finally != null) list.Add(Group(t.Finally.Block.Statements));
                    return new Node.GroupNode { Children = list };
                }
                case BreakStatementSyntax:
                case ContinueStatementSyntax:
                    return new Node.JumpNode { Labeled = false };
                case GotoStatementSyntax:
                    return new Node.GotoNode();
                case LocalFunctionStatementSyntax local:
                    // local functions fold into the enclosing unit (Sonar .NET model)
                    return new Node.NestingNode
                    {
                        Body = local.Body != null
                            ? Stmts(local.Body.Statements)
                            : local.ExpressionBody != null
                                ? new List<Node> { Expr(local.ExpressionBody.Expression) }
                                : new List<Node>(),
                    };
                case LocalDeclarationStatementSyntax l:
                    return Group(l.ChildNodes());
                default:
                    return Group(s.ChildNodes());
            }
        }

        private List<Node> Wrap(StatementSyntax s) => new List<Node> { Stmt(s) };

        /// else-if must lower to a BranchNode so the engine scores it flat.
        private Node? ElseAlt(ElseClauseSyntax elseClause)
        {
            if (elseClause.Statement is IfStatementSyntax nestedIf)
                return (Node)ToBranch(nestedIf);
            return Group(elseClause.Statement.ChildNodes());
        }

        private Node ToBranch(IfStatementSyntax ifs) => new Node.BranchNode
        {
            Test = new List<Node> { Expr(ifs.Condition) },
            Then = Wrap(ifs.Statement),
            Alternate = ifs.Else == null ? null : ElseAlt(ifs.Else),
        };

        private Node Group(IEnumerable<SyntaxNode> children) => new Node.GroupNode { Children = FlattenChildren(children) };

        /// Recursively lower container nodes (declarations, arguments, initializers, …).
        private List<Node> FlattenChildren(IEnumerable<SyntaxNode> children)
        {
            var nodes = new List<Node>();
            foreach (var c in children)
            {
                if (c is StatementSyntax st) nodes.Add(Stmt(st));
                else if (c is ExpressionSyntax e) nodes.Add(Expr(e));
                else if (c is MemberDeclarationSyntax m) nodes.AddRange(Members(new[] { m }));
                else if (c is PatternSyntax pat) nodes.Add(Pattern(pat));
                else nodes.AddRange(FlattenChildren(c.ChildNodes()));
            }
            return nodes;
        }

        private List<Node> GroupChildren(IEnumerable<SyntaxNode> children) => FlattenChildren(children);

        // ---- expressions --------------------------------------------------
        public Node Expr(Microsoft.CodeAnalysis.SyntaxNode e)
        {
            switch (e)
            {
                case ConditionalExpressionSyntax c:
                    return new Node.ConditionalNode
                    {
                        Test = new List<Node> { Expr(c.Condition) },
                        Then = new List<Node> { Expr(c.WhenTrue) },
                        Alternate = new List<Node> { Expr(c.WhenFalse) },
                    };
                case BinaryExpressionSyntax b when IsLogicalOp(b.Kind()):
                    return FoldLogical(b, OpOf(b.Kind()));
                case BinaryExpressionSyntax b when b.Kind() == SyntaxKind.CoalesceExpression:
                    return CoalesceGuard(b);
                case AssignmentExpressionSyntax a when a.Kind() == SyntaxKind.CoalesceAssignmentExpression:
                    return new Node.NullGuardNode { Body = new List<Node> { Expr(a.Right) } };
                case SwitchExpressionSyntax sw:
                    return new Node.SwitchNode
                    {
                        // Sonar .NET: the switch expression adds +1 cognitive (with
                        // nesting) and each ARM is a cyclomatic point; arm patterns'
                        // and/or combinators score as logical ops.
                        Cases = new List<SwitchCase>
                        {
                            new() { IsDefault = true, Body = new List<Node> { Expr(sw.GoverningExpression) } },
                        }
                            .Concat(sw.Arms.Select(arm => new SwitchCase
                            {
                                IsDefault = false,
                                Body = new List<Node> { Pattern(arm.Pattern), Expr(arm.Expression) },
                            }))
                            .ToList(),
                    };
                case IsPatternExpressionSyntax ip:
                    return Pattern(ip.Pattern);
                case ConditionalAccessExpressionSyntax ca:
                    return new Node.NullGuardNode { Body = new List<Node> { Expr(ca.WhenNotNull) } };
                case InvocationExpressionSyntax inv when inv.Expression is IdentifierNameSyntax id:
                    // keep recursion detection AND walk the arguments (a lambda
                    // argument's contents count toward the enclosing unit)
                    return new Node.GroupNode
                    {
                        Children = new List<Node>
                        {
                            new Node.CallNode { Callee = id.Identifier.Text },
                        }
                            .Concat(inv.ArgumentList.Arguments.Select(a => Expr(a.Expression)))
                            .ToList(),
                    };
                case ParenthesizedExpressionSyntax p:
                    return Expr(p.Expression);
                case AnonymousMethodExpressionSyntax anon:
                    return FoldUnit(anon, Stmts(anon.Block.Statements));
                case SimpleLambdaExpressionSyntax sl:
                    return FoldUnit(sl, sl.Body is BlockSyntax blk1 ? Stmts(blk1.Statements) : new List<Node> { Expr(sl.Body) });
                case ParenthesizedLambdaExpressionSyntax pl:
                    return FoldUnit(pl, pl.Body is BlockSyntax b2 ? Stmts(b2.Statements) : new List<Node> { Expr(pl.Body) });
                default:
                    return Group(e.ChildNodes());
            }
        }

        /// Lambdas/anonymous functions/local functions fold into the enclosing
        /// unit (Sonar .NET model): nesting only, no separate score.
        private Node FoldUnit(SyntaxNode node, List<Node> body) =>
            new Node.NestingNode { Body = body };

        /// a ?? b -> one cyclomatic path per operator (Sonar .NET), no cognitive.
        private Node CoalesceGuard(BinaryExpressionSyntax b)
        {
            var body = new List<Node> { Expr(b.Left) };
            body.Add(b.Right is BinaryExpressionSyntax inner && inner.Kind() == SyntaxKind.CoalesceExpression
                ? CoalesceGuard(inner)
                : Expr(b.Right));
            return new Node.NullGuardNode { Body = body };
        }

        /// Lower a pattern: and/or combinators score like logical sequences.
        private Node Pattern(Microsoft.CodeAnalysis.SyntaxNode p)
        {
            if (p is BinaryPatternSyntax bp &&
                (p.Kind() == SyntaxKind.AndPattern || p.Kind() == SyntaxKind.OrPattern))
            {
                var op = p.Kind() == SyntaxKind.AndPattern ? LogicalOp.And : LogicalOp.Or;
                var operands = new List<Node>();
                void Emit(Microsoft.CodeAnalysis.SyntaxNode x)
                {
                    if (x is BinaryPatternSyntax b2 &&
                        (x.Kind() == SyntaxKind.AndPattern || x.Kind() == SyntaxKind.OrPattern) &&
                        OpOfPattern(x.Kind()) == op)
                    {
                        Emit(b2.Left);
                        Emit(b2.Right);
                    }
                    else operands.Add(Pattern(x));
                }
                Emit(p);
                return new Node.LogicalNode { Op = op, Operands = operands };
            }
            return Group(p.ChildNodes());
        }

        private static LogicalOp OpOfPattern(SyntaxKind k) =>
            k == SyntaxKind.AndPattern ? LogicalOp.And : LogicalOp.Or;

        private static bool IsLogicalOp(SyntaxKind k) =>
            k is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression;

        private static LogicalOp OpOf(SyntaxKind k) => k switch
        {
            SyntaxKind.LogicalAndExpression => LogicalOp.And,
            SyntaxKind.LogicalOrExpression => LogicalOp.Or,
            _ => throw new InvalidOperationException(),
        };

        /// Folds a run of like logical operators into one node (a && b && c -> And[a,b,c]).
        private Node FoldLogical(BinaryExpressionSyntax top, LogicalOp op)
        {
            var operands = new List<Node>();
            void Emit(SyntaxNode x)
            {
                if (x is BinaryExpressionSyntax b2 && IsLogicalOp(b2.Kind()) && OpOf(b2.Kind()) == op)
                {
                    Emit(b2.Left);
                    Emit(b2.Right);
                }
                else operands.Add(Expr(x));
            }
            Emit(top);
            return new Node.LogicalNode { Op = op, Operands = operands };
        }

        private static int Line(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        private static int Line(Microsoft.CodeAnalysis.Location loc) => loc.GetLineSpan().StartLinePosition.Line + 1;
    }
}
