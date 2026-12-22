using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers a discard that throws when a transaction fails. The caller gets the
///     cause first and each throw of a discard after it. Each other discard runs,
///     and the static queues keep no work of the failed transaction.
/// </summary>
public sealed class DiscardThrowsTests
{
    [Test]
    public async Task AListenerFailureKeepsItsCauseWhenAnAfterLastDiscardThrows()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        IListener listener = streamSink.Listen(static _ => throw new InvalidOperationException("listener"));

        try
        {
            Exception? thrown =
                await Assert.That(() =>
                        TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                        {
                            transaction.AfterLast(commit: static () => { }, discard: ThrowDiscard);
                            streamSink.Send(1);
                            return UnitInternal.Value;
                        }))
                    .Throws<Exception>();

            await Assert.That(MessagesOf(thrown))
                .IsEquivalentTo(expected: ["listener", "discard"], ordering: CollectionOrdering.Matching);
        }
        finally
        {
            listener.Dispose();
        }
    }

    [Test]
    public async Task ABodyFailureDiscardsEachAfterLastActionWhenOneDiscardThrows()
    {
        List<string> seen = [];

        Exception? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        transaction.AfterLast(commit: static () => { }, discard: ThrowDiscard);
                        transaction.AfterLast(commit: static () => { }, discard: () => seen.Add("second discard"));
                        throw new InvalidOperationException("body");
                    }))
                .Throws<Exception>();

        await Assert.That(MessagesOf(thrown))
            .IsEquivalentTo(expected: ["body", "discard"], ordering: CollectionOrdering.Matching);

        await Assert.That(seen).IsEquivalentTo(expected: ["second discard"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task APostedActionThatFailsKeepsItsCauseWhenAnAfterLastDiscardThrows()
    {
        Exception? thrown =
            await Assert.That(static () =>
                    TransactionInternal.Apply<UnitInternal>(static (_, _) =>
                    {
                        TransactionInternal.PostImpl(static () =>
                        {
                            TransactionInternal.CurrentTransaction()
                                .AfterLast(commit: static () => { }, discard: ThrowDiscard);

                            throw new InvalidOperationException("child");
                        });

                        return UnitInternal.Value;
                    }))
                .Throws<Exception>();

        await Assert.That(MessagesOf(thrown))
            .IsEquivalentTo(expected: ["child", "discard"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AListenerFailureDiscardsEachAfterLastActionWhenOneDiscardThrows()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        IListener listener = streamSink.Listen(static _ => throw new InvalidOperationException("listener"));
        List<string> seen = [];

        try
        {
            Exception? thrown =
                await Assert.That(() =>
                        TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                        {
                            transaction.AfterLast(commit: static () => { }, discard: ThrowDiscard);

                            transaction.AfterLast(
                                commit: static () => { },
                                discard: () => seen.Add("second discard"));

                            streamSink.Send(1);
                            return UnitInternal.Value;
                        }))
                    .Throws<Exception>();

            await Assert.That(MessagesOf(thrown))
                .IsEquivalentTo(expected: ["listener", "discard"], ordering: CollectionOrdering.Matching);
        }
        finally
        {
            listener.Dispose();
        }

        await Assert.That(seen).IsEquivalentTo(expected: ["second discard"], ordering: CollectionOrdering.Matching);
    }

    // The prioritized queue is static. An entry that the failure did not remove ran in the next
    // transaction, thus work of the failed transaction reached the graph.
    [Test]
    public async Task APrioritizedEntryOfAFailedTransactionDoesNotRunInTheNextTransaction()
    {
        List<string> seen = [];

        Exception? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        transaction.Prioritized(
                            node: Node<UnitInternal>.Null,
                            action: _ => seen.Add("first action"),
                            discard: ThrowDiscard);

                        transaction.Prioritized(
                            node: Node<UnitInternal>.Null,
                            action: _ => seen.Add("second action"),
                            discard: () => seen.Add("second discard"));

                        throw new InvalidOperationException("body");
                    }))
                .Throws<Exception>();

        await Assert.That(MessagesOf(thrown))
            .IsEquivalentTo(expected: ["body", "discard"], ordering: CollectionOrdering.Matching);

        // A transaction that drains.
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        IListener listener = streamSink.Listen(static _ => { });
        streamSink.Send(1);
        listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: ["second discard"], ordering: CollectionOrdering.Matching);
    }

    // A last action that is not discarded keeps the state that tells its owner that it is in the
    // queue. A hold then does not queue its commit again, and keeps its old value.
    [Test]
    public async Task AHoldUpdatesAfterAFailureWhereALastDiscardThrows()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> cell = streamSink.Hold(0);
        StrongBox<bool> fail = new(true);

        IListener listener = streamSink.Map(static x => x)
            .Map(static x => x)
            .Listen(_ =>
            {
                if (fail.Value)
                {
                    throw new InvalidOperationException("listener");
                }
            });

        try
        {
            Exception? thrown =
                await Assert.That(() =>
                        TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                        {
                            transaction.Last(commit: static () => { }, discard: ThrowDiscard);
                            streamSink.Send(5);
                            return UnitInternal.Value;
                        }))
                    .Throws<Exception>();

            fail.Value = false;
            streamSink.Send(7);
            int afterSeven = cell.Sample();
            streamSink.Send(8);

            await Assert.That(afterSeven).IsEqualTo(7);
            await Assert.That(cell.Sample()).IsEqualTo(8);

            await Assert.That(MessagesOf(thrown))
                .IsEquivalentTo(expected: ["listener", "discard"], ordering: CollectionOrdering.Matching);
        }
        finally
        {
            listener.Dispose();
        }
    }

    // A link that throws makes the link actions after it discard. A discard that throws there
    // replaced the throw of the link, and the discards after it did not run.
    [Test]
    public async Task ALinkFailureKeepsItsCauseWhenALinkDiscardThrows()
    {
        CountingLink last = new();

        Exception? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        transaction.LastLink(new ThrowingLink());
                        transaction.LastLink(new ThrowingDiscardLink());
                        transaction.LastLink(last);
                        return UnitInternal.Value;
                    }))
                .Throws<Exception>();

        await Assert.That(MessagesOf(thrown))
            .IsEquivalentTo(expected: ["link", "discard"], ordering: CollectionOrdering.Matching);

        await Assert.That(last.Discards).IsEqualTo(1);
    }

    // The list of link actions is static. A list that the failure did not empty ran its links in the
    // next transaction that had a last action.
    [Test]
    public async Task ALinkActionOfAFailedTransactionDoesNotRunInTheNextTransaction()
    {
        CountingLink first = new();
        CountingLink last = new();

        Exception? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        transaction.LastLink(first);
                        transaction.LastLink(new ThrowingDiscardLink());
                        transaction.LastLink(last);
                        throw new InvalidOperationException("body");
                    }))
                .Throws<Exception>();

        await Assert.That(MessagesOf(thrown))
            .IsEquivalentTo(expected: ["body", "discard"], ordering: CollectionOrdering.Matching);

        TransactionInternal.Apply(static (transaction, _) =>
        {
            transaction.Last(action: static () => { });
            return UnitInternal.Value;
        });

        await Assert.That(first.Discards).IsEqualTo(1);
        await Assert.That(last.Discards).IsEqualTo(1);
        await Assert.That(first.Links + last.Links).IsEqualTo(0);
    }

    private static void ThrowDiscard() => throw new InvalidOperationException("discard");

    // The messages of the exception, in sequence. An AggregateException gives one for each inner
    // exception.
    private static List<string> MessagesOf(Exception? exception) =>
        exception is AggregateException aggregate
            ? [.. aggregate.InnerExceptions.Select(static e => e.Message)]
            : [exception?.Message ?? "none"];

    private sealed class ThrowingLink : ILinkAction
    {
        public object Link(TransactionInternal transaction) => throw new InvalidOperationException("link");

        public void Detach()
        {
        }

        public void Reattach(TransactionInternal transaction)
        {
        }

        public void Unlink(TransactionInternal transaction, object undo)
        {
        }

        public void Discard()
        {
        }
    }

    private sealed class ThrowingDiscardLink : ILinkAction
    {
        public object? Link(TransactionInternal transaction) => null;

        public void Detach()
        {
        }

        public void Reattach(TransactionInternal transaction)
        {
        }

        public void Unlink(TransactionInternal transaction, object undo)
        {
        }

        public void Discard() => throw new InvalidOperationException("discard");
    }

    private sealed class CountingLink : ILinkAction
    {
        public int Links { get; private set; }

        public int Discards { get; private set; }

        public object? Link(TransactionInternal transaction)
        {
            this.Links++;

            return null;
        }

        public void Detach()
        {
        }

        public void Reattach(TransactionInternal transaction)
        {
        }

        public void Unlink(TransactionInternal transaction, object undo)
        {
        }

        public void Discard() => this.Discards++;
    }
}
