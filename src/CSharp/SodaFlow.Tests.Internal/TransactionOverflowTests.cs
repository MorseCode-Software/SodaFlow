using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers a transaction with more entries in one queue than its list holds.
///     The entries after that number go to an overflow queue. The entries of the
///     two must run as the entries of one queue run.
/// </summary>
public sealed class TransactionOverflowTests
{
    // More than the largest list of a transaction, thus each test fills an overflow.
    private const int ManyEntries = 5000;

    [Test]
    public async Task ManyLastActionsCommitInTheSequenceOfTheirAdds()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            for (int i = 0; i < ManyEntries; i++)
            {
                int k = i;
                transaction.Last(() => order.Add(k));
            }

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ManyEntries),
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ALastActionThatAddsALastActionWhileTheOverflowHasEntriesKeepsTheSequence()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            // Each even entry adds an entry, which comes after each entry that is in the queues.
            for (int i = 0; i < ManyEntries; i++)
            {
                int k = i;

                transaction.Last(() =>
                {
                    order.Add(k);

                    if (k % 2 == 0)
                    {
                        transaction.Last(() => order.Add(ManyEntries + k));
                    }
                });
            }

            return UnitInternal.Value;
        });

        IEnumerable<int> expected = Enumerable.Range(start: 0, count: ManyEntries)
            .Concat(
                Enumerable.Range(start: 0, count: ManyEntries)
                    .Where(static k => k % 2 == 0)
                    .Select(static k => ManyEntries + k));

        await Assert.That(order).IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    // The commits of two last actions throw: the first entry, and an entry in the overflow. The
    // transaction committed, thus each last action commits in the sequence of the adds. The caller
    // gets the two exceptions in the sequence of the last actions. The outcome is Failed, because a
    // throw can leave a cell without its new value.
    [Test]
    public async Task LastActionsThatThrowInTheQueueAndInTheOverflowDoNotStopTheOthers()
    {
        const int throwInOverflow = ManyEntries - 2;
        TransactionOutcome? outcome = null;
        List<int> order = [];

        AggregateException? thrown =
            await Assert.That(() =>
                    TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                    {
                        outcome = transaction.Outcome;

                        for (int i = 0; i < ManyEntries; i++)
                        {
                            int k = i;

                            transaction.Last(() =>
                            {
                                order.Add(k);

                                if (k is 0 or throwInOverflow)
                                {
                                    throw new InvalidOperationException($"last {k}");
                                }
                            });
                        }

                        return UnitInternal.Value;
                    }))
                .ThrowsExactly<AggregateException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - ThrowsExactly failed the test if nothing threw.
        await Assert.That(thrown!.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(thrown.InnerExceptions[0].Message).IsEqualTo("last 0");
        await Assert.That(thrown.InnerExceptions[1].Message).IsEqualTo($"last {throwInOverflow}");
        await Assert.That(outcome?.Failed).IsTrue();

        await Assert.That(order)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ManyEntries),
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ManyAfterLastActionsCommitInTheSequenceOfTheirAddsAfterEachLastAction()
    {
        List<string> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            for (int i = 0; i < ManyEntries; i++)
            {
                int k = i;
                transaction.AfterLast(commit: () => order.Add($"after {k}"), discard: static () => { });
            }

            transaction.Last(() => order.Add("last"));

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ManyEntries)
                    .Select(static k => $"after {k}")
                    .Prepend("last"),
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAfterLastActionThatALastActionQueuesAfterAnOverflowCommits()
    {
        List<string> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            // The after-last queue overflows. Its last entry queues a last action, and that action
            // queues an after-last action. The loop of the commit tests only the count of the queue.
            // Thus, the overflow of the queue must end, or that entry does not commit.
            for (int i = 0; i < ManyEntries; i++)
            {
                int k = i;

                transaction.AfterLast(
                    commit: () =>
                    {
                        order.Add($"after {k}");

                        if (k == ManyEntries - 1)
                        {
                            transaction.Last(() =>
                            {
                                order.Add("last");

                                transaction.AfterLast(
                                    commit: () => order.Add("after again"),
                                    discard: static () =>
                                    {
                                    });
                            });
                        }
                    },
                    discard: static () => { });
            }

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ManyEntries)
                    .Select(static k => $"after {k}")
                    .Append("last")
                    .Append("after again"),
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AFailedTransactionDiscardsEachOfManyLastActionsInTheSequenceOfTheirAdds()
    {
        List<int> discarded = [];

        await Assert.That(() =>
                TransactionInternal.Apply<UnitInternal>((transaction, _) =>
                {
                    for (int i = 0; i < ManyEntries; i++)
                    {
                        int k = i;
                        transaction.Last(commit: static () => { }, discard: () => discarded.Add(k));
                    }

                    throw new InvalidOperationException("abort");
                }))
            .Throws<InvalidOperationException>();

        await Assert.That(discarded)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ManyEntries),
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ManySamplesRunInTheSequenceOfTheirAdds()
    {
        List<int> order = [];

        TransactionInternal.Apply((transaction, _) =>
        {
            for (int i = 0; i < ManyEntries; i++)
            {
                int k = i;
                transaction.Sample(() => order.Add(k));
            }

            return UnitInternal.Value;
        });

        await Assert.That(order)
            .IsEquivalentTo(
                expected: Enumerable.Range(start: 0, count: ManyEntries),
                ordering: CollectionOrdering.Matching);
    }

    // The samples fill the sample list and its overflow. The body fails before the sample phase,
    // thus the discard reads each sample from the two.
    [Test]
    public async Task EachOfManyLazySamplesThatAFailedBodyTookKeepsTheValueAtTheBuild()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        List<Cell<int>> cells = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    for (int i = 0; i < ManyEntries; i++)
                    {
                        cells.Add(Cell.ConstantLazy(sourceCellSink.SampleLazy()));
                    }

                    throw new FormatException("body");
                }))
            .ThrowsExactly<FormatException>();

        sourceCellSink.Send(10);

        await Assert.That(cells.Count(static c => c.Sample() == 1)).IsEqualTo(ManyEntries);
    }

    // The first sample action throws, thus no sample after it runs. The samples fill the list that
    // the sample phase runs and its overflow.
    [Test]
    public async Task EachOfManyLazySamplesAfterAThrowInTheSamplePhaseKeepsTheValueAtTheBuild()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        List<Cell<int>> cells = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    _ = Cell.ConstantLazy(
                        LazySample.Defer<int>(static () => throw new FormatException("sample phase")));

                    for (int i = 0; i < ManyEntries; i++)
                    {
                        cells.Add(Cell.ConstantLazy(sourceCellSink.SampleLazy()));
                    }
                }))
            .ThrowsExactly<FormatException>();

        sourceCellSink.Send(10);

        await Assert.That(cells.Count(static c => c.Sample() == 1)).IsEqualTo(ManyEntries);
    }

    [Test]
    public async Task EachOfManyListenersThatOneTransactionMadeFires()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int fired = 0;

        List<IListener> listeners = Transaction.Run(() =>
            Enumerable.Range(start: 0, count: ManyEntries)
                .Select(i => streamSink.Map(x => x + i).Listen(_ => fired++))
                .ToList());

        streamSink.Send(1);

        await Assert.That(fired).IsEqualTo(ManyEntries);

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }
    }

    [Test]
    public async Task EachOfManyListenersThatAFailedTransactionMadeFires()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int fired = 0;
        List<IListener> listeners = [];

        await Assert.That(() =>
                Transaction.Run<int>(() =>
                {
                    for (int i = 0; i < ManyEntries; i++)
                    {
                        int k = i;
                        listeners.Add(streamSink.Map(x => x + k).Listen(_ => fired++));
                    }

                    throw new InvalidOperationException("abort");
                }))
            .Throws<InvalidOperationException>();

        streamSink.Send(1);

        await Assert.That(fired).IsEqualTo(ManyEntries);

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }
    }
}
