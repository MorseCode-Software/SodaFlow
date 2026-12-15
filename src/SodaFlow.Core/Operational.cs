using System.Collections.Generic;

namespace SodaFlow;

internal static class OperationalInternal
{
    // A cell keeps its own coalesced updates, and builds them one time. They fire the same values in
    // the same transactions as a new coalesce of the updates of the behavior. Thus, a cell gives its
    // own, and each call after the first allocates nothing. Each other behavior gets a new coalesce.
    internal static Stream<T> UpdatesImpl<T>(Behavior<T> b) =>
        b is Cell<T> cell
            ? cell.UpdatesImpl
            : TransactionInternal.Apply(
                code: static (transaction, _, b) =>
                    b.Updates().Coalesce(transaction1: transaction, f: static (_, right) => right),
                state: b);

    internal static Stream<T> ValueImpl<T>(Behavior<T> b) =>
        TransactionInternal.Apply(code: static (transaction, _, b) => b.Value(transaction), state: b);

    internal static Stream<T> DeferImpl<T>(Stream<T> s) => SplitImpl<T, T[]>(s.MapImpl(static a => new[] { a }));

    internal static Stream<T> SplitImpl<T, TCollection>(Stream<TCollection> s)
        where TCollection : IEnumerable<T>
    {
        Stream<T> @out = new(s.KeepListenersAlive);

        return s.LinkAndAttach(@out: @out, target: new Node<T>(), action: new SplitAction<T, TCollection>(@out));
    }

    private sealed class SplitAction<T, TCollection>(in Stream<T> @out) : StreamAction<TCollection>
        where TCollection : IEnumerable<T>
    {
        private readonly Stream<T> @out = @out;

        public override void Fire(TransactionInternal transaction, TCollection value)
        {
            int childIx = 0;

            foreach (T a in value)
            {
                transaction.Split(
                    index: childIx,
                    action: transaction1 => this.@out.Send(transaction: transaction1, a: a));

                childIx++;
            }
        }
    }
}
