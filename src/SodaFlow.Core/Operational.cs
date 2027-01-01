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

    internal static Stream<T> DeferImpl<T>(Stream<T> stream) =>
        SplitImpl<T, T[]>(stream.MapImpl(static a => new[] { a }));

    internal static Stream<T> SplitImpl<T, TCollection>(Stream<TCollection> stream)
        where TCollection : IEnumerable<T>
    {
        Stream<T> outStream = new(stream.KeepListenersAlive);

        return stream.LinkAndAttach(
            outStream: outStream,
            target: new Node<T>(),
            action: new SplitAction<T, TCollection>(outStream));
    }

    // The stream is an IStream, thus a stream of each class of collection binds. The visitor gives
    // the stream as a stream of its own type, thus the split needs no map.
    internal static Stream<T> SplitImpl<T>(IStream<IEnumerable<T>> stream) => stream.Accept(SplitVisitor<T>.Instance);

    private sealed class SplitVisitor<T> : IStreamVisitor<IEnumerable<T>, Stream<T>>
    {
        internal static readonly SplitVisitor<T> Instance = new();

        // The implementation is explicit, thus it takes the constraint of the interface as it is.
        Stream<T> IStreamVisitor<IEnumerable<T>, Stream<T>>.Visit<TActual>(Stream<TActual> stream) =>
            SplitImpl<T, TActual>(stream);
    }

    private sealed class SplitAction<T, TCollection>(in Stream<T> outStream) : StreamAction<TCollection>
        where TCollection : IEnumerable<T>
    {
        private readonly Stream<T> outStream = outStream;

        public override void Fire(TransactionInternal transaction, TCollection value)
        {
            int childIx = 0;

            foreach (T a in value)
            {
                transaction.Split(
                    index: childIx,
                    action: transaction1 => this.outStream.Send(transaction: transaction1, a: a));

                childIx++;
            }
        }
    }
}
