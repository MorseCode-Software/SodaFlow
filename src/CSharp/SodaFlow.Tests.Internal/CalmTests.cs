using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers the state protocol behind Calm rather than its filtering, which
///     StreamTests exercises. These use the internal Calm(LazySample, areEqual)
///     overload, which gives an instrument on the initial value. From the public
///     API it always comes from SampleLazy, and no code can see the moment that
///     forces it.
///     Calm has no denotational coverage, so this is the only specification-level
///     cover the protocol has.
/// </summary>
public sealed class CalmTests
{
    private static Stream<int> Calm(Stream<int> sourceStream, LazySample<MaybeInternal<int>> init) =>
        sourceStream.Calm(init: init, areEqual: static (x, y) => x == y);

    // The sample phase forces the initial value when nothing fires, and this matches the
    // behavior that Calm replaced. Nothing observable is dependent on the value here, only on the
    // question for it.
    [Test]
    public async Task InitialValueIsForcedEvenWhenNothingFires()
    {
        int forceOperations = 0;
        StreamSink<int> streamSink = Stream.CreateSink<int>();

        IListener listener =
            TransactionInternal.Apply((_, _) =>
            {
                LazySample<MaybeInternal<int>> init =
                    new(_ =>
                    {
                        forceOperations++;
                        return MaybeInternal<int>.None;
                    });

                return Calm(sourceStream: streamSink, init: init)
                    .Listen(static _ =>
                    {
                    });
            });

        await Assert.That(forceOperations)
            .IsEqualTo(1)
            .Because("the initial value should be forced once, in the sample phase");

        listener.Dispose();
    }

    // Forced one time, and not one time for each firing. A bare `committed = init.Value` with no
    // guard forces only one time, because Lazy caches, but it also resets the remembered
    // value at each firing. Thus, the test asserts the count and the output together.
    [Test]
    public async Task InitialValueIsForcedOnceAcrossManyFirings()
    {
        int forceOperations = 0;
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        IListener listener =
            TransactionInternal.Apply((_, _) =>
            {
                LazySample<MaybeInternal<int>> init =
                    new(_ =>
                    {
                        forceOperations++;
                        return MaybeInternal<int>.None;
                    });

                return Calm(sourceStream: streamSink, init: init).Listen(@out.Add);
            });

        streamSink.Send(1);
        streamSink.Send(1);
        streamSink.Send(2);
        streamSink.Send(2);
        streamSink.Send(1);

        listener.Dispose();

        await Assert.That(forceOperations).IsEqualTo(1).Because("the initial value should be forced exactly once");

        await Assert.That(@out)
            .IsEquivalentTo(expected: [1, 2, 1], ordering: CollectionOrdering.Matching)
            .Because(
                "re-reading the initial value per firing would reset the remembered value and let "
                + "duplicates through");
    }

    // A non-None initial value seeds the compare, thus the cell suppresses a first firing equal to it.
    // This is the condition a sentinel cannot express: None is a legitimate initial value, so
    // "uninitialized" needs its own flag.
    [Test]
    public async Task NonEmptyInitialValueSuppressesAMatchingFirstFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        IListener listener =
            TransactionInternal.Apply((_, _) =>
                Calm(
                        sourceStream: streamSink,
                        init: new LazySample<MaybeInternal<int>>(static _ => MaybeInternal.Some(7)))
                    .Listen(@out.Add));

        streamSink.Send(7);
        streamSink.Send(8);
        streamSink.Send(8);
        streamSink.Send(7);

        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [8, 7], ordering: CollectionOrdering.Matching)
            .Because("the first 7 matches the initial value");
    }

    // A suppressed firing must keep the remembered value, and must not clear it. The
    // behavior-backed version got that when it put its state back at each firing.
    [Test]
    public async Task SuppressedFiringKeepsTheRememberedValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        IListener listener =
            TransactionInternal.Apply((_, _) =>
                Calm(
                        sourceStream: streamSink,
                        init: new LazySample<MaybeInternal<int>>(static _ => MaybeInternal<int>.None))
                    .Listen(@out.Add));

        streamSink.Send(1);
        streamSink.Send(1);
        streamSink.Send(1);
        streamSink.Send(1);
        streamSink.Send(2);

        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching)
            .Because("a run of suppressed firings must not clear what was remembered");
    }

    // A transaction that fails must not keep the remembered value updated. Calm defers the
    // commit to transaction.Last, and the failing path drops that queue. Thus, a firing in a transaction
    // that throws leaves no record. A commit at that point records it, and then incorrectly suppresses
    // the same value at the next firing.
    //
    // The throw has to occur downstream of Calm, and not before the send operation, because sends
    // go in the queue. An exception before the drain aborts the transaction, and the handler of
    // Calm never runs. That cannot tell the two designs apart.
    [Test]
    public async Task AFailedTransactionDoesNotCommitTheRememberedValue()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];

        Stream<int> calmedStream =
            TransactionInternal.Apply((_, _) =>
                Calm(
                    sourceStream: streamSink,
                    init: new LazySample<MaybeInternal<int>>(static _ => MaybeInternal<int>.None)));

        IListener goodListener = calmedStream.Listen(@out.Add);
        IListener boomListener = calmedStream.Listen(static _ => throw new InvalidOperationException("abort"));

        await Assert.That(() => streamSink.Send(1)).ThrowsExactly<InvalidOperationException>();

        boomListener.Dispose();

        // 1 again. The transaction that aborted must not commit it.
        streamSink.Send(1);

        goodListener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [1, 1], ordering: CollectionOrdering.Matching)
            .Because("the firing from the failed transaction must not suppress the retry");
    }

    // The transaction commits the remembered value at its end. Thus, simultaneous sources in
    // one firing compare against what the previous transaction left, and not against
    // anything from this one.
    [Test]
    public async Task ComparisonUsesTheValueCommittedByThePreviousTransaction()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<int> mergedStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);
        List<int> @out = [];

        IListener listener =
            TransactionInternal.Apply((_, _) =>
                Calm(
                        sourceStream: mergedStream,
                        init: new LazySample<MaybeInternal<int>>(static _ => MaybeInternal<int>.None))
                    .Listen(@out.Add));

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(1);
        });

        firstStreamSink.Send(2);
        firstStreamSink.Send(3);

        Transaction.RunVoid(() =>
        {
            firstStreamSink.Send(1);
            secondStreamSink.Send(2);
        });

        firstStreamSink.Send(3);

        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [2, 3], ordering: CollectionOrdering.Matching);
    }
}
