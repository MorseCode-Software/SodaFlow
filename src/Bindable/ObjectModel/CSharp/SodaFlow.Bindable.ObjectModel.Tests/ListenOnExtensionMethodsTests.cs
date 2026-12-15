using System;
using System.Collections.Generic;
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
        StreamSink<int> sink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener l = sink.ListenOn(scheduler: BindingScheduler.Immediate, handler: seen.Add);

        sink.Send(1);
        sink.Send(2);

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACellGivesItsCurrentValueAndThenEachUpdate()
    {
        CellSink<int> sink = Cell.CreateSink(5);
        List<int> seen = [];
        using IListener l = sink.ListenOn(scheduler: BindingScheduler.Immediate, handler: seen.Add);

        sink.Send(6);

        await Assert.That(seen).IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching);
    }

    // BindingScheduler.Immediate runs the handler with no transaction open. Thus, a send from the
    // handler goes into a transaction of its own.
    [Test]
    public async Task TheHandlerCanSendToASink()
    {
        StreamSink<int> source = Stream.CreateSink<int>();
        StreamSink<int> target = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener t = target.Listen(seen.Add);
        using IListener l = source.ListenOn(scheduler: BindingScheduler.Immediate, handler: v => target.Send(v * 10));

        source.Send(1);
        source.Send(2);

        await Assert.That(seen).IsEquivalentTo(expected: [10, 20], ordering: CollectionOrdering.Matching);
    }

    // A handler that waits for a transaction on a different thread. A handler of Listen holds the
    // transaction lock, and that wait is a deadlock. The handler here holds no lock.
    [Test]
    public async Task TheHandlerCanWaitForATransactionOnADifferentThread()
    {
        StreamSink<int> sink = Stream.CreateSink<int>();
        List<bool> completed = [];

        using IListener l = sink.ListenOn(
            scheduler: BindingScheduler.Immediate,
            handler: _ => completed.Add(
                Task.Run(static () => Transaction.RunVoid(static () => { })).Wait(TimeSpan.FromSeconds(10))));

        sink.Send(1);

        await Assert.That(completed).IsEquivalentTo(expected: [true], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AThrowFromTheHandlerComesOutOfTheActionOfTheScheduler()
    {
        StreamSink<int> sink = Stream.CreateSink<int>();
        List<int> seen = [];
        using IListener committed = sink.Listen(seen.Add);

        using IListener l = sink.ListenOn(
            scheduler: BindingScheduler.Immediate,
            handler: static _ => throw new InvalidOperationException("from the handler"));

        await Assert.That(() => sink.Send(1)).ThrowsExactly<InvalidOperationException>();

        await Assert.That(seen).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching)
            .Because("the throw comes after the transaction committed");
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
}
