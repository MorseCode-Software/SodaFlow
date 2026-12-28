using System;
using System.Collections.Generic;

namespace SodaFlow;

internal static class OperationalInternal
{
    // A cell keeps its own coalesced updates, and builds them one time. They fire the same values in
    // the same transactions as a new coalesce of the updates of the behavior. Thus, a cell gives its
    // own, and each call after the first allocates nothing. Each other behavior gets a new coalesce.
    internal static Stream<T> UpdatesImpl<T>(Behavior<T> behavior) =>
        behavior is Cell<T> cell
            ? cell.UpdatesImpl
            : TransactionInternal.Apply(
                code: static (transaction, _, behavior) =>
                    behavior.Updates().Coalesce(transaction1: transaction, f: static (_, right) => right),
                state: behavior);

    internal static Stream<T> ValueImpl<T>(Behavior<T> behavior) =>
        TransactionInternal.Apply(
            code: static (transaction, _, behavior) => behavior.Value(transaction),
            state: behavior);

    // One node, and one object for each firing. Before, a defer was a map to an array of one item
    // and then a split, thus a second node, the array, a closure, and a delegate.
    internal static Stream<T> DeferImpl<T>(Stream<T> stream)
    {
        Stream<T> outStream = new(stream.KeepListenersAlive);

        return stream.LinkAndAttach(
            outStream: outStream,
            target: new Node<T>(),
            action: new DeferAction<T>(outStream));
    }

    internal static Stream<T> SplitImpl<T, TCollection>(Stream<TCollection> stream)
        where TCollection : IEnumerable<T>
    {
        Stream<T> outStream = new(stream.KeepListenersAlive);

        return stream.LinkAndAttach(
            outStream: outStream,
            target: new Node<T>(),
            action: new SplitAction<T, TCollection>(outStream));
    }

    private sealed class DeferAction<T>(in Stream<T> outStream) : StreamAction<T>
    {
        private readonly Stream<T> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value) =>
            transaction.Split(index: 0, items: new CollectionItems<T>(outStream: this.outStream, first: value, rest: null));
    }

    private sealed class SplitAction<T, TCollection>(in Stream<T> outStream) : StreamAction<TCollection>
        where TCollection : IEnumerable<T>
    {
        private readonly Stream<T> outStream = outStream;

        public override void Fire(TransactionInternal transaction, TCollection value)
        {
            using IEnumerator<T> enumerator = value.GetEnumerator();

            if (!enumerator.MoveNext())
            {
                return;
            }

            T first = enumerator.Current;
            T[]? rest = null;
            int count = 0;

            if (enumerator.MoveNext())
            {
                rest = new T[CapacityAfterTheFirst(value)];

                do
                {
                    if (count == rest.Length)
                    {
                        Array.Resize(array: ref rest, newSize: rest.Length * 2);
                    }

                    rest[count] = enumerator.Current;
                    count++;
                }
                while (enumerator.MoveNext());
            }

            CollectionItems<T> items = new(outStream: this.outStream, first: first, rest: rest);

            // The transaction gets the items after the collection gives them all. A throw from the
            // collection then fails the transaction, and that drops the items that it had.
            for (int index = 0; index <= count; index++)
            {
                transaction.Split(index: index, items: items);
            }
        }

        // The count of a collection that knows it, less the first item, and otherwise a small array
        // that grows. A struct collection does not give its count here, because the test boxes it.
        private static int CapacityAfterTheFirst(TCollection value) =>
            typeof(TCollection).IsValueType
                ? 4
                : value switch
                {
                    IReadOnlyCollection<T> collection => Math.Max(val1: collection.Count - 1, val2: 1),
                    ICollection<T> collection => Math.Max(val1: collection.Count - 1, val2: 1),
                    _ => 4
                };
    }

    // The items of one firing of a split, or the value of one firing of a defer. The first item is a
    // field, thus a split of one item and a defer allocate no array.
    private sealed class CollectionItems<T>(in Stream<T> outStream, in T first, in T[]? rest) : SplitItems
    {
        private readonly T first = first;
        private readonly Stream<T> outStream = outStream;
        private readonly T[]? rest = rest;

        internal override void Send(TransactionInternal transaction, int index) =>
            // ReSharper disable once NullableWarningSuppressionIsUsed - A position above zero comes only with rest.
            this.outStream.Send(transaction: transaction, a: index == 0 ? this.first : this.rest![index - 1]);
    }
}
