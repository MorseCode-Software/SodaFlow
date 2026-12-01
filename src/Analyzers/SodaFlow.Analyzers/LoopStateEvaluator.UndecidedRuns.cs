using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SodaFlow.Analyzers;

// The part of the evaluator for a run of the timers in a callee. The run is in the branch of a
// condition whose value the walk does not know. See SinkWalker.UndecidedRuns.
internal sealed partial class LoopStateEvaluator
{
    /// <summary>
    ///     The run of a callback of a timer, read by an evaluator that changes
    ///     nothing that the walk keeps.
    /// </summary>
    /// <param name="call">The call of RunTimersTo.</param>
    /// <param name="callback">The expression of the callback at its SetTimer.</param>
    /// <param name="functions">The state of the callback.</param>
    public Followed? FollowAnUndecidedCallback(SyntaxNode call, ExpressionSyntax callback, LoopState functions) =>
        this.Quiet().FollowCallback(call: call, callback: callback, functions: functions);
}
