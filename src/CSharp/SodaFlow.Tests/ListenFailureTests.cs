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
