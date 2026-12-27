using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers ListenOnce, and the rooted one-shot listener of ListenOnceAsync,
///     for a stream that fires two times in one transaction. A sink cannot do that, because it combines its sends, thus
///     these tests send on the stream directly.
/// </summary>
public sealed class ListenOnceTests
{
    [Test]
    public async Task ListenOnceCallsTheHandlerOnlyForTheFirstOfTwoFiringsInOneTransaction()
    {
        List<int> @out = ListenThenFireTwice(static (stream, handler) => stream.ListenOnce(handler));

        await Assert.That(@out).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARootedListenOnceCallsTheHandlerOnlyForTheFirstOfTwoFiringsInOneTransaction()
    {
        List<int> @out = ListenThenFireTwice(Rooted);

        await Assert.That(@out).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ListenOnceAfterTwoFiringsInItsTransactionCallsTheHandlerOnlyForTheFirst()
    {
        List<int> @out = FireTwiceThenListen(static (stream, handler) => stream.ListenOnce(handler));

        await Assert.That(@out).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARootedListenOnceAfterTwoFiringsInItsTransactionCallsTheHandlerOnlyForTheFirst()
    {
        List<int> @out = FireTwiceThenListen(Rooted);

        await Assert.That(@out).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The first commit ends the listener. Without that, each call leaves a listener on the stream
    // for the life of the stream. Each firing after it then queues an entry for nothing.
    [Test]
    public async Task ARootedListenOnceLeavesNoListenerOnTheStreamAfterItsFiring()
    {
        Stream<int> stream = new();
        List<int> committed = [];
        IListener listener = Rooted(stream: stream, handler: committed.Add);
        int before = CountListeners(stream);

        TransactionInternal.Apply((transaction, _) =>
        {
            stream.Send(transaction: transaction, a: 1);
            return UnitInternal.Value;
        });

        await Assert.That(before).IsEqualTo(1);
        await Assert.That(CountListeners(stream)).IsEqualTo(0);
        await Assert.That(committed).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);

        listener.Dispose();
    }

    // The stream fires, and the transaction fails before the entry of the listener runs. The
    // listener stays on the stream, and the next firing ends it.
    [Test]
    public async Task ARootedListenOnceStaysAfterAFiringThatATransactionDiscards()
    {
        Stream<int> stream = new();
        List<int> committed = [];
        InvalidOperationException fromBody = new("The test fails this transaction.");
        IListener listener = Rooted(stream: stream, handler: committed.Add);

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    stream.Send(transaction: transaction, a: 1);

                    throw fromBody;
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(committed).IsEmpty();
        await Assert.That(CountListeners(stream)).IsEqualTo(1);

        TransactionInternal.Apply((transaction, _) =>
        {
            stream.Send(transaction: transaction, a: 2);
            return UnitInternal.Value;
        });

        await Assert.That(committed).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(CountListeners(stream)).IsEqualTo(0);

        listener.Dispose();
    }

    private static int CountListeners(Stream<int> stream)
    {
        int count = 0;

        foreach (Node<int>.Target _ in stream.Node.GetListenersCopy())
        {
            count++;
        }

        return count;
    }

    // The one-shot listener that ListenOnceAsync makes. A root holds it from the start.
    private static IListener Rooted(Stream<int> stream, Action<int> handler)
    {
        IRootableListener listener = stream.ListenOnceRootableImpl(handler);
        listener.Root();
        return listener;
    }

    // Each firing queues an entry for the listener, and the Dispose after the first firing does
    // not remove the second entry.
    private static List<int> ListenThenFireTwice(Func<Stream<int>, Action<int>, IListener> listenOnce)
    {
        Stream<int> stream = new();
        List<int> @out = [];
        IListener listener = listenOnce(arg1: stream, arg2: @out.Add);

        TransactionInternal.Apply((transaction, _) =>
        {
            stream.Send(transaction: transaction, a: 1);
            stream.Send(transaction: transaction, a: 2);
            return UnitInternal.Value;
        });

        listener.Dispose();
        return @out;
    }

    // Listen sends the earlier firings of the transaction to the new handler in one loop, and
    // Dispose does not stop that loop.
    private static List<int> FireTwiceThenListen(Func<Stream<int>, Action<int>, IListener> listenOnce)
    {
        Stream<int> stream = new();
        List<int> @out = [];

        IListener listener =
            TransactionInternal.Apply((transaction, _) =>
            {
                stream.Send(transaction: transaction, a: 1);
                stream.Send(transaction: transaction, a: 2);
                return listenOnce(arg1: stream, arg2: @out.Add);
            });

        listener.Dispose();
        return @out;
    }
}
