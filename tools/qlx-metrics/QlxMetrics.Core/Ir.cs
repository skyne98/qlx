// 1-to-1 port of cccc's language-agnostic IR (crates/cccc-core/src/ir.rs).
// See LICENSE (cccc is MIT). The scoring rules live in Engine; the IR carries
// no scores.

namespace QlxMetrics.Core;

public enum LogicalOp { And, Or, Coalesce }

public sealed class SwitchCase
{
    public bool IsDefault;
    public List<Node> Body = new();
}

public abstract class Node
{
    public sealed class FunctionNode : Node
    {
        public string Name = "";
        public string Kind = "";
        public int Line;
        public List<Node> Body = new();
    }

    public sealed class BranchNode : Node
    {
        public List<Node> Test = new();
        public List<Node> Then = new();
        public Node? Alternate;
    }

    public sealed class ConditionalNode : Node
    {
        public List<Node> Test = new();
        public List<Node> Then = new();
        public List<Node> Alternate = new();
    }

    public sealed class LoopNode : Node
    {
        public List<Node> Body = new();
    }

    public sealed class SwitchNode : Node
    {
        public List<SwitchCase> Cases = new();
    }

    public sealed class CatchNode : Node
    {
        public List<Node> Body = new();
        /// SonarJS/cccc count catch as a McCabe point; Sonar .NET does not.
        public bool CountCyclomatic = true;
    }

    /// A goto/jump that Sonar .NET scores +1 plus the nesting bonus (no McCabe point).
    public sealed class GotoNode : Node
    {
    }

    /// A transparent container that raises the nesting level without adding a
    /// score (used to fold lambdas/local functions into their enclosing unit,
    /// matching the Sonar .NET model).
    public sealed class NestingNode : Node
    {
        public List<Node> Body = new();
    }

    public sealed class JumpNode : Node
    {
        public bool Labeled;
    }

    public sealed class LogicalNode : Node
    {
        public LogicalOp Op;
        public List<Node> Operands = new();
    }

    public sealed class NullGuardNode : Node
    {
        public List<Node> Body = new();
    }

    public sealed class CallNode : Node
    {
        public string? Callee;
    }

    public sealed class GroupNode : Node
    {
        public List<Node> Children = new();
    }
}
