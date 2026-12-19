using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers the state that a transaction keeps until it closes. A transaction
///     that fails must discard that state, and the graph must then work as if the
///     transaction did not occur.
/// </summary>
public sealed class FailedTransactionTests
{
    [Test]
    public async Task AStreamDoesNotSendTheFiringsOfAFailedTransactionToALaterListener()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Fail(streamSink: streamSink, value: 1);

        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);
        streamSink.Send(2);
        listener.Dispose();

        List<int> later = [];
        IListener secondListener = streamSink.Listen(later.Add);
        secondListener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(later).IsEmpty();
    }

    [Test]
    public async Task ACellUpdatesAfterAFailedTransaction()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        Fail(stream: cellSink.Updates(), send: () => cellSink.Send(1));

        int afterFailure = cellSink.Sample();
        cellSink.Send(2);
        int afterSecond = cellSink.Sample();
        cellSink.Send(3);

        await Assert.That(afterFailure).IsEqualTo(0);
        await Assert.That(afterSecond).IsEqualTo(2);
        await Assert.That(cellSink.Sample()).IsEqualTo(3);
    }

    [Test]
    public async Task AccumContinuesFromTheLastCommittedStateAfterAFailedTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> sumCell = streamSink.Accum(initialState: 0, f: static (a, total) => a + total);
        Fail(stream: sumCell.Updates(), send: () => streamSink.Send(1));

        streamSink.Send(10);
        streamSink.Send(100);

        await Assert.That(sumCell.Sample()).IsEqualTo(110);
    }

    [Test]
    public async Task ASinkAcceptsASendAfterATransactionThatSentToItTwice()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    streamSink.Send(1);
                    streamSink.Send(2);
                }))
            .ThrowsExactly<InvalidOperationException>();

        streamSink.Send(3);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // Once fires, and then a listener with a higher rank fails the transaction. Once must stay
    // ready, because the transaction did not occur. Thus, the next firing goes through Once. A
    // listener runs when its stream fires. Thus, the listener also gets the value of the failed
    // transaction. The hold keeps only the value of the transaction that commits.
    [Test]
    public async Task OnceFiresInTheTransactionAfterATransactionThatFailedAfterItFired()
    {
        StreamSink<int> clicksStreamSink = Stream.CreateSink<int>();
        Cell<int> firstClickCell = clicksStreamSink.Once().Hold(0);
        List<int> seen = [];
        IListener listener = clicksStreamSink.Once().Listen(seen.Add);

        Fail(
            stream: clicksStreamSink.Map(static x => x).Map(static x => x).Map(static x => x).Map(static x => x),
            send: () => clicksStreamSink.Send(1));

        clicksStreamSink.Send(2);
        clicksStreamSink.Send(3);
        listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: [1, 2], ordering: CollectionOrdering.Matching);
        await Assert.That(firstClickCell.Sample()).IsEqualTo(2);
    }

    // The merge combines a value only when a throw stops the transaction after the merge and before
    // its output. The rank of the throw sets that, thus this test tries each depth of a chain. A
    // merge that kept the value from the failed transaction fires nothing at that depth.
    [Test]
    public async Task AMergeFiresAfterATransactionThatFailedWhileItCombined()
    {
        for (int depth = 0; depth < 6; depth++)
        {
            StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
            StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
            Stream<int> mergedStream = firstStreamSink.Merge(stream2: secondStreamSink, f: static (x, y) => x + y);

            Stream<int> chainStream = firstStreamSink;

            for (int i = 0; i < depth; i++)
            {
                chainStream = chainStream.Map(static x => x);
            }

            // A listener runs after each ranked node, thus the throw comes from a map, which has a rank.
            Fail(
                stream: chainStream.Map<int, int>(static _ => throw new InvalidOperationException("abort")),
                send: () => firstStreamSink.Send(1));

            List<int> @out = [];
            IListener listener = mergedStream.Listen(@out.Add);
            secondStreamSink.Send(5);
            secondStreamSink.Send(6);
            listener.Dispose();

            await Assert.That(@out)
                .IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching)
                .Because($"the throw is at depth {depth}");
        }
    }

    // A merge of three or more streams keeps a slot for each input, and a different type does that
    // work from the merge of two. A failed transaction must clear the slots. A merge that kept the
    // value of firstStreamSink from the failed transaction gives 6 and not 5.
    [Test]
    public async Task AMergeOfThreeStreamsFiresAfterATransactionThatFailedWhileItCombined()
    {
        for (int depth = 0; depth < 6; depth++)
        {
            StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
            StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
            StreamSink<int> thirdStreamSink = Stream.CreateSink<int>();
            Stream<int>[] inputs = [firstStreamSink, secondStreamSink, thirdStreamSink];
            Stream<int> mergedStream = inputs.Merge(f: static (x, y) => x + y);

            Stream<int> chainStream = firstStreamSink;

            for (int i = 0; i < depth; i++)
            {
                chainStream = chainStream.Map(static x => x);
            }

            Fail(
                stream: chainStream.Map<int, int>(static _ => throw new InvalidOperationException("abort")),
                send: () => firstStreamSink.Send(1));

            List<int> @out = [];
            IListener listener = mergedStream.Listen(@out.Add);
            secondStreamSink.Send(5);
            thirdStreamSink.Send(6);
            listener.Dispose();

            await Assert.That(@out)
                .IsEquivalentTo(expected: [5, 6], ordering: CollectionOrdering.Matching)
                .Because($"the throw is at depth {depth}");
        }
    }

    // The function of a merge of three streams throws at the first pair. The fold then stops, and
    // the slots after that pair keep their values. A merge that kept the value of thirdStreamSink
    // from the failed transaction gives "a+y" and not "a".
    [Test]
    public async Task AMergeOfThreeStreamsWhoseFunctionThrowsFiresOnlyTheValuesOfTheNextTransaction()
    {
        StreamSink<string> firstStreamSink = Stream.CreateSink<string>();
        StreamSink<string> secondStreamSink = Stream.CreateSink<string>();
        StreamSink<string> thirdStreamSink = Stream.CreateSink<string>();
        Stream<string>[] inputStreams = [firstStreamSink, secondStreamSink, thirdStreamSink];

        Stream<string> mergedStream =
            inputStreams.Merge(f: static (x, y) => x == "boom" ? throw new FormatException("boom") : x + "+" + y);

        List<string> @out = [];
        IListener listener = mergedStream.Listen(@out.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    firstStreamSink.Send("boom");
                    secondStreamSink.Send("x");
                    thirdStreamSink.Send("y");
                }))
            .ThrowsExactly<FormatException>();

        firstStreamSink.Send("a");
        secondStreamSink.Send("b");
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: ["a", "b"], ordering: CollectionOrdering.Matching);
    }

    // The throw comes after the lift. The update of b comes first. Thus, a lift that kept the value
    // of a from the transaction that failed gives 22 and not 21.
    [Test]
    public async Task ALiftUsesTheCommittedValuesAfterAFailureDownstreamOfIt()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        Cell<int> sumCell = firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + y);
        Fail(stream: sumCell.Updates(), send: () => firstCellSink.Send(2));

        int afterFailure = sumCell.Sample();
        List<int> @out = [];
        IListener listener = sumCell.Updates().Listen(@out.Add);
        secondCellSink.Send(20);
        firstCellSink.Send(3);
        listener.Dispose();

        await Assert.That(afterFailure).IsEqualTo(11);
        await Assert.That(@out).IsEquivalentTo(expected: [21, 23], ordering: CollectionOrdering.Matching);
        await Assert.That(sumCell.Sample()).IsEqualTo(23);
    }

    // The throw is in a map of the updates of a, made after the lift. The node of the map and the
    // output node of the lift have the same rank. The queue runs the entries of one rank in the
    // sequence of their links. Thus, the lift captures the value of a, and then the map throws,
    // before the lift puts its inputs together. A lift that kept the captured value gives 120 and
    // not 21 at the next update of b. A lift whose gate stayed closed gives nothing.
    [Test]
    public async Task ALiftUsesTheCommittedValuesAfterAFailureBetweenItsCaptureAndItsOutput()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        Cell<int> sumCell = firstCellSink.Lift(cell2: secondCellSink, f: static (x, y) => x + y);

        Fail(
            stream: firstCellSink.Updates().Map<int, int>(static _ => throw new InvalidOperationException("abort")),
            send: () => firstCellSink.Send(100));

        List<int> @out = [];
        IListener listener = sumCell.Updates().Listen(@out.Add);
        secondCellSink.Send(20);
        listener.Dispose();

        await Assert.That(sumCell.Sample()).IsEqualTo(21);
        await Assert.That(@out).IsEquivalentTo(expected: [21], ordering: CollectionOrdering.Matching);
    }

    // The same for the lift of a list, which keeps a slot for each input in an array.
    [Test]
    public async Task AListLiftUsesTheCommittedValuesAfterAFailureBetweenItsCaptureAndItsOutput()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<int> thirdCellSink = Cell.CreateSink(100);

        Cell<IReadOnlyList<int>> valuesCell =
            new List<Cell<int>> { firstCellSink, secondCellSink, thirdCellSink }.Lift();

        Fail(
            stream: firstCellSink.Updates().Map<int, int>(static _ => throw new InvalidOperationException("abort")),
            send: () => firstCellSink.Send(1000));

        List<IReadOnlyList<int>> @out = [];
        IListener listener = valuesCell.Updates().Listen(@out.Add);
        secondCellSink.Send(20);
        listener.Dispose();

        await Assert.That(valuesCell.Sample())
            .IsEquivalentTo(expected: [1, 20, 100], ordering: CollectionOrdering.Matching);

        await Assert.That(@out).Count().IsEqualTo(1);
        await Assert.That(@out[0]).IsEquivalentTo(expected: [1, 20, 100], ordering: CollectionOrdering.Matching);
    }

    // The throw comes after the output of the apply. The apply has seen the new function, and the
    // transaction then discards it from the cell. An apply that kept the function gives 20 and not
    // 3 at the next update of the value.
    [Test]
    public async Task AnApplyUsesTheCommittedFunctionAfterAFailureDownstreamOfIt()
    {
        CellSink<Func<int, int>> functionCellSink = Cell.CreateSink<Func<int, int>>(static x => x + 1);
        CellSink<int> argumentCellSink = Cell.CreateSink(1);
        Cell<int> appliedCell = argumentCellSink.Apply(functionCellSink);
        Fail(stream: appliedCell.Updates(), send: () => functionCellSink.Send(static x => x * 10));

        List<int> @out = [];
        IListener listener = appliedCell.Updates().Listen(@out.Add);
        argumentCellSink.Send(2);
        listener.Dispose();

        await Assert.That(appliedCell.Sample()).IsEqualTo(3);
        await Assert.That(@out).IsEquivalentTo(expected: [3], ordering: CollectionOrdering.Matching);
    }

    // The same as the lift, for the cell of a SnapshotLatest.
    [Test]
    public async Task ASnapshotLatestUsesTheCommittedValueAfterAFailureBetweenItsCaptureAndItsOutput()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(10);
        Stream<string> latestStream = streamSink.SnapshotLatest(cell: cellSink, f: static (a, v) => $"{a},{v}");

        Fail(
            stream: cellSink.Updates().Map<int, int>(static _ => throw new InvalidOperationException("abort")),
            send: () => cellSink.Send(100));

        List<string> @out = [];
        IListener listener = latestStream.Listen(@out.Add);
        streamSink.Send(1);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: ["1,10"], ordering: CollectionOrdering.Matching);
    }

    // The stream of a SnapshotLatest keeps its firings until the output runs. A failure between
    // the two left a firing in that list, and the next update of the cell alone then sent it. The
    // map that throws stays linked to s, thus this test does not send to s again.
    [Test]
    public async Task ASnapshotLatestDoesNotSendTheFiringOfAFailedTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(10);
        Stream<string> latestStream = streamSink.SnapshotLatest(cell: cellSink, f: static (a, v) => $"{a},{v}");

        Fail(
            stream: streamSink.Map<int, int>(static _ => throw new InvalidOperationException("abort")),
            send: () => streamSink.Send(7));

        List<string> @out = [];
        IListener listener = latestStream.Listen(@out.Add);
        cellSink.Send(20);
        listener.Dispose();

        await Assert.That(@out).IsEmpty();
    }

    // An exception from f fails the transaction in the output step. The gate has left the queue,
    // thus the transaction does not discard it. The output clears its firings before it calls f.
    // Thus, the next update of the cell alone does not send the firing again.
    [Test]
    public async Task ASnapshotLatestDoesNotSendAFiringAgainAfterAnExceptionFromItsFunction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(10);

        Stream<string> latestStream =
            streamSink.SnapshotLatest(
                cell: cellSink,
                f: static (a, v) => a == 7 ? throw new InvalidOperationException("abort") : $"{a},{v}");

        List<string> @out = [];
        IListener listener = latestStream.Listen(@out.Add);

        await Assert.That(() => streamSink.Send(7)).ThrowsExactly<InvalidOperationException>().WithMessage("abort");

        cellSink.Send(20);
        streamSink.Send(1);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: ["1,20"], ordering: CollectionOrdering.Matching);
    }

    // The same as the lift, for a merge of two streams of different types. A merge that kept the
    // captured firing gives (7, 5) and not (none, 5).
    [Test]
    public async Task AMergeOfTwoTypesDoesNotKeepTheFiringOfAFailedTransaction()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        Stream<(Maybe<int>, Maybe<int>)> mergedStream = firstStreamSink.Merge(secondStreamSink);

        Fail(
            stream: firstStreamSink.Map<int, int>(static _ => throw new InvalidOperationException("abort")),
            send: () => firstStreamSink.Send(7));

        List<(Maybe<int>, Maybe<int>)> @out = [];
        IListener listener = mergedStream.Listen(@out.Add);
        secondStreamSink.Send(5);
        listener.Dispose();

        await Assert.That(@out)
            .IsEquivalentTo(expected: [(Maybe<int>.None, Maybe.Some(5))], ordering: CollectionOrdering.Matching);
    }

    // The switch ran in the handler, and the throw came after it, in a listener. The transaction
    // discards the update of the selector, thus the switch must go with it. A switch that stayed
    // followed secondCellSink and gave 20 at the next update of secondCellSink, and ignored the
    // update of firstCellSink.
    [Test]
    public async Task ASwitchCDoesNotKeepASwitchFromAFailedTransaction()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Cell<int>> selectorCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> switchedCell = selectorCellSink.SwitchC();
        Fail(stream: switchedCell.Updates(), send: () => selectorCellSink.Send(secondCellSink));

        await Assert.That(ReferenceEquals(objA: selectorCellSink.Sample(), objB: firstCellSink)).IsTrue();
        await Assert.That(switchedCell.Sample()).IsEqualTo(1);

        List<int> @out = [];
        IListener listener = switchedCell.Updates().Listen(@out.Add);
        secondCellSink.Send(20);
        firstCellSink.Send(2);
        listener.Dispose();

        await Assert.That(switchedCell.Sample()).IsEqualTo(2);
        await Assert.That(@out).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    // The previous inner cell keeps its listener until the commit. Thus, an update of that cell
    // in the switch transaction must not get to the output after the value of the new cell. Its
    // chain has the lower rank, and the drain runs it first. The chain of maps puts the previous
    // cell above the selector in rank. That is the sequence that shows a stale value if the rank
    // order does not hold.
    [Test]
    public async Task AnUpdateOfTheOldCellInTheSwitchTransactionDoesNotReachTheOutputLast()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);

        Cell<int> firstCell =
            sourceCellSink.Map(static v => v).Map(static v => v).Map(static v => v).Map(static v => v);

        CellSink<int> secondCellSink = Cell.CreateSink(10);
        CellSink<Cell<int>> selectorCellSink = Cell.CreateSink(firstCell);
        Cell<int> switchedCell = selectorCellSink.SwitchC();

        List<int> @out = [];
        IListener listener = switchedCell.Updates().Listen(@out.Add);

        Transaction.RunVoid(() =>
        {
            selectorCellSink.Send(secondCellSink);
            sourceCellSink.Send(5);
        });

        listener.Dispose();

        await Assert.That(switchedCell.Sample()).IsEqualTo(10);
        await Assert.That(@out).IsEquivalentTo(expected: [10], ordering: CollectionOrdering.Matching);
    }

    private static void Fail(StreamSink<int> streamSink, int value) =>
        Fail(stream: streamSink, send: () => streamSink.Send(value));

    // Sends with a listener that throws, and removes the listener after the failure.
    private static void Fail<T>(Stream<T> stream, Action send)
    {
        IListener boomListener = stream.Listen(static _ => throw new InvalidOperationException("abort"));

        try
        {
            send();
        }
        catch (InvalidOperationException)
        {
        }

        boomListener.Dispose();
    }

    // A throw from the body of a transaction fails it, as a throw from a listener does. The
    // sends before the throw do not reach the graph, and the next transaction works.
    [Test]
    public async Task AThrowFromTheBodyDiscardsTheSendsBeforeIt()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = streamSink.Hold(0);
        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    streamSink.Send(1);
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        await Assert.That(@out).IsEmpty();
        await Assert.That(heldCell.Sample()).IsEqualTo(0);

        streamSink.Send(2);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
        await Assert.That(heldCell.Sample()).IsEqualTo(2);
    }

    // A nested Run that throws reaches the body of the root transaction, and the root fails.
    [Test]
    public async Task AThrowFromANestedRunDiscardsTheSendsOfTheRoot()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> @out = [];
        IListener listener = streamSink.Listen(@out.Add);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    streamSink.Send(1);
                    Transaction.RunVoid(static () => throw new InvalidOperationException("nested"));
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("nested");

        listener.Dispose();

        await Assert.That(@out).IsEmpty();
    }

    // A post with a release, queued before the throw, gets its release with the cause, and the
    // posted action does not run.
    [Test]
    public async Task AThrowFromTheBodyReleasesThePostsBeforeIt()
    {
        bool ran = false;
        Exception? cause = null;
        InvalidOperationException thrown = new("body");

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(action: () => ran = true, onFailure: e => cause = e);
                    throw thrown;
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        await Assert.That(ran).IsFalse();
        await Assert.That(cause).IsSameReferenceAs(thrown);
    }

    // A failed transaction discards its sends, but not the graph that it built. A stream that the
    // body of a failed transaction made must fire in a later transaction, as it does when a
    // listener fails the transaction.
    [Test]
    public async Task AStreamThatABodyThatThrowsMadeFiresInALaterTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(streamSink.Map(static x => x + 100));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        streamSink.Send(5);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [105], ordering: CollectionOrdering.Matching);
    }

    // A cell makes its updates stream at the first request and keeps it. Thus, a first request in
    // a body that throws must not leave that cell with a stream that never fires.
    [Test]
    public async Task UpdatesThatABodyThatThrowsAskedForFirstFireInALaterTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Cell<int> heldCell = streamSink.Hold(0);
        Cell<int> mappedCell = heldCell.Map(static x => x + 100);

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    _ = heldCell.Updates();
                    _ = mappedCell.Updates();
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> heldOut = [];
        List<int> mappedOut = [];
        IListener firstListener = heldCell.Updates().Listen(heldOut.Add);
        IListener secondListener = mappedCell.Updates().Listen(mappedOut.Add);
        streamSink.Send(5);
        firstListener.Dispose();
        secondListener.Dispose();

        await Assert.That(heldOut).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
        await Assert.That(mappedOut).IsEquivalentTo(expected: [105], ordering: CollectionOrdering.Matching);
    }

    // A posted action runs in a transaction of its own, and a throw from it fails that
    // transaction. The graph that it built must work as the graph of a failed body does.
    [Test]
    public async Task AStreamThatAPostedActionThatThrowsMadeFiresInALaterTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        made.Add(streamSink.Map(static x => x + 100));
                        throw new InvalidOperationException("posted");
                    })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        streamSink.Send(5);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [105], ordering: CollectionOrdering.Matching);
    }

    // A switch selects its first inner value in the drain, after the body. A body that throws
    // stops the drain, but the switch that it built stays in the graph. Thus, the switch must
    // select its first stream after the failure, and the stream must then reach the output.
    [Test]
    public async Task ASwitchSThatABodyThatThrowsMadeSendsTheFiringsOfItsFirstStream()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        streamSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    // The same for a switch with a listener that a later transaction adds.
    [Test]
    public async Task ASwitchSThatABodyThatThrowsMadeFiresInALaterTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Cell.Constant(streamSink.Map(static x => x + 100)).SwitchS());
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        streamSink.Send(5);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [105], ordering: CollectionOrdering.Matching);
    }

    // A posted action runs in a transaction of its own, which fails in the same manner.
    [Test]
    public async Task ASwitchSThatAPostedActionThatThrowsMadeFiresInALaterTransaction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        made.Add(Cell.Constant(streamSink.Map(static x => x + 100)).SwitchS());
                        throw new InvalidOperationException("posted");
                    })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        streamSink.Send(5);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [105], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchCThatABodyThatThrowsMadeFollowsItsFirstCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Map(static x => x));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> @out = [];
        IListener listener = made[0].Updates().Listen(@out.Add);
        cellSink.Send(5);
        listener.Dispose();

        await Assert.That(made[0].Sample()).IsEqualTo(5);
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchBThatABodyThatThrowsMadeFollowsItsFirstBehavior()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        List<Behavior<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Cell.Constant(behaviorSink.Map(static x => x)).SwitchB().Map(static x => x));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> @out = [];
        IListener listener = Operational.Updates(made[0]).Listen(@out.Add);
        behaviorSink.Send(5);
        listener.Dispose();

        await Assert.That(made[0].Sample()).IsEqualTo(5);
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // A loop that the body did not define has no value. The switch then cannot select, and the
    // caller gets the exception of the body and no other.
    [Test]
    public async Task ASwitchSOnALoopThatABodyThatThrowsDidNotDefineGivesTheExceptionOfTheBody() =>
        await Assert.That(static () =>
                Transaction.RunVoid(static () =>
                    Cell.Loop<Stream<int>>()
                        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - The body throws before the loop has a value.
                        .WithoutCaptures(static loop =>
                        {
                            _ = loop.SwitchS();
                            throw new InvalidOperationException("body");
                        })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

    [Test]
    public async Task ASwitchCOnALoopThatABodyThatThrowsDidNotDefineGivesTheExceptionOfTheBody() =>
        await Assert.That(static () =>
                Transaction.RunVoid(static () =>
                    Cell.Loop<Cell<int>>()
                        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - The body throws before the loop has a value.
                        .WithoutCaptures(static loop =>
                        {
                            _ = loop.SwitchC();
                            throw new InvalidOperationException("body");
                        })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

    // A failure in the last phase, after the commit of the switch and before the commit of its first
    // selection. The cyclic selection of a different switch throws there, because its last action
    // comes first.
    [Test]
    public async Task ASwitchCWhoseFirstSelectionAFailureInTheLastPhaseDiscardedFollowsItsFirstCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink(Stream.Never<int>());
        Stream<int> switchedStream = selectCellSink.SwitchS();
        using IListener listener = switchedStream.Listen(static _ => { });
        List<Cell<int>> made = [];

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(
                        Cell.Constant(cellSink.Map(static x => x))
                            .Map(static cell => cell)
                            .Map(static cell => cell)
                            .SwitchC()
                            .Updates()
                            .Hold(-1));

                    selectCellSink.Send(switchedStream.Map(static x => x + 1));
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        cellSink.Send(6);

        await Assert.That(made[0].Sample()).IsEqualTo(6);
    }

    [Test]
    public async Task ASwitchBWhoseFirstSelectionAFailureInTheLastPhaseDiscardedFollowsItsFirstBehavior()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink(Stream.Never<int>());
        Stream<int> switchedStream = selectCellSink.SwitchS();
        using IListener listener = switchedStream.Listen(static _ => { });
        List<Cell<int>> made = [];

#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(
                        Operational.Updates(
                                Cell.Constant(behaviorSink.Map(static x => x))
                                    .Map(static behavior => behavior)
                                    .Map(static behavior => behavior)
                                    .SwitchB())
                            .Hold(-1));

                    selectCellSink.Send(switchedStream.Map(static x => x + 1));
                }))
            .Throws<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

        behaviorSink.Send(7);

        await Assert.That(made[0].Sample()).IsEqualTo(7);
    }

    // The body adds a listener to the output of the switch, then removes it. The switch selects after
    // the failure. The first send after that finds no listener, and it unlinks the output and the
    // inner stream. The switch then selects again at its next link.
    [Test]
    public async Task ASwitchSWithNoListenerAfterAFailureStopsItsInnerStreamAndSelectsAtItsNextLink()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int calls = 0;
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Stream<int> switchedStream =
                        Cell.Constant(
                                streamSink.Map(x =>
                                {
                                    calls++;
                                    return x;
                                }))
                            .SwitchS();

                    made.Add(switchedStream);
                    switchedStream.Listen(static _ => { }).Dispose();
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        for (int i = 0; i < 5; i++)
        {
            streamSink.Send(i);
        }

        int callsWithNoListener = calls;
        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        streamSink.Send(9);
        listener.Dispose();

        await Assert.That(callsWithNoListener).IsLessThanOrEqualTo(1);
        await Assert.That(@out).IsEquivalentTo(expected: [9], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchCWithNoListenerAfterAFailureStopsItsInnerCellAndSelectsAtItsNextLink()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        int calls = 0;
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Stream<int> updatesStream =
                        Cell.Constant(
                                cellSink.Map(x =>
                                {
                                    calls++;
                                    return x;
                                }))
                            .SwitchC()
                            .Updates();

                    made.Add(updatesStream);
                    updatesStream.Listen(static _ => { }).Dispose();
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        for (int i = 1; i <= 5; i++)
        {
            cellSink.Send(i);
        }

        int callsWithNoListener = calls;
        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        cellSink.Send(9);
        listener.Dispose();

        await Assert.That(callsWithNoListener).IsLessThanOrEqualTo(1);
        await Assert.That(@out).IsEquivalentTo(expected: [9], ordering: CollectionOrdering.Matching);
    }

    // The selection after a failure gives no initial value. The behavior already has that value,
    // and an update in a transaction that sends nothing is not an update.
    [Test]
    public async Task ASwitchCThatABodyThatThrowsMadeFiresNoUpdateAtTheSelectionAfterTheFailure()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        List<int> @out = [];
        List<IListener> listeners = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    listeners.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Updates().Listen(@out.Add));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> afterTheFailure = [.. @out];
        cellSink.Send(5);
        listeners[0].Dispose();

        await Assert.That(afterTheFailure).IsEmpty();
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchBThatABodyThatThrowsMadeFiresNoUpdateAtTheSelectionAfterTheFailure()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        List<int> @out = [];
        List<IListener> listeners = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    listeners.Add(
                        Operational.Updates(Cell.Constant(behaviorSink.Map(static x => x)).SwitchB()).Listen(@out.Add));

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> afterTheFailure = [.. @out];
        behaviorSink.Send(5);
        listeners[0].Dispose();

        await Assert.That(afterTheFailure).IsEmpty();
        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    // A listener that throws in the drain fails the transaction after the body built the switch.
    [Test]
    public async Task ASwitchCThatATransactionThatFailedInItsDrainMadeFollowsItsFirstCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();

        using IListener throwerListener =
            triggerStreamSink.Listen(static _ => throw new InvalidOperationException("drain"));

        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Updates().Hold(-1));
                    triggerStreamSink.Send(0);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("drain");

        cellSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    [Test]
    public async Task ASwitchBThatATransactionThatFailedInItsDrainMadeFollowsItsFirstBehavior()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();

        using IListener throwerListener =
            triggerStreamSink.Listen(static _ => throw new InvalidOperationException("drain"));

        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Operational.Updates(Cell.Constant(behaviorSink.Map(static x => x)).SwitchB()).Hold(-1));
                    triggerStreamSink.Send(0);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("drain");

        behaviorSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    // The outer cell is three maps of a sink. Thus, the send of its initial value ranks above the
    // merge. The function of the merge throws when its two inputs fire together. The failure discards
    // that send before the switch gets the value.
    [Test]
    public async Task ASwitchCWhoseFirstSendAFailureInTheDrainDiscardedFollowsItsFirstCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(cellSink);
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        using IListener listener = firstStreamSink
            .Merge(stream2: secondStreamSink, f: static (_, _) => throw new InvalidOperationException("drain"))
            .Listen(static _ => { });

        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(
                        outerCellSink
                            .Map(static cell => cell)
                            .Map(static cell => cell)
                            .Map(static cell => cell)
                            .SwitchC()
                            .Updates()
                            .Hold(-1));

                    firstStreamSink.Send(0);
                    secondStreamSink.Send(0);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("drain");

        cellSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    [Test]
    public async Task ASwitchBWhoseFirstSendAFailureInTheDrainDiscardedFollowsItsFirstBehavior()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        CellSink<Behavior<int>> outerCellSink = Cell.CreateSink<Behavior<int>>(behaviorSink);
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();

        using IListener listener = firstStreamSink
            .Merge(stream2: secondStreamSink, f: static (_, _) => throw new InvalidOperationException("drain"))
            .Listen(static _ => { });

        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(
                        Operational.Updates(
                                outerCellSink
                                    .Map(static behavior => behavior)
                                    .Map(static behavior => behavior)
                                    .Map(static behavior => behavior)
                                    .SwitchB())
                            .Hold(-1));

                    firstStreamSink.Send(0);
                    secondStreamSink.Send(0);
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("drain");

        behaviorSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    // A nested Run joins the transaction of its parent, thus the throw of the parent fails it.
    [Test]
    public async Task ASwitchSThatANestedRunInABodyThatThrowsMadeSendsTheFiringsOfItsFirstStream()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Transaction.Run(() => Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1)));
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        streamSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    // The body sends a different stream to the outer cell. The failure discards that send, thus the
    // switch selects the stream that the outer cell holds.
    [Test]
    public async Task ASwitchSWhoseOuterCellABodyThatThrowsSentToSelectsTheCommittedStream()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        CellSink<Stream<int>> selectCellSink = Cell.CreateSink<Stream<int>>(firstStreamSink);
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(selectCellSink.SwitchS());
                    selectCellSink.Send(secondStreamSink);
                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        firstStreamSink.Send(1);
        secondStreamSink.Send(2);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The body defines the loop and then throws. The switch selects from the value of the loop.
    [Test]
    public async Task ASwitchSOnALoopThatABodyThatThrowsDefinedSendsTheFiringsOfItsFirstStream()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Stream<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    _ = Cell.Loop<Stream<int>>()
                        .WithoutCaptures(loop =>
                        {
                            made.Add(loop.SwitchS());

                            return Cell.Constant(streamSink.Map(static x => x));
                        });

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        List<int> @out = [];
        IListener listener = made[0].Listen(@out.Add);
        streamSink.Send(5);
        listener.Dispose();

        await Assert.That(@out).IsEquivalentTo(expected: [5], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASwitchCThatAPostedActionThatThrowsMadeFollowsItsFirstCell()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        made.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Updates().Hold(-1));
                        throw new InvalidOperationException("posted");
                    })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        cellSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    [Test]
    public async Task ASwitchBThatAPostedActionThatThrowsMadeFollowsItsFirstBehavior()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(0);
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Transaction.Post(() =>
                    {
                        made.Add(
                            Operational.Updates(Cell.Constant(behaviorSink.Map(static x => x)).SwitchB()).Hold(-1));

                        throw new InvalidOperationException("posted");
                    })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        behaviorSink.Send(5);

        await Assert.That(made[0].Sample()).IsEqualTo(5);
    }

    // The root posts two actions. The first builds the switches and throws. The second sends to the
    // inner cells. The switches select before the second action runs, thus they get its values.
    [Test]
    public async Task SwitchesThatAPostedActionThatThrowsMadeGetTheSendsOfTheNextPostedAction()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(0);
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    Transaction.Post(() =>
                    {
                        made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));
                        made.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Updates().Hold(-1));
                        throw new InvalidOperationException("posted");
                    });

                    Transaction.Post(() =>
                    {
                        streamSink.Send(9);
                        cellSink.Send(9);
                    });
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("posted");

        await Assert.That(made[0].Sample()).IsEqualTo(9);
        await Assert.That(made[1].Sample()).IsEqualTo(9);
    }

    // The release of a post runs after the lock is free. The switches select before that, thus they
    // get the send of the release.
    [Test]
    public async Task SwitchesThatABodyThatThrowsMadeGetTheSendOfAReleaseOfThatBody()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(0);
        List<Cell<int>> made = [];

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));
                    made.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Updates().Hold(-1));

                    Transaction.Post(
                        action: static () => { },
                        onFailure: _ =>
                        {
                            streamSink.Send(7);
                            cellSink.Send(7);
                        });

                    throw new InvalidOperationException("body");
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

        await Assert.That(made[0].Sample()).IsEqualTo(7);
        await Assert.That(made[1].Sample()).IsEqualTo(7);
    }

    // The switches of one failure select in a transaction that runs no start hook. Thus, the hook
    // runs one time, for the failed body. AfterFailureTests shows that the selections share one
    // transaction. The hook counts only this thread, because the tests of other classes run at the
    // same time.
    [Test]
    public async Task TenThousandSwitchesThatABodyThatThrowsMadeSelectAndRunNoStartHook()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int thread = Environment.CurrentManagedThreadId;
        int starts = 0;
        List<Cell<int>> made = [];
        Exception? thrown = null;

        using (Transaction.OnStart(() =>
               {
                   if (Environment.CurrentManagedThreadId == thread)
                   {
                       starts++;
                   }
               }))
        {
            try
            {
                Transaction.RunVoid(() =>
                {
                    Stream<int> mappedStream = streamSink.Map(static x => x);

                    for (int i = 0; i < 10_000; i++)
                    {
                        made.Add(Cell.Constant(mappedStream).SwitchS().Hold(-1));
                    }

                    throw new InvalidOperationException("body");
                });
            }
            catch (InvalidOperationException e)
            {
                thrown = e;
            }
        }

        streamSink.Send(5);

        await Assert.That(thrown?.Message).IsEqualTo("body");
        await Assert.That(starts).IsEqualTo(1);
        await Assert.That(made[0].Sample()).IsEqualTo(5);
        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(made[made.Count - 1].Sample()).IsEqualTo(5);
    }

    // Each switch selected in the drain before the failure. The failure does not discard that
    // selection.
    [Test]
    public async Task SwitchesThatSelectedBeforeAFailureInTheDrainKeepTheirSelection()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();

        using IListener throwerListener = triggerStreamSink
            .Map(static x => x)
            .Map(static x => x)
            .Listen(static _ => throw new InvalidOperationException("drain"));

        List<Cell<int>> made = [];
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                Stream<int> mappedStream = streamSink.Map(static x => x);

                for (int i = 0; i < 100; i++)
                {
                    made.Add(Cell.Constant(mappedStream).SwitchS().Hold(-1));
                }

                triggerStreamSink.Send(0);
            });
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }

        streamSink.Send(5);

        await Assert.That(thrown?.Message).IsEqualTo("drain");
        await Assert.That(made[0].Sample()).IsEqualTo(5);
        // ReSharper disable once UseIndexFromEndExpression - net472 has no System.Index.
        await Assert.That(made[made.Count - 1].Sample()).IsEqualTo(5);
    }

    // A failed update of the outer cell discards a selection after the first. The switch keeps its
    // selection.
    [Test]
    public async Task AFailedUpdateOfTheOuterCellOfASwitchCKeepsItsSelection()
    {
        CellSink<int> firstCellSink = Cell.CreateSink(1);
        CellSink<Cell<int>> outerCellSink = Cell.CreateSink<Cell<int>>(firstCellSink);
        Cell<int> switchedCell = outerCellSink.SwitchC();
        using IListener listener = switchedCell.Updates().Listen(static _ => { });

        using IListener throwerListener = outerCellSink
            .Updates()
            .Map(static cell => cell)
            .Map(static cell => cell)
            .Listen(static _ => throw new InvalidOperationException("drain"));

        Exception? thrown = null;

        try
        {
            outerCellSink.Send(Cell.Constant(2));
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }

        await Assert.That(thrown?.Message).IsEqualTo("drain");
        await Assert.That(switchedCell.Sample()).IsEqualTo(1);
    }

    // The first selection runs and throws. That throw fails the transaction, and the switch does not
    // select again. Thus, the caller gets the one exception and no AggregateException.
    [Test]
    public async Task ASwitchCWhoseFirstSelectionMakesACycleGivesOnlyTheCycle() =>
#pragma warning disable SF1002 // The cycle is the subject of this test.
        await Assert.That(static () =>
                Transaction.Run(static () =>
                    Cell.Loop<int>()
                        .WithoutCaptures(static loop =>
                            Cell.Constant(loop.Map(static x => x + 1)).SwitchC().Updates().Hold(0))))
            .ThrowsExactly<DependencyCycleException>();
#pragma warning restore SF1002 // The cycle is the subject of this test.

    [Test]
    public async Task ASwitchSWhoseFirstSelectionThrowsGivesOnlyThatException() =>
        await Assert.That(static () =>
                Transaction.RunVoid(static () =>
                    _ = Cell.Constant(0)
                        .Map(static Stream<int> (_) => throw new InvalidOperationException("function"))
                        .SwitchS()))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("function");

    // The selection after a failure runs no start hook. A hook that throws then fails the next
    // transaction, and the caller of the failed body gets only the exception of the body.
    [Test]
    public async Task AStartHookDoesNotRunAtTheSelectionAfterAFailure()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        int thread = Environment.CurrentManagedThreadId;
        bool armed = false;
        List<Cell<int>> made = [];
        Exception? thrown = null;
        Exception? next = null;

        using (Transaction.OnStart(() =>
               {
                   if (!armed || Environment.CurrentManagedThreadId != thread)
                   {
                       return;
                   }

                   armed = false;
                   throw new InvalidOperationException("hook");
               }))
        {
            try
            {
                Transaction.RunVoid(() =>
                {
                    armed = true;
                    made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));
                    throw new InvalidOperationException("body");
                });
            }
            catch (Exception e)
            {
                thrown = e;
            }

            try
            {
                streamSink.Send(5);
            }
            catch (Exception e)
            {
                next = e;
            }
        }

        streamSink.Send(6);

        await Assert.That(thrown).IsTypeOf<InvalidOperationException>();
        await Assert.That(thrown?.Message).IsEqualTo("body");
        await Assert.That(next?.Message).IsEqualTo("hook");
        await Assert.That(made[0].Sample()).IsEqualTo(6);
    }

    // A start hook sends to the inner streams after a failure. The selection runs no start hook.
    // Thus, the hook sends at the next transaction, and each switch gets the value.
    [Test]
    public async Task ASendOfAStartHookAfterAFailureReachesTheSwitchesThatTheBodyMade()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<int> cellSink = Cell.CreateSink(0);
        int thread = Environment.CurrentManagedThreadId;
        bool armed = false;
        List<Cell<int>> made = [];

        using (Transaction.OnStart(() =>
               {
                   if (!armed || Environment.CurrentManagedThreadId != thread)
                   {
                       return;
                   }

                   armed = false;
                   streamSink.Send(9);
                   cellSink.Send(9);
               }))
        {
            await Assert.That(() =>
                    Transaction.RunVoid(() =>
                    {
                        armed = true;
                        made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));
                        made.Add(Cell.Constant(cellSink.Map(static x => x)).SwitchC().Updates().Hold(-1));
                        throw new InvalidOperationException("body");
                    }))
                .ThrowsExactly<InvalidOperationException>()
                .WithMessage("body");

            Transaction.RunVoid(static () => { });
        }

        await Assert.That(made[0].Sample()).IsEqualTo(9);
        await Assert.That(made[1].Sample()).IsEqualTo(9);
    }

    // The function of the outer cell of the middle switch throws at the selection. The other two
    // switches still select, and the caller gets the two exceptions.
    [Test]
    public async Task ASwitchSelectsAfterAFailureWhenTheSelectionOfADifferentSwitchThrows()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<Cell<int>> made = [];
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));

                _ = Cell.Constant(0)
                    .Map(static Stream<int> (_) => throw new InvalidOperationException("function"))
                    .SwitchS();

                made.Add(Cell.Constant(streamSink.Map(static x => x)).SwitchS().Hold(-1));
                throw new InvalidOperationException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        streamSink.Send(5);

        await AssertBodyThen(thrown: thrown, second: "function");
        await Assert.That(made[0].Sample()).IsEqualTo(5);
        await Assert.That(made[1].Sample()).IsEqualTo(5);
    }

    // A posted action builds a switch whose outer cell throws at the selection, and then throws. The
    // caller and the release of the post get the two exceptions, the exception of the action first.
    [Test]
    public async Task AFunctionOfTheOuterCellThatThrowsAtTheSelectionAfterAFailedPostedActionGivesTheTwoExceptions()
    {
        Exception? thrown = null;
        Exception? released = null;

        try
        {
            Transaction.RunVoid(() =>
                Transaction.Post(
                    action: static () =>
                    {
                        _ = Cell.Constant(0)
                            .Map(static Stream<int> (_) => throw new InvalidOperationException("function"))
                            .SwitchS();

                        throw new InvalidOperationException("body");
                    },
                    onFailure: e => released = e));
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await AssertBodyThen(thrown: thrown, second: "function");
        await Assert.That(released).IsSameReferenceAs(thrown);
    }

    // A body that throws, a selection that throws, and a release that throws. The caller gets one
    // list: the exception of the body, then the exception of the selection, then the exception of
    // the release.
    [Test]
    public async Task TheExceptionsOfTheBodyTheSelectionAndTheReleaseComeInOneList()
    {
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(static () =>
            {
                Transaction.Post(
                    action: static () => { },
                    onFailure: static _ => throw new InvalidOperationException("release"));

                _ = Cell.Constant(0)
                    .Map(static Stream<int> (_) => throw new InvalidOperationException("function"))
                    .SwitchS();

                throw new InvalidOperationException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await Assert.That(thrown).IsTypeOf<AggregateException>();
        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        AggregateException aggregate = (AggregateException)thrown!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(3);
        await Assert.That(aggregate.InnerExceptions[0].Message).IsEqualTo("body");
        await Assert.That(aggregate.InnerExceptions[1].Message).IsEqualTo("function");
        await Assert.That(aggregate.InnerExceptions[2].Message).IsEqualTo("release");
    }

    // The outer cell is a map of a cell that the body made. Its function throws at the first read,
    // which is the sample of the selection.
    [Test]
    public async Task AFunctionOfTheOuterCellThatThrowsAtTheSelectionAfterAFailureGivesTheTwoExceptions()
    {
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(static () =>
            {
                _ = Cell.Constant(0)
                    .Map(static Stream<int> (_) => throw new InvalidOperationException("function"))
                    .SwitchS();

                throw new InvalidOperationException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await AssertBodyThen(thrown: thrown, second: "function");
    }

    // The selection links the inner cell to the switch, and that link makes a cycle.
    [Test]
    public async Task ACycleAtTheSelectionAfterAFailureGivesTheTwoExceptions()
    {
        Exception? thrown = null;

        try
        {
#pragma warning disable SF1002 // The cycle is the subject of this test.
            Transaction.RunVoid(static () =>
            {
                _ = Cell.Loop<int>()
                    .WithoutCaptures(static loop =>
                    {
                        Cell<int> switchedCell = Cell.Constant(loop.Map(static x => x + 1)).SwitchC();

                        return switchedCell.Updates().Hold(0);
                    });

                throw new InvalidOperationException("body");
            });
#pragma warning restore SF1002 // The cycle is the subject of this test.
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await Assert.That(thrown).IsTypeOf<AggregateException>();
        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        AggregateException aggregate = (AggregateException)thrown!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate.InnerExceptions[0].Message).IsEqualTo("body");
        await Assert.That(aggregate.InnerExceptions[1]).IsTypeOf<DependencyCycleException>();
    }

    // An InvalidOperationException that is not the sample of a loop with no definition reaches the
    // caller.
    [Test]
    public async Task AnInvalidOperationExceptionAtTheSelectionAfterAFailureThatNoLoopThrewGivesTheTwoExceptions()
    {
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(static () =>
            {
                _ = Cell.Constant(0)
                    .Map(static Stream<int> (_) => throw new InvalidOperationException(LoopMessage))
                    .SwitchS();

                throw new InvalidOperationException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await AssertBodyThen(thrown: thrown, second: LoopMessage);
    }

    // The function of the outer cell catches the exception of the loop, and throws a new exception
    // with the same message. That exception is not the one that the loop threw, thus it reaches the
    // caller.
    [Test]
    public async Task ANewExceptionWithTheMessageOfTheLoopAtTheSelectionAfterAFailureGivesTheTwoExceptions()
    {
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(static () =>
                Cell.Loop<int>()
                    // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - The body throws before the loop has a value.
                    .WithoutCaptures(static loop =>
                    {
                        _ = Cell.Constant(0)
                            .Map(Stream<int> (_) =>
                            {
                                int sampled;

                                try
                                {
                                    sampled = loop.Sample();
                                }
                                catch (InvalidOperationException e)
                                {
                                    throw new InvalidOperationException(e.Message);
                                }

                                return Stream.CreateSink<int>().MapTo(sampled);
                            })
                            .SwitchS();

                        throw new InvalidOperationException("body");
                    }));
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await AssertBodyThen(thrown: thrown, second: LoopMessage);
    }

    // A behavior loop that the body did not define has no value. The switch then cannot select, and
    // the caller gets the exception of the body and no other.
    [Test]
    public async Task ASwitchBOnABehaviorLoopThatABodyThatThrowsDidNotDefineGivesTheExceptionOfTheBody() =>
        await Assert.That(static () =>
                Transaction.RunVoid(static () =>
                    Behavior.Loop<Behavior<int>>()
                        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - The body throws before the loop has a value.
                        .WithoutCaptures(static loop =>
                        {
                            _ = loop.SwitchB();
                            throw new InvalidOperationException("body");
                        })))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("body");

    // A start hook that sends one time, at the next start on this thread after the body arms it.
    // The tests of other classes run at the same time, thus the hook tests the thread.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which every caller gives.
    private const string LoopMessage =
        "LoopedCell was sampled before it was looped. " +
        "Inside the loop, use SampleLazy, which gives the value after the loop closes.";

    private static async Task AssertBodyThen(Exception? thrown, string second)
    {
        await Assert.That(thrown).IsTypeOf<AggregateException>();
        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        AggregateException aggregate = (AggregateException)thrown!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate.InnerExceptions[0].Message).IsEqualTo("body");
        await Assert.That(aggregate.InnerExceptions[1].Message).IsEqualTo(second);
    }
}
