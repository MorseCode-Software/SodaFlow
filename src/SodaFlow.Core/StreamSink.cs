using System;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     A stream that lets a caller send values into it. It connects the world of
///     I/O to the world of FRP. To give read access only, give the stream sink as
///     a <see cref="Stream{T}" />. That is a conversion to the base type, which
///     AsStream does in C#.
/// </summary>
/// <typeparam name="T">The type of values fired by the stream sink.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class StreamSink<T> : Stream<T>
{
    private readonly CoalesceAction<T> coalescer;

    internal StreamSink()
        : this(static (_, _) =>
            throw new InvalidOperationException(
                "A stream sink takes one send in each transaction. To send to it more than once in a transaction, make it with a function that combines the values: Stream.CreateSink(coalesce) in C#, or StreamSink.createWithCoalesce or sinkWithCoalesceS in F#."))
    {
    }

    internal StreamSink(Func<T, T, T> coalesce) => this.coalescer = new CoalesceAction<T>(f: coalesce, outStream: this);

    // For a sink that other sources drive, as the alarm of a timer. The waits on it go into the set
    // of those sources.
    internal StreamSink(IKeepListenersAlive keepListenersAlive, Func<T, T, T> coalesce)
        : base(keepListenersAlive) =>
        this.coalescer = new CoalesceAction<T>(f: coalesce, outStream: this);

    // A sink on a node of a subclass. The alarm of a timer system uses this. See TimerSystemInternal.
    internal StreamSink(IKeepListenersAlive keepListenersAlive, Func<T, T, T> coalesce, StreamNode<T> node)
        : base(keepListenersAlive: keepListenersAlive, node: node) =>
        this.coalescer = new CoalesceAction<T>(f: coalesce, outStream: this);

    // A static lambda with a state, and an entry with fields: no closure and no delegate for a
    // send from outside a transaction. The timer system's start hook sends one time in each
    // transaction in the process, which is where this showed.
    internal void SendImpl(T a) =>
        TransactionInternal.Apply(
            code: static (transaction, _, state) =>
            {
                if (transaction.InCallback > 0)
                {
                    throw new InvalidOperationException("Send may not be called inside a callback, such as a listener or the function of Map. To send from there, call Transaction.Post (Transaction.post in F#), which sends after this transaction, or compute the value in the graph.");
                }

                transaction.Send(new SendEntry(streamSink: state.Sink, value: state.Value));

                return UnitInternal.Value;
            },
            state: (Sink: this, Value: a));

    private sealed class SendEntry(in StreamSink<T> streamSink, in T value) : TransactionInternal.SendEntry
    {
        private readonly StreamSink<T> streamSink = streamSink;
        private readonly T value = value;

        internal override void Run(TransactionInternal transaction) =>
            this.streamSink.coalescer.Fire(transaction: transaction, value: this.value);
    }
}
