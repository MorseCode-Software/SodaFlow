using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// A Listen call that throws gives the caller no listener to dispose. Thus, the call must stop the
// link that it made. Before, the link stayed until a garbage collection, and each later send ran
// the handler again and failed, also for each other listener of the cell (B185).
public sealed class ListenFailureTests
{
    [Test]
    public async Task ACellListenWhoseHandlerThrowsAtTheFirstValueLeavesNoLink()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        List<int> others = [];
        int calls = 0;

        using IListener otherListener = cellSink.Map(static v => v * 10).Listen(others.Add);

        await Assert.That(() => cellSink.Listen(_ =>
            {
                calls++;

                throw new InvalidOperationException("handler");
            }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("handler");

        cellSink.Send(2);
        cellSink.Send(3);

        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(cellSink.Sample()).IsEqualTo(3);
        await Assert.That(others).IsEquivalentTo(expected: [10, 20, 30], ordering: CollectionOrdering.Matching);
    }

    // A stream listen throws when the link of its inputs throws. Here, the switch links again, and
    // the function of its selector throws. The call then stops the link that it made, and the
    // handler never runs. The link of the node already took the target out, thus the stop of a
    // link that did not link must do nothing.
    [Test]
    public async Task AStreamListenWhoseLinkThrowsLeavesNoLink()
    {
        StreamSink<int> sourceStreamSink = Stream.CreateSink<int>();
        CellSink<int> keyCellSink = Cell.CreateSink(0);
        bool selectorThrows = false;
        int calls = 0;
        List<int> seen = [];

        Stream<int> switchedStream = keyCellSink.Map(Stream<int> (_) =>
                // ReSharper disable once AccessToModifiedClosure - The test sets it between transactions on purpose.
                selectorThrows ? throw new InvalidOperationException("selector") : sourceStreamSink)
            .SwitchS();

        // A firing with no listener unlinks the switch. The new key then makes the value of the
        // selector stale, thus the link of the switch runs the function of the selector.
        sourceStreamSink.Send(0);
        selectorThrows = true;
        keyCellSink.Send(1);

        await Assert.That(() => switchedStream.Listen(_ => calls++))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("selector");

        selectorThrows = false;
        keyCellSink.Send(2);

        using IListener listener = switchedStream.Listen(seen.Add);

        sourceStreamSink.Send(5);

        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(seen).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // The post function runs after the commit, as an after-last action. Its throw comes out of the
    // call after the transaction committed.
    [Test]
    public async Task ACellListenOnWhosePostFunctionThrowsAtTheFirstValueLeavesNoLink()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        List<int> values = [];
        int posts = 0;

        await Assert.That(() => cellSink.ListenOn(
                post: _ =>
                {
                    posts++;

                    throw new InvalidOperationException("post function");
                },
                handler: values.Add))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("post function");

        cellSink.Send(2);
        cellSink.Send(3);

        await Assert.That(posts).IsEqualTo(1);
        await Assert.That(cellSink.Sample()).IsEqualTo(3);
        await Assert.That(values).IsEmpty();
    }

    // A Listen in an open transaction does not throw for its handler. The transaction throws later,
    // and the body keeps the listener. Thus, the listener of a transaction that commits stays.
    [Test]
    public async Task ACellListenInAnOpenTransactionKeepsItsListener()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        List<int> values = [];

        using IListener listener = Transaction.Run(() => cellSink.Listen(values.Add));

        cellSink.Send(2);

        await Assert.That(values).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
    }
}
