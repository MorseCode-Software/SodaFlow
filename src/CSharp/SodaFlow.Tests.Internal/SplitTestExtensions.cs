using System;

namespace SodaFlow.Tests.Internal;

// A split of one action, for the tests of the drain. The library splits the items of a collection
// through SplitItems, and has no split of an action.
internal static class SplitTestExtensions
{
    internal static void Split(this TransactionInternal transaction, int index, Action<TransactionInternal> action) =>
        transaction.Split(index: index, items: new ActionItems(action));

    private sealed class ActionItems(Action<TransactionInternal> action) : SplitItems
    {
        // ReSharper disable once ReplaceWithPrimaryConstructorParameter - This field is needed so action is not
        // captured into a mutable variable.
        private readonly Action<TransactionInternal> action = action;

        internal override void Send(TransactionInternal transaction, int index) => this.action(transaction);
    }
}
