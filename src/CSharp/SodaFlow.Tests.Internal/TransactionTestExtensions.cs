using System;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Queues a delegate in the drain or in the sample phase, for a test. The
///     library has no such overload since 7.0.0, because only tests called them.
///     The names are the same, thus each call in a test reads as it did.
/// </summary>
internal static class TransactionTestExtensions
{
    internal static void Prioritized(
        this TransactionInternal transaction,
        Node node,
        Action<TransactionInternal> action) =>
        transaction.Prioritized(new ActionEntry(node: node, action: action));

    internal static void Sample(this TransactionInternal transaction, Action action) =>
        transaction.Sample(new ActionSample(action));

    private sealed class ActionEntry(Node node, Action<TransactionInternal> action) : TransactionInternal.Entry(node)
    {
        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly Action<TransactionInternal> action = action;

        public override void Execute(TransactionInternal transaction) => this.action(transaction);
    }

    // A delegate has no discard.
    private sealed class ActionSample(Action action) : ISampleAction
    {
        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly Action action = action;

        public void Sample(TransactionInternal transaction) => this.action();

        public void Discard(bool samplePhaseThrew)
        {
        }
    }
}
