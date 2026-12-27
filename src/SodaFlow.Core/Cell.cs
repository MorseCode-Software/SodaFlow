using System;
using JetBrains.Annotations;

namespace SodaFlow;

internal static class CellInternal
{
    internal static Cell<T> ConstantImpl<T>(T value) => new(value);

    internal static Cell<T> ConstantLazyImpl<T>(LazySample<T> value) =>
        TransactionInternal.Apply(
            code: static (transaction, _, value) =>
                StreamInternal.NeverImpl<T>().HoldLazyCellInternal(transaction: transaction, initialValue: value),
            state: value);

    internal static CellSink<T> CreateSinkImpl<T>(T initialValue) => new(initialValue);

    internal static CellSink<T> CreateSinkImpl<T>(T initialValue, Func<T, T, T> coalesce) =>
        new(initialValue: initialValue, coalesce: coalesce);

    internal static CellStreamSink<T> CreateStreamSinkImpl<T>() => new();

    internal static CellStreamSink<T> CreateStreamSinkImpl<T>(Func<T, T, T> coalesce) => new(coalesce);
}

/// <summary>
///     A value that changes with time in discrete steps.
/// </summary>
/// <remarks>
///     A cell is also a <see cref="Behavior{T}" />. Thus, an operation that takes a
///     behavior also takes a cell.
/// </remarks>
/// <typeparam name="T">The type of the value.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
public class Cell<T> : Behavior<T>, ICell<T>
{
    // SodaFlow builds this on first use and does not hold it in a Lazy. A Lazy and its
    // necessary closure are three objects for each cell. SodaFlow makes a cell for each Hold,
    // Map, and Lift, and a caller calls Updates or Calm on only a few of them.
    //
    // This field is volatile, because the fast path below reads it when there is no
    // transaction. Thus, that reader holds no lock. SodaFlow does the write while it holds the
    // transaction lock. A release without an acquire gives that reader no guarantee. The reader could see the reference from this
    // write and then read the fields of the Stream from a stale cache. This is the usual
    // double-checked locking problem. The x86 and x64 architectures prevent the sequence change
    // that shows it, but arm64 does not. Consumers of net6.0 and netstandard2.0 run on arm64.
    //
    // A stale null is not a defect, because the reader then takes the slow path and gets the
    // same answer. Volatile prevents the incomplete Stream.
    private volatile Stream<T>? updatesStream;

    internal Cell(T value)
        : base(value)
    {
    }

    internal Cell(Stream<T> stream, T initialValue)
        : base(stream: stream, initialValue: initialValue)
    {
    }

    internal Cell(TransactionInternal transaction, Stream<T> stream, LazySample<T> lazyInitialValue)
        : base(transaction: transaction, stream: stream, lazyInitialValue: lazyInitialValue)
    {
    }

    internal Cell(TransactionInternal transaction, IDerivation<T> derivation)
        : base(transaction: transaction, derivation: derivation)
    {
    }

    // SodaFlow creates this in the transaction, thus the test and the set are safe while they
    // hold no lock of their own. The library runs one transaction at a time across the process,
    // thus only one thread can be here. See the remarks on SodaFlow.Transaction.
    internal Stream<T> UpdatesImpl =>
        this.updatesStream
        ?? TransactionInternal.Apply(
            code: static (transaction, _, cell) => cell.CoalescedUpdates(transaction),
            state: this);

    // The updates of a cell, one for each transaction. Updates() gives the updates of the behavior,
    // which are not coalesced.
    internal Stream<T> CoalescedUpdates(TransactionInternal transaction) =>
        // ReSharper disable once NonAtomicCompoundOperator - This is fine since the updates field is only
        // set within a Transaction.
        this.updatesStream ??= this.Updates().Coalesce(transaction1: transaction, f: static (_, right) => right);

    internal Stream<T> ValuesImpl =>
        TransactionInternal.Apply(code: static (transaction, _, cell) => cell.Value(transaction), state: this);

    // The handler gets the current value in the transaction of the call. A throw there fails that
    // transaction, and the call stops the link that it made. See StopTheLinkOfAFailedListen.
    internal IListenerInternal ListenImpl(Action<T> handler)
    {
        HandlerAction<T> action = new(handler);

        try
        {
            return TransactionInternal.Apply(
                code: static (transaction, _, state) =>
                    state.Self.Value(transaction)
                        .Listen(
                            target: Node<T>.Null,
                            transaction: transaction,
                            action: state.Action,
                            suppressEarlierFirings: false),
                state: (Self: this, Action: action));
        }
        catch
        {
            Stream<T>.StopTheLinkOfAFailedListen(action);

            throw;
        }
    }

    // This hides the map of the behavior, because the map of a cell is a cell.
    internal new Cell<TResult> MapImpl<TResult>(Func<T, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                new Cell<TResult>(
                    transaction: transaction,
                    derivation: MapDerivation<T, TResult>.Create(
                        transaction: transaction,
                        sourceBehavior: state.Self,
                        f: state.F)),
            state: (Self: this, F: f));

    // ICell<TBase> lets a caller give this cell only if TBase is a base type of T.
    // Widen to the type itself gives this cell, and makes no map.
    Cell<TBase> ICell<T>.WidenCell<TBase>() =>
        this as Cell<TBase> ?? this.MapImpl(WidenInternal.As<T, TBase>);

    TResult ICell<T>.Accept<TResult>(ICellVisitor<T, TResult> visitor) => visitor.Visit(this);

    internal Cell<TResult> LiftImpl<T2, TResult>(
        Cell<T2> secondCell,
        Func<T, T2, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, TResult>.Create(
                        transaction: transaction,
                        firstBehavior: state.Self,
                        secondBehavior: state.B2,
                        f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, F: f));

    internal Cell<TResult> LiftImpl<T2, T3, TResult>(
        Cell<T2> secondCell,
        Cell<T3> thirdCell,
        Func<T, T2, T3, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, T3, TResult>.Create(transaction: transaction, firstBehavior: state.Self, secondBehavior: state.B2, thirdBehavior: state.B3, f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, B3: thirdCell, F: f));

    internal Cell<TResult> LiftImpl<T2, T3, T4, TResult>(
        Cell<T2> secondCell,
        Cell<T3> thirdCell,
        Cell<T4> fourthCell,
        Func<T, T2, T3, T4, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, T3, T4, TResult>.Create(transaction: transaction, firstBehavior: state.Self, secondBehavior: state.B2, thirdBehavior: state.B3, fourthBehavior: state.B4, f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, B3: thirdCell, B4: fourthCell, F: f));

    internal Cell<TResult> LiftImpl<T2, T3, T4, T5, TResult>(
        Cell<T2> secondCell,
        Cell<T3> thirdCell,
        Cell<T4> fourthCell,
        Cell<T5> fifthCell,
        Func<T, T2, T3, T4, T5, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, T3, T4, T5, TResult>.Create(transaction: transaction, firstBehavior: state.Self, secondBehavior: state.B2, thirdBehavior: state.B3, fourthBehavior: state.B4, fifthBehavior: state.B5, f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, B3: thirdCell, B4: fourthCell, B5: fifthCell, F: f));

    internal Cell<TResult> LiftImpl<T2, T3, T4, T5, T6, TResult>(
        Cell<T2> secondCell,
        Cell<T3> thirdCell,
        Cell<T4> fourthCell,
        Cell<T5> fifthCell,
        Cell<T6> sixthCell,
        Func<T, T2, T3, T4, T5, T6, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, T3, T4, T5, T6, TResult>.Create(transaction: transaction, firstBehavior: state.Self, secondBehavior: state.B2, thirdBehavior: state.B3, fourthBehavior: state.B4, fifthBehavior: state.B5, sixthBehavior: state.B6, f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, B3: thirdCell, B4: fourthCell, B5: fifthCell, B6: sixthCell, F: f));

    internal Cell<TResult> LiftImpl<T2, T3, T4, T5, T6, T7, TResult>(
        Cell<T2> secondCell,
        Cell<T3> thirdCell,
        Cell<T4> fourthCell,
        Cell<T5> fifthCell,
        Cell<T6> sixthCell,
        Cell<T7> seventhCell,
        Func<T, T2, T3, T4, T5, T6, T7, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, T3, T4, T5, T6, T7, TResult>.Create(transaction: transaction, firstBehavior: state.Self, secondBehavior: state.B2, thirdBehavior: state.B3, fourthBehavior: state.B4, fifthBehavior: state.B5, sixthBehavior: state.B6, seventhBehavior: state.B7, f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, B3: thirdCell, B4: fourthCell, B5: fifthCell, B6: sixthCell,
                B7: seventhCell, F: f));

    internal Cell<TResult> LiftImpl<T2, T3, T4, T5, T6, T7, T8, TResult>(
        Cell<T2> secondCell,
        Cell<T3> thirdCell,
        Cell<T4> fourthCell,
        Cell<T5> fifthCell,
        Cell<T6> sixthCell,
        Cell<T7> seventhCell,
        Cell<T8> eighthCell,
        Func<T, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
                LiftOutput<T, T2, T3, T4, T5, T6, T7, T8, TResult>.Create(transaction: transaction, firstBehavior: state.Self, secondBehavior: state.B2, thirdBehavior: state.B3, fourthBehavior: state.B4, fifthBehavior: state.B5, sixthBehavior: state.B6, seventhBehavior: state.B7, eighthBehavior: state.B8, f: state.F)
                    .HoldCell(transaction),
            state: (Self: this, B2: secondCell, B3: thirdCell, B4: fourthCell, B5: fifthCell, B6: sixthCell,
                B7: seventhCell, B8: eighthCell, F: f));

    internal Cell<TResult> ApplyImpl<TResult>(Cell<Func<T, TResult>> functionCell) =>
        functionCell.LiftImpl(secondCell: this, f: static (function, value) => function(value));

    // One transaction for the two samples, the updates, the calm, and the hold. Before, each
    // step opened its own transaction when no transaction was open. One calm then cost four
    // lock acquisitions, four runs of the start hooks, and four transaction objects.
    internal Cell<T> CalmImpl(Func<T, T, bool> areEqual) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) => state.Self.Calm(transaction: transaction, areEqual: state.AreEqual),
            state: (Self: this, AreEqual: areEqual));

    private Cell<T> Calm(TransactionInternal transaction, Func<T, T, bool> areEqual)
    {
        LazySample<T> initA = this.SampleLazy(transaction);
        LazySample<MaybeInternal<T>> mInitA = this.SampleLazyMapped(transaction: transaction, f: MaybeInternal.Some);

        return this.CoalescedUpdates(transaction)
            .Calm(transaction1: transaction, init: mInitA, areEqual: areEqual)
            .HoldLazyCellInternal(transaction: transaction, initialValue: initA);
    }
}
