using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     A <see cref="SubscriberLink{THandler}" /> in the batch of its scheduler.
    /// </summary>
    private interface IBatchedLink
    {
        /// <summary>The next link of the batch. Only the batch reads and writes this.</summary>
        IBatchedLink? NextInBatch { get; set; }

        /// <summary>
        ///     Puts the link in the batch of its scheduler, when it is not in it.
        /// </summary>
        void Enqueue();

        /// <summary>
        ///     Clears the mark that the link is in the batch. A change of the handlers
        ///     after this puts the link in the batch again.
        /// </summary>
        void LeaveBatch();

        /// <summary>
        ///     Links the bindable while a handler is attached, and unlinks it while none
        ///     is. The batch calls this in its transaction.
        /// </summary>
        /// <returns>True when this links the bindable.</returns>
        bool SyncInTransaction();

        /// <summary>Disposes the listener of the link, when it has one.</summary>
        void DropListener();

        /// <summary>
        ///     Raises the event when the sample of the link differs from the last value
        ///     that the bindable gave. The batch calls this after its transaction.
        /// </summary>
        void AnnounceLink();
    }

    /// <summary>
    ///     The links and unlinks that wait on one scheduler. One post and one
    ///     transaction run all of them.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A view can show or hide some thousands of bindings in one turn of its
    ///         message loop. Each first handler and each last handler changes a link.
    ///         A post for each link costs one item of the message loop, and that item is
    ///         most of the cost. Thus, the first link that waits posts the batch, and
    ///         each link after it only joins the batch. The batch takes all the links
    ///         that wait when it runs. A link that comes after that posts a new batch.
    ///     </para>
    ///     <para>
    ///         The batch runs in one transaction. It opens that transaction only when the
    ///         lock is free. Otherwise, it gives its post to the thread that holds the
    ///         lock, one time, and returns. The links that wait stay in the batch. The
    ///         post then runs all of them, and also each link that joined meanwhile.
    ///     </para>
    ///     <para>
    ///         A throw fails the transaction of the batch. The batch then disposes each
    ///         listener of that transaction. It then syncs each link again, each in a
    ///         transaction of its own. Thus, a link that throws does not stop the links
    ///         of a different bindable. The throws of those transactions come out of the
    ///         batch, after the last link. Where none of them throws, the throw of the
    ///         batch comes out.
    ///     </para>
    /// </remarks>
    private sealed class LinkBatch
    {
        // One batch for each scheduler. The table does not keep a scheduler alive.
        private static readonly ConditionalWeakTable<IBindingScheduler, LinkBatch> Batches = new();

        private readonly Action post;

        private readonly Action run;

        // The links that wait, the last added first. An add pushes with a compare-exchange. The
        // batch takes all of them with an exchange, in its transaction.
        private IBatchedLink? waiting;

        private LinkBatch(IBindingScheduler scheduler)
        {
            this.run = this.Run;
            this.post = () => scheduler.Post(this.run);
        }

        /// <summary>The batch of <paramref name="scheduler" />.</summary>
        internal static LinkBatch Of(IBindingScheduler scheduler) =>
            Batches.GetValue(key: scheduler, createValueCallback: static key => new LinkBatch(key));

        /// <summary>
        ///     Adds a link. The first link that waits posts the batch, after the release
        ///     of the open transaction.
        /// </summary>
        internal void Add(IBatchedLink link)
        {
            IBatchedLink? head = Volatile.Read(ref this.waiting);

            while (true)
            {
                link.NextInBatch = head;

                IBatchedLink? found =
                    Interlocked.CompareExchange(location1: ref this.waiting, value: link, comparand: head);

                if (ReferenceEquals(objA: found, objB: head))
                {
                    break;
                }

                head = found;
            }

            // A list that was not empty has a post that waits, and that post takes this link.
            if (head == null)
            {
                TransactionInternal.AfterReleaseImpl(this.post);
            }
        }

        // The scheduler runs this on the binding thread.
        private void Run()
        {
            // A nested message loop can run this in a transaction on this thread. The sample of
            // each link is then not known before that transaction closes.
            if (TransactionInternal.GetCurrentTransaction() != null)
            {
                TransactionInternal.AfterReleaseImpl(this.run);

                return;
            }

            Taken taken = new();
            bool ran;

            // A listener in a transaction on a different thread can wait for this thread. The
            // listener that calls Dispatcher.Invoke is an example. A wait for the lock here then
            // never ends. Thus, this takes the lock only when it is free. Otherwise, the thread
            // that frees the lock posts this again, one time, and this thread returns.
            try
            {
                ran = TransactionInternal.TryApply(
                    code: static (_, _, state) => state.Batch.SyncAll(state.Taken),
                    state: (Batch: this, Taken: taken),
                    result: out bool _);
            }
            catch (Exception failure)
            {
                // A start hook can throw before the batch took its links. Nothing then posts them
                // again, thus this takes them here.
                if (taken.All.IsEmpty)
                {
                    this.TakeWaiting(taken);
                }

                SyncEachAlone(taken: taken, failure: failure);

                return;
            }

            if (!ran)
            {
                TransactionInternal.PostWhenFree(this.post);

                return;
            }

            if (!taken.Linked.IsEmpty)
            {
                Announce(taken.Linked);
            }
        }

        // Takes the links that wait and syncs each of them. Answers true, which TryApply needs.
        private bool SyncAll(Taken taken)
        {
            this.TakeWaiting(taken);

            foreach (IBatchedLink link in taken.All)
            {
                if (link.SyncInTransaction())
                {
                    taken.Linked.Add(link);
                }
            }

            return true;
        }

        // Takes the links that wait, in the sequence of their adds, and clears the mark of each.
        // While a link has its mark, no add writes its next link. Thus, this can reverse the chain
        // in place. A link can join a batch again after its mark is clear, thus this reads the next
        // link first.
        private void TakeWaiting(Taken taken)
        {
            IBatchedLink? node = Interlocked.Exchange(location1: ref this.waiting, value: null);
            IBatchedLink? first = null;

            while (node != null)
            {
                IBatchedLink? next = node.NextInBatch;
                node.NextInBatch = first;
                first = node;
                node = next;
            }

            while (first != null)
            {
                IBatchedLink? next = first.NextInBatch;
                first.NextInBatch = null;
                first.LeaveBatch();
                taken.All.Add(first);
                first = next;
            }
        }

        // The transaction of the batch failed. Its listeners go, and each link syncs in a
        // transaction of its own. A link that finds the lock held joins the batch again. The
        // throws of those transactions come out. Where none throws, the throw of the batch comes
        // out. A start hook that threw one time is an example.
        private static void SyncEachAlone(Taken taken, Exception failure)
        {
            foreach (IBatchedLink link in taken.Linked)
            {
                link.DropListener();
            }

            List<ExceptionDispatchInfo>? failures = null;

            foreach (IBatchedLink link in taken.All)
            {
                try
                {
                    if (!TransactionInternal.TryApply(
                            code: static (_, _, self) => self.SyncInTransaction(),
                            state: link,
                            result: out bool linkedAlone))
                    {
                        link.Enqueue();
                    }
                    else if (linkedAlone)
                    {
                        link.AnnounceLink();
                    }
                }
                catch (Exception linkFailure)
                {
                    (failures ??= []).Add(ExceptionDispatchInfo.Capture(linkFailure));
                }
            }

            Throw(failures ?? [ExceptionDispatchInfo.Capture(failure)]);
        }

        // Raises the event of each link that differs. A throw from one handler does not stop the
        // links after it.
        private static void Announce(in LinkList linked)
        {
            List<ExceptionDispatchInfo>? failures = null;

            foreach (IBatchedLink link in linked)
            {
                try
                {
                    link.AnnounceLink();
                }
                catch (Exception failure)
                {
                    (failures ??= []).Add(ExceptionDispatchInfo.Capture(failure));
                }
            }

            Throw(failures);
        }

        // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the concrete type, which the callers build.
        private static void Throw(List<ExceptionDispatchInfo>? failures)
        {
            if (failures == null)
            {
                return;
            }

            if (failures.Count == 1)
            {
                failures[0].Throw();
            }

            throw new AggregateException(failures.Select(static failure => failure.SourceException));
        }

        // The links of one run. The catch reads them after a throw from the transaction.
        private sealed class Taken
        {
            // These are fields and not properties, because an add changes the list in place.
            internal LinkList All;

            internal LinkList Linked;
        }

        // The links of one run, in the sequence of their adds. A list doubles into a new array and
        // copies. At some thousands of links, that array goes on the large object heap, and a
        // collection of generation 2 then occurs. This list keeps each array that it fills, and adds
        // a new one. An array doubles from 4 entries to 1,024 and then stays at 1,024, far below the
        // large object heap. The chain of the links cannot hold a run, because a handler of Announce
        // can run a batch in a nested message loop. That batch can take the same link.
        //
        // This is a struct in Taken. Thus, a run of up to 4 links allocates one array for each list
        // and no other object.
        private struct LinkList
        {
            private const int LargestArray = 1024;

            // The arrays that are full, in sequence. Only a run of more than 4 links makes this.
            private List<IBatchedLink[]>? full;

            // The array that the next add fills.
            private IBatchedLink[]? current;

            private int currentCount;

            internal readonly bool IsEmpty => this.current == null;

            internal void Add(IBatchedLink link)
            {
                if (this.current == null)
                {
                    this.current = new IBatchedLink[4];
                }
                else if (this.currentCount == this.current.Length)
                {
                    (this.full ??= []).Add(this.current);
                    this.current = new IBatchedLink[Math.Min(val1: this.current.Length * 2, val2: LargestArray)];
                    this.currentCount = 0;
                }

                this.current[this.currentCount++] = link;
            }

            public readonly Enumerator GetEnumerator() =>
                new(full: this.full, last: this.current ?? [], lastCount: this.currentCount);

            // Reads the full arrays, and then the array that the adds fill.
            internal struct Enumerator(in List<IBatchedLink[]>? full, in IBatchedLink[] last, in int lastCount)
            {
                private readonly List<IBatchedLink[]>? full = full;

                private readonly IBatchedLink[] last = last;

                private readonly int lastCount = lastCount;

                private IBatchedLink[] array = full is { Count: > 0 } ? full[0] : last;

                private int count = full is { Count: > 0 } ? full[0].Length : lastCount;

                // The position of array in full. At full.Count, array is last.
                private int arrayIndex;

                private int index = -1;

                public readonly IBatchedLink Current => this.array[this.index];

                public bool MoveNext()
                {
                    while (true)
                    {
                        if (++this.index < this.count)
                        {
                            return true;
                        }

                        // The enumeration stays at the last array, past its last link.
                        if (this.full == null || this.arrayIndex >= this.full.Count)
                        {
                            this.index = this.count;

                            return false;
                        }

                        this.arrayIndex++;

                        if (this.arrayIndex < this.full.Count)
                        {
                            this.array = this.full[this.arrayIndex];
                            this.count = this.array.Length;
                        }
                        else
                        {
                            this.array = this.last;
                            this.count = this.lastCount;
                        }

                        this.index = -1;
                    }
                }
            }
        }
    }
}
