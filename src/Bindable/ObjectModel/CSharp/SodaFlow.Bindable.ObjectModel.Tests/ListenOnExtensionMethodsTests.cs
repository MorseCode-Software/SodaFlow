using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

// Covers the forms of ListenOn that use a binding scheduler. The tests of SodaFlow cover the
// queue of the values and the disposal.
public sealed class ListenOnExtensionMethodsTests
{
    [Test]
    public async Task AStreamValueGoesToTheHandlerThroughTheScheduler()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener listener = streamSink.ListenOn(scheduler: BindingScheduler.Immediate, handler: seen.Add);

        streamSink.Send(1);
        streamSink.Send(2);

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellGivesItsCurrentValueAndThenEachUpdate()
    {
        CellSink<int> cellSink = Cell.CreateSink(5);
        List<int> seen = [];
        using IListener listener = cellSink.ListenOn(scheduler: BindingScheduler.Immediate, handler: seen.Add);

        cellSink.Send(6);

        await Assert.That(seen).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    // BindingScheduler.Immediate runs the handler with no transaction open. Thus, a send from the
    // handler goes into a transaction of its own.
    [Test]
    public async Task TheHandlerCanSendToASink()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        StreamSink<int> targetStreamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener targetListener = targetStreamSink.Listen(seen.Add);

        using IListener sourceListener =
            sourceStreamSink.ListenOn(
                scheduler: BindingScheduler.Immediate,
                handler: v => targetStreamSink.Send(v * 10));

        sourceStreamSink.Send(1);
        sourceStreamSink.Send(2);

        await Assert.That(seen).IsEquivalentTo(expected: [10, 20], ordering: CollectionOrdering.Matching);
    }

    // A handler that waits for a transaction on a different thread. A handler of Listen holds the
    // transaction lock, and that wait is a deadlock. The handler here holds no lock.
    [Test]
    public async Task TheHandlerCanWaitForATransactionOnADifferentThread()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<bool> completed = [];

        using IListener listener = streamSink.ListenOn(
            scheduler: BindingScheduler.Immediate,
            handler: _ => completed.Add(
                Task.Run(static () => Transaction.RunVoid(static () => { })).Wait(TimeSpan.FromSeconds(10))));

        streamSink.Send(1);

        await Assert.That(completed).IsEquivalentTo(expected: [true], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AThrowFromTheHandlerComesOutOfTheActionOfTheScheduler()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener committedListener = streamSink.Listen(seen.Add);

        using IListener listener = streamSink.ListenOn(
            scheduler: BindingScheduler.Immediate,
            handler: static _ => throw new InvalidOperationException("from the handler"));

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the throw comes after the transaction committed");
    }

    // The listener that throws has a higher rank than the posted listener. Thus, the posted
    // listener fires first, and the transaction fails after it.
    [Test]
    public async Task AValueOfATransactionThatFailsDoesNotGetToTheHandlerThroughTheImmediateScheduler()
    {
        CellSink<int> inputCellSink = Cell.CreateSink(5);
        List<int> handled = [];
        using IListener listener = inputCellSink.ListenOn(scheduler: BindingScheduler.Immediate, handler: handled.Add);
        using IListener throwerListener = ThrowOnSeven(inputCellSink.Updates());

        await Assert.That(() => inputCellSink.Send(7)).ThrowsExactly<InvalidOperationException>();

        inputCellSink.Send(8);

        await Assert.That(handled).IsEquivalentTo(expected: [5, 8], ordering: CollectionOrdering.Matching);
    }

    // A dispatcher gets one batch for each transaction. A transaction that fails gives no value to
    // that batch.
    [Test]
    public async Task AValueOfATransactionThatFailsDoesNotGetToTheHandlerThroughAContext()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        StreamSink<int> inputStreamSink = Stream.CreateSink<int>();
        List<int> handled = [];
        using IListener listener = inputStreamSink.ListenOn(scheduler: scheduler, handler: handled.Add);
        using IListener throwerListener = ThrowOnSeven(inputStreamSink);

        await Assert.That(() => inputStreamSink.Send(7)).ThrowsExactly<InvalidOperationException>();

        inputStreamSink.Send(8);
        context.RunAll();

        await Assert.That(handled).IsEquivalentTo(expected: [8], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AStreamThatIsNullThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => ((Stream<int>)null!)
                .ListenOn(scheduler: BindingScheduler.Immediate, handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("stream");

    [Test]
    public async Task ASchedulerThatIsNullOnAStreamThrows() =>
        await Assert.That(static () => Stream.CreateSink<int>()
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                .ListenOn(scheduler: null!, handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("scheduler");

    [Test]
    public async Task AHandlerThatIsNullOnAStreamThrows() =>
        await Assert.That(static () => Stream.CreateSink<int>()
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                .ListenOn(scheduler: BindingScheduler.Immediate, handler: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("handler");

    [Test]
    public async Task ACellThatIsNullThrows() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => ((Cell<int>)null!)
                .ListenOn(scheduler: BindingScheduler.Immediate, handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("cell");

    [Test]
    public async Task ASchedulerThatIsNullOnACellThrows() =>
        await Assert.That(static () => Cell.CreateSink(0)
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                .ListenOn(scheduler: null!, handler: static _ => { }))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("scheduler");

    [Test]
    public async Task AHandlerThatIsNullOnACellThrows() =>
        await Assert.That(static () => Cell.CreateSink(0)
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                .ListenOn(scheduler: BindingScheduler.Immediate, handler: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("handler");

    // Four maps give the listener a rank above the rank of the source.
    private static IListener ThrowOnSeven(Stream<int> sourceStream) =>
        sourceStream.Map(static v => v).Map(static v => v).Map(static v => v).Map(static v => v)
            // ReSharper disable once ParameterOnlyUsedForPreconditionCheck.Local - The throw is the test.
            .Listen(static v =>
            {
                if (v == 7)
                {
                    throw new InvalidOperationException("rejected");
                }
            });

    // A synchronization context that keeps each item until the test runs it, as a dispatcher keeps
    // it until its thread is free.
    private sealed class QueueingContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> items = new();

        public override void Post(SendOrPostCallback d, object? state) => this.items.Enqueue((d, state));

        public override void Send(SendOrPostCallback d, object? state) =>
            throw new NotSupportedException("The scheduler must post and never send.");

        public void RunAll()
        {
            while (this.items.Count > 0)
            {
                (SendOrPostCallback callback, object? state) = this.items.Dequeue();
                callback(state);
            }
        }
    }
}
