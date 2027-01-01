using System;
using System.Collections;
using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     The output of a merge of the streams of a collection, and the firings of one
///     transaction. Each stream gives its firings with its position in the
///     collection. The gate sends one value after the last of them.
/// </summary>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
/// <typeparam name="TOut">The type of the values of the output.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this gate keeps, which the base does not.
internal abstract class MergeGate<TEvent, TOut>(in Stream<TOut> outStream) : OnceGate
{
    internal readonly Stream<TOut> Out = outStream;

    internal override Node Node => this.Out.Node;

    internal abstract void Fire(TransactionInternal transaction, int at, TEvent fired);
}

/// <summary>
///     The gate of <c>OrElseStreams</c>: the first firing of the stream at the
///     lowest position. Thus, it holds one value, whatever the number of streams.
/// </summary>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this gate keeps, which the base does not.
internal sealed class FirstFiringGate<TEvent>(in Stream<TEvent> outStream) : MergeGate<TEvent, TEvent>(outStream)
{
    private int position = int.MaxValue;
    private TEvent? value;

    internal override void Fire(TransactionInternal transaction, int at, TEvent fired)
    {
        if (at < this.position)
        {
            this.position = at;
            this.value = fired;
        }

        this.Arrived(transaction);
    }

    private protected override void Run(TransactionInternal transaction)
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Run comes only after Fire, which sets the value.
        TEvent fired = this.value!;
        this.Discard();
        this.Out.Send(transaction: transaction, a: fired);
    }

    private protected override void Discard()
    {
        this.position = int.MaxValue;
        this.value = default;
    }
}

/// <summary>
///     Each firing of the transaction, in the order of the positions of the
///     streams. Firings at one position keep the order in which they came. The
///     output is read-only, and is not an array.
/// </summary>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
/// <typeparam name="TOut">The type of the values of the output.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this gate keeps, which the base does not.
internal abstract class AllFiringsGateBase<TEvent, TOut>(in Stream<TOut> outStream) : MergeGate<TEvent, TOut>(outStream)
{
    /// <summary>
    ///     The firings of the open transaction. The array keeps its capacity. Thus, a
    ///     transaction allocates only the array that it sends.
    /// </summary>
    private Firing[] firings = [];

    private int count;

    /// <summary>True while each firing came at a position not lower than the one before it.</summary>
    private bool inOrder = true;

    internal sealed override void Fire(TransactionInternal transaction, int at, TEvent fired)
    {
        if (this.count == this.firings.Length)
        {
            Array.Resize(array: ref this.firings, newSize: Math.Max(val1: 4, val2: this.count * 2));
        }

        if (this.count > 0 && at < this.firings[this.count - 1].Position)
        {
            this.inOrder = false;
        }

        this.firings[this.count] = new Firing(position: at, order: this.count, value: fired);
        this.count++;
        this.Arrived(transaction);
    }

    // The sort is not stable. Thus, each firing holds the order in which it came, and the sort
    // compares that order where two positions are equal.
    private protected AllFirings<TEvent> TakeFirings()
    {
        if (!this.inOrder)
        {
            Array.Sort(array: this.firings, index: 0, length: this.count, comparer: FiringComparer.Instance);
        }

        TEvent[] values = new TEvent[this.count];

        for (int i = 0; i < values.Length; i++)
        {
            values[i] = this.firings[i].Value;
        }

        this.Discard();

        return new AllFirings<TEvent>(values);
    }

    // The clear removes each value from the array. Thus, the gate keeps no value of a transaction
    // alive after that transaction.
    private protected sealed override void Discard()
    {
        Array.Clear(array: this.firings, index: 0, length: this.count);
        this.count = 0;
        this.inOrder = true;
    }

    private readonly struct Firing(int position, int order, TEvent value)
    {
        internal readonly int Position = position;
        internal readonly int Order = order;
        internal readonly TEvent Value = value;
    }

    private sealed class FiringComparer : IComparer<Firing>
    {
        internal static readonly FiringComparer Instance = new();

        public int Compare(Firing x, Firing y)
        {
            int byPosition = x.Position.CompareTo(y.Position);

            return byPosition != 0 ? byPosition : x.Order.CompareTo(y.Order);
        }
    }
}

/// <summary>The gate of <c>MergeStreams</c>, which sends a collection.</summary>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this gate sends, which the base does not.
internal sealed class AllFiringsGate<TEvent>(in Stream<IReadOnlyCollection<TEvent>> outStream)
    : AllFiringsGateBase<TEvent, IReadOnlyCollection<TEvent>>(outStream)
{
    private protected override void Run(TransactionInternal transaction) =>
        this.Out.Send(transaction: transaction, a: this.TakeFirings());
}

/// <summary>The gate of <c>MergeToList</c>, which sends a list.</summary>
/// <typeparam name="TEvent">The type of the values of the streams.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says what this gate sends, which the base does not.
internal sealed class AllFiringsListGate<TEvent>(in Stream<IReadOnlyList<TEvent>> outStream)
    : AllFiringsGateBase<TEvent, IReadOnlyList<TEvent>>(outStream)
{
    private protected override void Run(TransactionInternal transaction) =>
        this.Out.Send(transaction: transaction, a: this.TakeFirings());
}

/// <summary>
///     The values of one transaction, read-only. Each listener gets the same
///     object. Thus, a listener cannot cast it to an array or a list and change
///     what the other listeners see. It holds only the array. Thus, it costs 24
///     bytes.
/// </summary>
/// <typeparam name="TEvent">The type of the values.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The summary says why the values are read-only.
internal sealed class AllFirings<TEvent>(in TEvent[] values) : IReadOnlyList<TEvent>
{
    private readonly TEvent[] values = values;

    public int Count => this.values.Length;

    public TEvent this[int index] => this.values[index];

    public IEnumerator<TEvent> GetEnumerator() => ((IEnumerable<TEvent>)this.values).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
}
