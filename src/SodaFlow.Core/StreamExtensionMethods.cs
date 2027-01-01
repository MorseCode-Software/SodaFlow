using System;
using System.Collections.Generic;

namespace SodaFlow;

internal static class StreamExtensionMethodsInternal
{
    // The overload without paramName does not check the elements. SodaFlow makes each list that it gives
    // this overload, and each such list has no null element.
    internal static Stream<T> MergeImpl<T, T2>(this IEnumerable<T2> s, Func<T, T, T> f)
        where T2 : Stream<T> =>
        MergeImpl(inputs: [.. s], f: f);

    // The overloads with paramName check the copy for a null element. A public caller gives a list from
    // its own caller, and paramName is the name of the argument of that public caller.
    internal static Stream<T> OrElseImpl<T, T2>(this IEnumerable<T2> s, string paramName)
        where T2 : Stream<T> =>
        s.MergeImpl<T, T2>(f: static (left, _) => left, paramName: paramName);

    internal static Stream<T> MergeImpl<T, T2>(this IEnumerable<T2> s, Func<T, T, T> f, string paramName)
        where T2 : Stream<T>
    {
        Stream<T>[] inputs = [.. s];
        Elements.ThrowIfAnyNull(items: inputs, paramName: paramName);

        return MergeImpl(inputs: inputs, f: f);
    }

    // The check of the elements comes before the merge links a stream. Thus, a collection with a null
    // element leaves no link.
    internal static Stream<IReadOnlyList<T>> MergeToListImpl<T, T2>(this IEnumerable<T2> s, string paramName)
        where T2 : Stream<T>
    {
        Stream<T>[] inputs = [.. s];
        Elements.ThrowIfAnyNull(items: inputs, paramName: paramName);

        return TransactionInternal.Apply(
            code: static (transaction, _, state) => MergeToList(transaction: transaction, inputs: state),
            state: inputs);
    }

    // SodaFlow 6.0.0 and SodaFlow.FSharp 6.0.0 call this overload, and they accept a 6.x core. Keep it until 7.0.0.
    // See "Why a wrapper and its core move together" in CONTRIBUTING.md.
    [Obsolete(PublishedWrappers.ObsoleteOverloadMessage)]
    internal static Stream<T> OrElseImpl<T, T2>(this IEnumerable<T2> s)
        where T2 : Stream<T> =>
        s.OrElseImpl<T, T2>(paramName: "streams");

    // The array is the merge's own copy. This is not an extension method, as the array overload of
    // LiftBehaviorsImpl is not.
    private static Stream<T> MergeImpl<T>(Stream<T>[] inputs, Func<T, T, T> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                MergeMany(transaction: transaction, inputs: state.Inputs, f: state.F),
            state: (Inputs: inputs, F: f));

    /// <summary>
    ///     Merges the inputs through one node. Each input keeps its value of the
    ///     transaction in a slot at its own index. An <see cref="OnceGate" /> queues
    ///     one action at the output node at the first arrival. The action folds the
    ///     slots from the first index and sends one time.
    /// </summary>
    /// <remarks>
    ///     Before, this was a balanced tree of pairwise merges, with a coalesce
    ///     node for each pair. An input then crossed about log2 n nodes, and one
    ///     input crossed a merge with no partner. Here an input crosses one node,
    ///     whatever n is. The fold goes from the first index. Thus, the value of
    ///     the stream earlier in the list goes to the left of <paramref name="f" />,
    ///     whatever the sequence the inputs arrived in. An input that fires more
    ///     than one time in a transaction folds into its own slot first, in the
    ///     sequence of its firings. A coalesce did the same. A transaction that
    ///     fails clears the slots, thus a value from it does not go to the next one.
    ///     An empty slot is the default of the struct. The value of an input goes
    ///     into <see cref="MaybeInternal{T}" />, thus a null value and an empty
    ///     slot stay apart.
    /// </remarks>
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    private static Stream<T> MergeMany<T>(TransactionInternal transaction, Stream<T>[] inputs, Func<T, T, T> f)
    {
        switch (inputs.Length)
        {
            case 0:
                return new Stream<T>();
            case 1:
                return inputs[0];
            case 2:
                return MergeTwo<T>.Create(
                    transaction: transaction,
                    firstStream: inputs[0],
                    secondStream: inputs[1],
                    f: f);
        }

        IKeepListenersAlive[] roots = new IKeepListenersAlive[inputs.Length];

        for (int i = 0; i < inputs.Length; i++)
        {
            roots[i] = inputs[i].KeepListenersAlive;
        }

        ListMerge<T> merge =
            new(
                outStream: new Stream<T>(
                    keepListenersAlive: KeepListenersAliveInternal.Combine(roots),
                    node: new DemandStreamNode<T>()),
                count: inputs.Length,
                f: f);

        Stream<T> resultStream = merge.Out;

        for (int i = 0; i < inputs.Length; i++)
        {
            resultStream =
                resultStream.UnsafeAttachListener(
                    inputs[i]
                        .Listen(
                            target: merge.Node,
                            transaction: transaction,
                            action: new MergeInput<T>(merge: merge, index: i),
                            suppressEarlierFirings: false));
        }

        return resultStream;
    }

    /// <summary>
    ///     Merges the inputs through one node, and sends the values of each
    ///     transaction in one list. The gate keeps each value at the position of its
    ///     input, thus the list has the order of the inputs.
    /// </summary>
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    private static Stream<IReadOnlyList<T>> MergeToList<T>(TransactionInternal transaction, Stream<T>[] inputs)
    {
        if (inputs.Length == 0)
        {
            return new Stream<IReadOnlyList<T>>();
        }

        IKeepListenersAlive keepListenersAlive;

        if (inputs.Length == 1)
        {
            keepListenersAlive = inputs[0].KeepListenersAlive;
        }
        else
        {
            IKeepListenersAlive[] roots = new IKeepListenersAlive[inputs.Length];

            for (int i = 0; i < inputs.Length; i++)
            {
                roots[i] = inputs[i].KeepListenersAlive;
            }

            keepListenersAlive = KeepListenersAliveInternal.Combine(roots);
        }

        AllFiringsListGate<T> gate =
            new(
                new Stream<IReadOnlyList<T>>(
                    keepListenersAlive: keepListenersAlive,
                    node: new DemandStreamNode<IReadOnlyList<T>>()));

        Stream<IReadOnlyList<T>> resultStream = gate.Out;

        for (int i = 0; i < inputs.Length; i++)
        {
            resultStream =
                resultStream.UnsafeAttachListener(
                    inputs[i]
                        .Listen(
                            target: gate.Node,
                            transaction: transaction,
                            action: new MergeToListInput<T>(gate: gate, position: i),
                            suppressEarlierFirings: false));
        }

        return resultStream;
    }

    // MaybeInternal is the optional type of this assembly, and TryGetValue reads it with no closure.
    internal static Stream<T> FilterSomeInternal<T>(this Stream<MaybeInternal<T>> stream)
    {
        Stream<T> outStream = new(keepListenersAlive: stream.KeepListenersAlive, node: new DemandStreamNode<T>());

        return stream.LinkAndAttach(outStream: outStream, action: new FilterSomeInternalAction<T>(outStream));
    }

    /// <summary>
    ///     Maps and filters in one node. This is <c>stream.MapImpl(f).FilterSomeInternal()</c>
    ///     with one stream, one node, and one listener, and not two of each. It allocates
    ///     nothing for a firing that gives no value.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The per-key cells of a collection are a map and then a filter. The map gives a
    ///         value for one key and no value for each other key. One node for the two makes each
    ///         such cell allocate approximately one kilobyte less, which is one quarter of its
    ///         cost.
    ///     </para>
    ///     <para>
    ///         Each language surface gives its own <c>FilterSome</c> and <c>Choose</c> through
    ///         this method. The surface changes its optional type to this one in
    ///         <paramref name="f" />, which reads the value with no callback. A match delegate in
    ///         its place gets a closure and a delegate at each firing.
    ///     </para>
    /// </remarks>
    internal static Stream<TResult> ChooseInternal<T, TResult>(this Stream<T> stream, Func<T, MaybeInternal<TResult>> f)
    {
        Stream<TResult> outStream =
            new(keepListenersAlive: stream.KeepListenersAlive, node: new DemandStreamNode<TResult>());

        return stream.LinkAndAttach(
            outStream: outStream,
            action: new ChooseInternalAction<T, TResult>(outStream: outStream, f: f));
    }

    // The output of the list merge, its slots, and the gate. Before, the slots, the fold, and the
    // clear of the slots were a closure and two delegates beside the gate.
    private sealed class ListMerge<T>(in Stream<T> outStream, in int count, in Func<T, T, T> f) : OnceGate
    {
        internal readonly Stream<T> Out = outStream;
        private readonly Func<T, T, T> f = f;
        private readonly MaybeInternal<T>[] slots = new MaybeInternal<T>[count];

        internal override Node Node => this.Out.Node;

        internal void Fold(TransactionInternal transaction, int index, T value)
        {
            this.slots[index] =
                this.slots[index].TryGetValue(out T earlier)
                    ? MaybeInternal.Some(this.f(arg1: earlier, arg2: value))
                    : MaybeInternal.Some(value);

            this.Arrived(transaction);
        }

        private protected override void Run(TransactionInternal transaction)
        {
            MaybeInternal<T> folded = MaybeInternal<T>.None;

            // The function can throw before the loop gets to each slot. Thus, the catch clears the
            // slots that the loop did not get to. Otherwise, the next transaction folds their values.
            try
            {
                // ReSharper disable once ForCanBeConvertedToForeach - An index, thus the slot can be cleared in place.
                for (int index = 0; index < this.slots.Length; index++)
                {
                    if (!this.slots[index].TryGetValue(out T held))
                    {
                        continue;
                    }

                    this.slots[index] = MaybeInternal<T>.None;

                    folded =
                        folded.TryGetValue(out T left)
                            ? MaybeInternal.Some(this.f(arg1: left, arg2: held))
                            : MaybeInternal.Some(held);
                }
            }
            catch
            {
                // Discard does not throw, thus the caller gets the exception of the function. See
                // Discard.
                this.Discard();

                throw;
            }

            if (folded.TryGetValue(out T value))
            {
                this.Out.Send(transaction: transaction, a: value);
            }
        }

        // The catch in Run calls this before it throws the exception of the function again. A throw
        // here replaces that exception. Thus, this must not throw. It only clears an array of its own.
        // Put code that can throw in a try of its own.
        private protected override void Discard() =>
            Array.Clear(array: this.slots, index: 0, length: this.slots.Length);
    }

    // The actions of the links above. Each holds what its lambda captured, and is the listener
    // that the output attaches. See StreamAction.
    private sealed class MergeInput<T>(in ListMerge<T> merge, in int index) : StreamAction<T>
    {
        private readonly int index = index;
        private readonly ListMerge<T> merge = merge;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.merge.Fold(transaction: transaction, index: this.index, value: value);
    }

    private sealed class MergeToListInput<T>(in AllFiringsListGate<T> gate, in int position) : StreamAction<T>
    {
        private readonly AllFiringsListGate<T> gate = gate;
        private readonly int position = position;

        public override void Fire(TransactionInternal transaction, T value) =>
            this.gate.Fire(transaction: transaction, at: this.position, fired: value);
    }

    private sealed class FilterSomeInternalAction<T>(in Stream<T> outStream) : StreamAction<MaybeInternal<T>>
    {
        private readonly Stream<T> outStream = outStream;

        public override void Fire(TransactionInternal transaction, MaybeInternal<T> value)
        {
            if (value.TryGetValue(out T v))
            {
                this.outStream.Send(transaction: transaction, a: v);
            }
        }
    }

    private sealed class ChooseInternalAction<T, TResult>(
        in Stream<TResult> outStream,
        in Func<T, MaybeInternal<TResult>> f)
        : StreamAction<T>
    {
        private readonly Func<T, MaybeInternal<TResult>> f = f;
        private readonly Stream<TResult> outStream = outStream;

        public override void Fire(TransactionInternal transaction, T value)
        {
            if (this.f(value).TryGetValue(out TResult v))
            {
                this.outStream.Send(transaction: transaction, a: v);
            }
        }
    }

    /// <summary>
    ///     Fires the last value of a stream after a time with no other value. Each
    ///     firing moves the time of the alarm, thus a sequence of firings with no
    ///     space between them gives one value.
    /// </summary>
    /// <remarks>
    ///     The deadline is a loop: the alarm reads the cell, and the cell reads the
    ///     alarm. A firing in the transaction of the alarm arms the deadline again,
    ///     because <c>arm</c> is the left side of the OrElse. With <c>cleared</c> on
    ///     the left, that value never fires.
    ///     <para>
    ///         The alarm also clears the deadline, and that is a guard and not a
    ///         necessity. <c>at</c> sets a timer at each change of the cell, thus a
    ///         deadline that stays fires one time only. The guard is for an <c>arm</c>
    ///         that gives the same time two times: the cell then changes at each
    ///         firing, and the alarm comes. No test covers it, because the contract of
    ///         <c>arm</c> is a time after the time that it reads.
    ///     </para>
    ///     <para>
    ///         This method holds the time type and the deadline type as parameters,
    ///         and knows no optional type. Thus, each language surface gives its own:
    ///         <c>arm</c> makes the deadline that the timer system reads, and
    ///         <c>disarmed</c> is the value for no alarm.
    ///     </para>
    ///     <para>
    ///         The cell of the last value is behind the stream by one transaction.
    ///         That costs nothing here, because the alarm comes in a transaction after
    ///         the firing that set it.
    ///     </para>
    /// </remarks>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <typeparam name="TTime">The type of a point in time.</typeparam>
    /// <typeparam name="TDeadline">
    ///     The type that the timer system reads, which can
    ///     hold no time.
    /// </typeparam>
    /// <param name="stream">The stream to debounce.</param>
    /// <param name="timeBehavior">The clock.</param>
    /// <param name="at">Makes a stream that fires at the time in a cell.</param>
    /// <param name="arm">Makes the deadline for a firing at a time.</param>
    /// <param name="disarmed">The deadline with no time in it.</param>
    /// <returns>A stream that fires the last value after a time with no other value.</returns>
    internal static Stream<T> DebounceImpl<T, TTime, TDeadline>(
        this Stream<T> stream,
        Behavior<TTime> timeBehavior,
        Func<Cell<TDeadline>, Stream<TTime>> at,
        Func<TTime, TDeadline> arm,
        TDeadline disarmed) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                Debounce(
                    transaction: transaction,
                    stream: state.S,
                    timeBehavior: state.Time,
                    at: state.At,
                    arm: state.Arm,
                    disarmed: state.Disarmed),
            state: (S: stream, Time: timeBehavior, At: at, Arm: arm, Disarmed: disarmed));

    private static Stream<T> Debounce<T, TTime, TDeadline>(
        TransactionInternal transaction,
        Stream<T> stream,
        Behavior<TTime> timeBehavior,
        Func<Cell<TDeadline>, Stream<TTime>> at,
        Func<TTime, TDeadline> arm,
        TDeadline disarmed)
    {
        (Stream<TTime> alarmStream, Cell<MaybeInternal<T>> latestCell) =
            LoopedCell<TDeadline>.WithCapturesImpl(
                    transaction: transaction,
                    state: (S: stream, Time: timeBehavior, At: at, Arm: arm, Disarmed: disarmed),
                    f: static (deadline, state) =>
                    {
                        (Stream<T> stream, Behavior<TTime> timeBehavior, Func<Cell<TDeadline>, Stream<TTime>> at,
                            Func<TTime, TDeadline> arm, TDeadline disarmed) = state;

#pragma warning disable SF1003 // The function is the timer's At, which fires in a new transaction.
                        Stream<TTime> alarmStream = at(deadline);
#pragma warning restore SF1003 // The function is the timer's At, which fires in a new transaction.

                        // The value of each firing, for the alarm to read. This holds MaybeInternal and not
                        // the optional type of a caller. The alarm comes after a firing, thus the first value of
                        // this cell never reaches the result.
                        Cell<MaybeInternal<T>> latestCell =
                            stream.MapImpl(MaybeInternal.Some).HoldImpl(MaybeInternal<T>.None);

                        Stream<TDeadline> armedStream =
                            stream.SnapshotImpl(behavior: timeBehavior, f: (_, now) => arm(now));

                        Stream<TDeadline> clearedStream = alarmStream.MapToImpl(disarmed);

                        return (
                            Cell: armedStream.OrElseImpl(clearedStream).HoldImpl(disarmed),
                            Captures: (Alarm: alarmStream, Latest: latestCell));
                    })
                .Captures;

        return alarmStream.SnapshotImpl(latestCell).FilterSomeInternal();
    }
}
