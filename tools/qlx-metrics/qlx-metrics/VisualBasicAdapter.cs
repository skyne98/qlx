// Lowers Visual Basic syntax trees into the shared complexity IR.
// VB Roslyn uses block-wrapped constructs (ForBlock/WhileBlock/...); semantics
// mirror the C# adapter and the cccc engine.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;
using QlxMetrics.Core;
using VB = Microsoft.CodeAnalysis.VisualBasic.SyntaxKind;
using Node = QlxMetrics.Core.Node;

namespace QlxMetrics;

public static class VisualBasicAdapter
{
    public static List<Node> Lower(Microsoft.CodeAnalysis.SyntaxTree tree)
    {
        var root = (CompilationUnitSyntax)tree.GetRoot();
        return new Lowerer().LowerMembers(root.Members);
    }

    internal sealed class Lowerer
    {
        // ---- members -----------------------------------------------------
        public List<Node> LowerMembers(IEnumerable<StatementSyntax> members)
        {
            var nodes = new List<Node>();
            foreach (var m in members)
            {
                switch (m)
                {
                    case MethodBlockSyntax fn:
                        nodes.Add(Function(
                            fn.SubOrFunctionStatement.Identifier.Text,
                            fn.SubOrFunctionStatement.SubOrFunctionKeyword.Kind() == VB.SubKeyword ? "sub" : "function",
                            fn.Statements, fn));
                        break;
                    case ConstructorBlockSyntax ctor:
                        nodes.Add(Function("New", "constructor", ctor.Statements, ctor));
                        break;
                    case OperatorBlockSyntax op:
                        nodes.Add(Function("op_" + op.OperatorStatement.OperatorToken.Text, "operator", op.Statements, op));
                        break;
                    case PropertyBlockSyntax prop:
                        nodes.AddRange(Accessors(prop.PropertyStatement.Identifier.Text, prop.Accessors, prop.PropertyStatement.Initializer, prop));
                        break;
                    case EventBlockSyntax ev:
                        nodes.AddRange(Accessors(ev.EventStatement.Identifier.Text, ev.Accessors, null, ev));
                        break;
                    default:
                        nodes.Add(Group(m.ChildNodes()));
                        break;
                }
            }
            return nodes;
        }

        private IEnumerable<Node> Accessors(string name, SyntaxList<AccessorBlockSyntax> accessors,
            Microsoft.CodeAnalysis.SyntaxNode? init, StatementSyntax owner)
        {
            if (accessors.Count > 0)
            {
                foreach (var acc in accessors)
                {
                    var which = acc.AccessorStatement.DeclarationKeyword.Kind() == VB.GetKeyword ? "get" : "set";
                    yield return new Node.FunctionNode
                    {
                        Name = $"{name}.{which}",
                        Kind = "accessor",
                        Line = Line(acc),
                        Body = Stmts(acc.Statements),
                    };
                }
            }
            else if (init != null)
            {
                yield return new Node.FunctionNode
                {
                    Name = $"{name}.get",
                    Kind = "accessor",
                    Line = Line(owner),
                    Body = new List<Node> { Expr(init) },
                };
            }
        }

        private Node.FunctionNode Function(string name, string kind, SyntaxList<StatementSyntax> statements, SyntaxNode decl) => new()
        {
            Name = name,
            Kind = kind,
            Line = Line(decl),
            Body = Stmts(statements),
        };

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
                case MultiLineIfBlockSyntax iff:
                    return IfChain(iff);
                case IfStatementSyntax iline:
                    return new Node.BranchNode
                    {
                        Test = new List<Node> { Expr(iline.Condition) },
                        Then = Stmts(iline.ChildNodes().OfType<StatementSyntax>()),
                        Alternate = null,
                    };
                case ForBlockSyntax:
                case ForEachBlockSyntax:
                case WhileBlockSyntax:
                case DoLoopBlockSyntax:
                    return new Node.LoopNode { Body = Stmts(BodyOf(s)) };
                case SelectBlockSyntax sel:
                    return new Node.SwitchNode
                    {
                        // Sonar VB cyclomatic counts every CaseStatement (Case Else included)
                        Cases = sel.CaseBlocks.Select(cb => new SwitchCase
                        {
                            IsDefault = false,
                            Body = Stmts(cb.Statements),
                        }).ToList(),
                    };
                case TryBlockSyntax t:
                {
                    var list = new List<Node> { Group(t.Statements) };
                    foreach (var c in t.CatchBlocks) list.Add(new Node.CatchNode { Body = Stmts(c.Statements) });
                    if (t.FinallyBlock != null) list.Add(Group(t.FinallyBlock.Statements));
                    return new Node.GroupNode { Children = list };
                }
                case GoToStatementSyntax:
                    return new Node.JumpNode { Labeled = true };
                case ContinueStatementSyntax:
                case ExitStatementSyntax:
                    return new Node.JumpNode { Labeled = false };
                case MethodBlockSyntax localFn:
                    return Function(localFn.SubOrFunctionStatement.Identifier.Text,
                        localFn.SubOrFunctionStatement.SubOrFunctionKeyword.Kind() == VB.SubKeyword ? "sub" : "function",
                        localFn.Statements, localFn);
                default:
                    return Group(s.ChildNodes());
            }
        }

        private static IEnumerable<StatementSyntax> BodyOf(StatementSyntax s) =>
            s.ChildNodes().OfType<StatementSyntax>();

        private Node IfChain(MultiLineIfBlockSyntax iff)
        {
            var head = new Node.BranchNode
            {
                Test = new List<Node> { Expr(iff.IfStatement.Condition) },
                Then = Stmts(iff.Statements),
                Alternate = null,
            };
            var current = head;
            foreach (var eb in iff.ElseIfBlocks)
            {
                var next = new Node.BranchNode
                {
                    Test = new List<Node> { Expr(eb.ElseIfStatement.Condition) },
                    Then = Stmts(eb.Statements),
                    Alternate = null,
                };
                current.Alternate = next;
                current = next;
            }
            if (iff.ElseBlock != null && iff.ElseBlock.Statements.Count > 0)
                current.Alternate = Group(iff.ElseBlock.Statements);
            return head;
        }

        private Node Group(SyntaxList<StatementSyntax> statements) =>
            new Node.GroupNode { Children = Stmts(statements) };

        private Node Group(IEnumerable<SyntaxNode> children) =>
            new Node.GroupNode { Children = GroupChildren(children) };

        private List<Node> GroupChildren(IEnumerable<SyntaxNode> children)
        {
            var nodes = new List<Node>();
            foreach (var c in children)
            {
                if (c is StatementSyntax st) nodes.Add(Stmt(st));
                else if (c is ExpressionSyntax e) nodes.Add(Expr(e));
            }
            return nodes;
        }

        // ---- expressions --------------------------------------------------
        public Node Expr(Microsoft.CodeAnalysis.SyntaxNode e)
        {
            switch (e)
            {
                case TernaryConditionalExpressionSyntax t:
                    return new Node.ConditionalNode
                    {
                        Test = new List<Node> { Expr(t.Condition) },
                        Then = new List<Node> { Expr(t.WhenTrue) },
                        Alternate = new List<Node> { Expr(t.WhenFalse) },
                    };
                case BinaryExpressionSyntax b when IsLogicalOp(b.Kind()):
                    return FoldLogical(b, OpOf(b.Kind()));
                case BinaryConditionalExpressionSyntax bc:
                    // VB 2-arg If(a, b): a branch, counted like a ternary
                    return new Node.ConditionalNode
                    {
                        Test = new List<Node> { Expr(bc.FirstExpression) },
                        Then = new List<Node> { Expr(bc.SecondExpression) },
                        Alternate = new List<Node>(),
                    };
                case ConditionalAccessExpressionSyntax ca:
                    return new Node.NullGuardNode { Body = new List<Node> { Expr(ca.WhenNotNull) } };
                case InvocationExpressionSyntax inv when inv.Expression is IdentifierNameSyntax id:
                    return new Node.GroupNode
                    {
                        Children = new List<Node>
                        {
                            new Node.CallNode { Callee = id.Identifier.Text },
                        }
                            .Concat(inv.ArgumentList.Arguments.Select(ArgumentExpr))
                            .ToList(),
                    };
                case ParenthesizedExpressionSyntax p:
                    return Expr(p.Expression);
                case SingleLineLambdaExpressionSyntax sl:
                    return new Node.NestingNode
                    {
                        Body = sl.Body != null
                            ? new List<Node> { Expr(sl.Body) }
                            : Stmts(sl.ChildNodes().OfType<StatementSyntax>()),
                    };
                case MultiLineLambdaExpressionSyntax ml:
                    return new Node.NestingNode
                    {
                        Body = Stmts(ml.Statements),
                    };
                default:
                    return Group(e.ChildNodes());
            }
        }

        private Node ArgumentExpr(ArgumentSyntax a) =>
            a is SimpleArgumentSyntax s
                ? Expr(s.Expression)
                : new Node.GroupNode { Children = GroupChildren(a.ChildNodes()) };

        private static bool IsLogicalOp(VB k) =>
            k is VB.AndAlsoExpression or VB.OrElseExpression or VB.AndExpression or VB.OrExpression;

        private static LogicalOp OpOf(VB k) => k switch
        {
            VB.AndAlsoExpression or VB.AndExpression => LogicalOp.And,
            VB.OrElseExpression or VB.OrExpression => LogicalOp.Or,
            _ => throw new InvalidOperationException(),
        };

        private Node FoldLogical(BinaryExpressionSyntax top, LogicalOp op)
        {
            var operands = new List<Node>();
            void Emit(ExpressionSyntax x)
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
    }
}
