using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests the map of one stream to two streams. See
///     <see cref="TwoOutputMap{T,TResult}" />.
/// </summary>
public sealed class TwoOutputMapTests
{
    /// <summary>
    ///     A value that the two outputs take runs the function one time, and the two
    ///     outputs get the same result.
    /// </summary>
    [Test]
    public async Task TheTwoOutputsGetOneResult()
    {
        using Shape shape = Shape.Build();
        List<Result> all = [];
        List<Result> chosen = [];
        using IListener allListener = shape.Map.AllStream.Listen(all.Add);
        using IListener chosenListener = shape.Map.ChosenStream.Listen(chosen.Add);

        shape.SourceStreamSink.Send(2);
        shape.SourceStreamSink.Send(3);

        await Assert.That(shape.Calls).IsEqualTo(2);
        await Assert.That(all.Count).IsEqualTo(2);
        await Assert.That(chosen.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(objA: all[0], objB: chosen[0])).IsTrue();
        await Assert.That(all[1].Value).IsEqualTo(30);
    }

    /// <summary>
    ///     While only the second output has a listener, the function does not run
    ///     for a value that the second output does not take.
    /// </summary>
    [Test]
    public async Task AValueThatNoListenedOutputTakesRunsNoFunction()
    {
        using Shape shape = Shape.Build();
        List<Result> chosen = [];
        using IListener chosenListener = shape.Map.ChosenStream.Listen(chosen.Add);

        shape.SourceStreamSink.Send(3);
        shape.SourceStreamSink.Send(4);

        await Assert.That(shape.Calls).IsEqualTo(1);
        await Assert.That(chosen.Count).IsEqualTo(1);
        await Assert.That(chosen[0].Value).IsEqualTo(40);
    }

    /// <summary>
    ///     The map stays linked while either output has a listener, and unlinks
    ///     after the last one goes and the source fires. A new listener on either
    ///     output then links it again. Each sequence of the listeners gives the
    ///     same result.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheMapUnlinksAfterTheLastListenerOfTheTwoOutputs(bool allGoesFirst)
    {
        using Shape shape = Shape.Build();
        List<int> all = [];
        List<int> chosen = [];
        IListener allListener = shape.Map.AllStream.Listen(result => all.Add(result.Value));
        IListener chosenListener = shape.Map.ChosenStream.Listen(result => chosen.Add(result.Value));

        (allGoesFirst ? allListener : chosenListener).Dispose();
        shape.SourceStreamSink.Send(2);
        int linksWithOneListener = shape.SourceLinkCount;

        (allGoesFirst ? chosenListener : allListener).Dispose();
        int linksAfterTheUnlisten = shape.SourceLinkCount;
        shape.SourceStreamSink.Send(4);
        int linksAfterTheFiring = shape.SourceLinkCount;

        using IListener newListener =
            (allGoesFirst ? shape.Map.ChosenStream : shape.Map.AllStream)
                .Listen(result => (allGoesFirst ? chosen : all).Add(result.Value));

        int linksAfterTheNewListener = shape.SourceLinkCount;
        shape.SourceStreamSink.Send(6);

        await Assert.That(linksWithOneListener).IsEqualTo(1);
        await Assert.That(linksAfterTheUnlisten).IsEqualTo(1);
        await Assert.That(linksAfterTheFiring).IsEqualTo(0);
        await Assert.That(linksAfterTheNewListener).IsEqualTo(1);

        await Assert.That(allGoesFirst ? chosen : all)
            .IsEquivalentTo(expected: [20, 60], ordering: CollectionOrdering.Matching);

        await Assert.That(allGoesFirst ? all : chosen).IsEmpty();

        // The firing with no listener also runs the function, as in each other operator. The map then
        // unlinks.
        await Assert.That(shape.Calls).IsEqualTo(3);
    }

    /// <summary>
    ///     An output that gets its first listener in the transaction of a firing,
    ///     after the map got the value, gets the value of that firing one time. This
    ///     applies when the map is linked and when it is unlinked, and when the
    ///     other output got the value.
    /// </summary>
    [Test]
    [Arguments(OtherListener.None, true)]
    [Arguments(OtherListener.None, false)]
    [Arguments(OtherListener.Before, true)]
    [Arguments(OtherListener.Before, false)]
    [Arguments(OtherListener.Unlinked, true)]
    [Arguments(OtherListener.Unlinked, false)]
    public async Task AListenerInTheTransactionOfAFiringGetsTheValueOneTime(OtherListener other, bool listensToAll)
    {
        using Shape shape = Shape.Build();
        List<Result> others = [];
        List<Result> received = [];
        Stream<Result> stream = listensToAll ? shape.Map.AllStream : shape.Map.ChosenStream;
        Stream<Result> otherStream = listensToAll ? shape.Map.ChosenStream : shape.Map.AllStream;
        IListener otherListener = otherStream.Listen(others.Add);
        IListener? listener = null;

        // Two maps rank this listener after the map. Thus, the map has the value when the new listener
        // comes.
        using IListener adderListener =
            shape.SourceStreamSink.Map(static value => value)
                .Map(static value => value)
                .Listen(value =>
                {
                    if (value == 2)
                    {
                        listener = stream.Listen(received.Add);
                    }
                });

        if (other != OtherListener.Before)
        {
            otherListener.Dispose();
        }

        if (other == OtherListener.Unlinked)
        {
            shape.SourceStreamSink.Send(0);
        }

        int linksBefore = shape.SourceLinkCount;

        shape.SourceStreamSink.Send(2);
        shape.SourceStreamSink.Send(4);
        listener?.Dispose();
        otherListener.Dispose();

        await Assert.That(linksBefore).IsEqualTo(other == OtherListener.Unlinked ? 1 : 2);

        await Assert.That(received.ConvertAll(static result => result.Value))
            .IsEquivalentTo(expected: [20, 40], ordering: CollectionOrdering.Matching);

        if (other == OtherListener.Before)
        {
            await Assert.That(ReferenceEquals(objA: received[0], objB: others[0])).IsTrue();
        }
    }

    /// <summary>
    ///     A callback after the map listens to an output, stops that listener, and
    ///     listens again, in the transaction of a firing. The last listener gets the
    ///     value one time, as from a map with one output, and the function runs one
    ///     time. With a listener on the second output and a value that it does not
    ///     take, the first output gets the value from the values that the map keeps.
    /// </summary>
    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    public async Task AListenerThatReplacesAnotherInTheTransactionOfAFiringGetsTheValueOneTime(
        bool listensToAll,
        bool chosenIsListened)
    {
        using Shape shape = Shape.Build();
        List<int> received = [];
        Stream<Result> stream = listensToAll ? shape.Map.AllStream : shape.Map.ChosenStream;
        Stream<Result> chosenStream = shape.Map.ChosenStream;
        int sent = chosenIsListened ? 3 : 2;
        IListener? listener = null;
        IListener? chosenListener = null;
        shape.Map.AllStream.Listen(static _ => { }).Dispose();
        chosenStream.Listen(static _ => { }).Dispose();

        if (chosenIsListened)
        {
            chosenListener = chosenStream.Listen(static _ => { });
        }

        // Two maps rank this listener after the map. Thus, the map has the value when the listeners come.
        using IListener adderListener =
            shape.SourceStreamSink.Map(static value => value)
                .Map(static value => value)
                .Listen(value =>
                {
                    if (value == sent)
                    {
                        stream.Listen(static _ => { }).Dispose();
                        listener = stream.Listen(result => received.Add(result.Value));
                    }
                });

        shape.SourceStreamSink.Send(sent);
        listener?.Dispose();
        chosenListener?.Dispose();

        await Assert.That(received).IsEquivalentTo(expected: [sent * 10], ordering: CollectionOrdering.Matching);
        await Assert.That(shape.Calls).IsEqualTo(1);
    }

    /// <summary>
    ///     A callback after the map gives each output its first listener, in the
    ///     transaction of a firing, in each sequence. Each output gets the value one
    ///     time, the function runs one time, and the two outputs get the same result.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TwoFirstListenersInTheTransactionOfAFiringShareOneResult(bool allGoesFirst)
    {
        using Shape shape = Shape.Build();
        List<Result> all = [];
        List<Result> chosen = [];
        List<IListener> listeners = [];
        Stream<Result> allStream = shape.Map.AllStream;
        Stream<Result> chosenStream = shape.Map.ChosenStream;
        allStream.Listen(static _ => { }).Dispose();
        chosenStream.Listen(static _ => { }).Dispose();

        // Two maps rank this listener after the map. Thus, the map has the value when the listeners come.
        using IListener adderListener =
            shape.SourceStreamSink.Map(static value => value)
                .Map(static value => value)
                .Listen(value =>
                {
                    if (value != 2)
                    {
                        return;
                    }

                    if (allGoesFirst)
                    {
                        listeners.Add(allStream.Listen(all.Add));
                    }

                    listeners.Add(chosenStream.Listen(chosen.Add));

                    if (!allGoesFirst)
                    {
                        listeners.Add(allStream.Listen(all.Add));
                    }
                });

        shape.SourceStreamSink.Send(2);

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(all.Count).IsEqualTo(1);
        await Assert.That(chosen.Count).IsEqualTo(1);
        await Assert.That(all[0].Value).IsEqualTo(20);
        await Assert.That(ReferenceEquals(objA: all[0], objB: chosen[0])).IsTrue();
        await Assert.That(shape.Calls).IsEqualTo(1);
    }

    /// <summary>
    ///     A value that no output with a listener took stays only until the end of
    ///     its transaction. A listener in a later transaction does not get it.
    /// </summary>
    [Test]
    public async Task AListenerInALaterTransactionGetsNoValueOfAnEarlierOne()
    {
        using Shape shape = Shape.Build();
        List<Result> received = [];
        using IListener chosenListener = shape.Map.ChosenStream.Listen(static _ => { });

        shape.SourceStreamSink.Send(3);

        using IListener allListener = shape.Map.AllStream.Listen(received.Add);

        await Assert.That(received).IsEmpty();
        await Assert.That(shape.Calls).IsEqualTo(0);
    }

    /// <summary>
    ///     A transaction that fails after the map got a value leaves the two outputs
    ///     as they were. The value that no listened output took goes, and the map
    ///     stays linked.
    /// </summary>
    [Test]
    public async Task AFailedTransactionLeavesTheOutputsAsTheyWere()
    {
        using Shape shape = Shape.Build();
        List<int> all = [];
        List<int> chosen = [];
        bool[] fails = [true];
        StreamSink<int> sourceStreamSink = shape.SourceStreamSink;
        using IListener chosenListener = shape.Map.ChosenStream.Listen(result => chosen.Add(result.Value));
        shape.Map.AllStream.Listen(static _ => { }).Dispose();

        // Two maps rank this listener after the map. Thus, the map has the value when the listener throws.
        using IListener throwerListener =
            shape.SourceStreamSink.Map(static value => value)
                .Map(static value => value)
                .Listen(_ =>
                {
                    if (fails[0])
                    {
                        throw new InvalidOperationException("The test fails this transaction.");
                    }
                });

        await Assert.That(() => sourceStreamSink.Send(3)).Throws<Exception>();

        fails[0] = false;
        int linksAfterTheFailure = shape.SourceLinkCount;

        using IListener newAllListener = shape.Map.AllStream.Listen(result => all.Add(result.Value));
        shape.SourceStreamSink.Send(4);

        await Assert.That(linksAfterTheFailure).IsEqualTo(2);
        await Assert.That(all).IsEquivalentTo(expected: [40], ordering: CollectionOrdering.Matching);
        await Assert.That(chosen).IsEquivalentTo(expected: [40], ordering: CollectionOrdering.Matching);
        await Assert.That(shape.Calls).IsEqualTo(1);
    }

    /// <summary>
    ///     A transaction that fails at a map with no listener does not unlink the
    ///     map. The next firing with no listener unlinks it. A listener after that
    ///     links the map again and gets only the values that come after it.
    /// </summary>
    [Test]
    public async Task AMapWithNoListenerUnlinksAtTheFiringAfterAFailedTransaction()
    {
        using Shape shape = Shape.Build();
        List<int> all = [];
        bool[] fails = [true];
        StreamSink<int> sourceStreamSink = shape.SourceStreamSink;
        shape.Map.AllStream.Listen(static _ => { }).Dispose();
        shape.Map.ChosenStream.Listen(static _ => { }).Dispose();

        // Two maps rank this listener after the map. Thus, the map has the value when the listener throws.
        using IListener throwerListener =
            shape.SourceStreamSink.Map(static value => value)
                .Map(static value => value)
                .Listen(_ =>
                {
                    if (fails[0])
                    {
                        throw new InvalidOperationException("The test fails this transaction.");
                    }
                });

        await Assert.That(() => sourceStreamSink.Send(3)).Throws<Exception>();

        // The links are the map and the chain of the thrower.
        int linksAfterTheFailure = shape.SourceLinkCount;

        fails[0] = false;
        shape.SourceStreamSink.Send(5);
        int linksAfterTheNextFiring = shape.SourceLinkCount;

        using IListener newAllListener = shape.Map.AllStream.Listen(result => all.Add(result.Value));
        shape.SourceStreamSink.Send(6);
        int linksAfterTheNewListener = shape.SourceLinkCount;

        await Assert.That(linksAfterTheFailure).IsEqualTo(2);
        await Assert.That(linksAfterTheNextFiring).IsEqualTo(1);
        await Assert.That(linksAfterTheNewListener).IsEqualTo(2);
        await Assert.That(all).IsEquivalentTo(expected: [60], ordering: CollectionOrdering.Matching);

        // Each send runs the function. A firing with no listener also runs it, as in each other operator.
        await Assert.That(shape.Calls).IsEqualTo(3);
    }

    /// <summary>
    ///     An unlink below an output that takes its last listener unlinks the map
    ///     in the same transaction, as a chain of demand nodes does.
    /// </summary>
    [Test]
    public async Task AnUnlinkBelowTheOutputsUnlinksTheMapInTheSameTransaction()
    {
        using Shape shape = Shape.Build();
        Stream<int> belowAllStream = shape.Map.AllStream.Map(static result => result.Value);
        Stream<int> belowChosenStream = shape.Map.ChosenStream.Map(static result => result.Value);
        belowAllStream.Listen(static _ => { }).Dispose();
        belowChosenStream.Listen(static _ => { }).Dispose();

        shape.SourceStreamSink.Send(2);

        await Assert.That(((DemandStreamNode<int>)belowAllStream.Node).IsUnlinked).IsTrue();
        await Assert.That(((DemandStreamNode<int>)belowChosenStream.Node).IsUnlinked).IsTrue();
        await Assert.That(shape.SourceLinkCount).IsEqualTo(0);
    }

    /// <summary>
    ///     An unlink below one output takes its last listener, and the other output
    ///     keeps a listener. The map stays linked, and the listener of the other
    ///     output gets the next value.
    /// </summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnUnlinkBelowOneOutputLeavesTheMapLinkedForTheOther(bool unlinksBelowAll)
    {
        using Shape shape = Shape.Build();
        List<int> received = [];

        Stream<int> belowStream =
            (unlinksBelowAll ? shape.Map.AllStream : shape.Map.ChosenStream).Map(static result => result.Value);

        Stream<Result> listenedStream = unlinksBelowAll ? shape.Map.ChosenStream : shape.Map.AllStream;
        belowStream.Listen(static _ => { }).Dispose();
        using IListener listener = listenedStream.Listen(result => received.Add(result.Value));

        // The value is even, thus the two outputs take it, and the node below fires with no listener.
        shape.SourceStreamSink.Send(2);
        bool belowIsUnlinked = ((DemandStreamNode<int>)belowStream.Node).IsUnlinked;
        int linksAfterTheUnlinkBelow = shape.SourceLinkCount;

        shape.SourceStreamSink.Send(4);

        await Assert.That(belowIsUnlinked).IsTrue();
        await Assert.That(linksAfterTheUnlinkBelow).IsEqualTo(1);
        await Assert.That(shape.SourceLinkCount).IsEqualTo(1);
        await Assert.That(received).IsEquivalentTo(expected: [20, 40], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A node below the map links again from the top. It gets the values of the
    ///     transaction of its link and each value after it.
    /// </summary>
    [Test]
    public async Task ANodeBelowAnUnlinkedMapLinksItAgain()
    {
        using Shape shape = Shape.Build();
        Stream<int> belowStream = shape.Map.ChosenStream.Map(static result => result.Value + 1);
        List<int> received = [];
        IListener? listener = null;

        belowStream.Listen(static _ => { }).Dispose();
        shape.SourceStreamSink.Send(0);
        int linksAfterTheUnlink = shape.SourceLinkCount;

        Transaction.RunVoid(() =>
        {
            shape.SourceStreamSink.Send(2);
            listener = belowStream.Listen(received.Add);
        });

        shape.SourceStreamSink.Send(4);
        listener?.Dispose();

        await Assert.That(linksAfterTheUnlink).IsEqualTo(0);
        await Assert.That(received).IsEquivalentTo(expected: [21, 41], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     The two outputs, and each node below them, rank after the source. This
    ///     also applies after the source gets a higher rank.
    /// </summary>
    [Test]
    public async Task TheTwoOutputsRankAfterTheSource()
    {
        StreamSink<int> sinkStreamSink = Stream.CreateSink<int>();
        List<IListener> listeners = [];

        (LoopedStream<int> loopedStream, TwoOutputMap<int, int> map, Stream<int> belowChosenStream) =
            Transaction.Run(() =>
            {
                LoopedStream<int> streamLoop = new();

                TwoOutputMap<int, int> made =
                    TwoOutputMap<int, int>.Make(
                        sourceStream: streamLoop,
                        f: static value => value,
                        predicate: static _ => true);

                Stream<int> belowStream = made.ChosenStream.Map(static value => value);
                listeners.Add(made.AllStream.Listen(static _ => { }));
                listeners.Add(belowStream.Listen(static _ => { }));

                // The loop links to a chain after the map. Thus, the rank of the loop goes up after
                // the map links to it, and the walk of the ranks must raise each node below it.
                streamLoop.Loop(
                    transaction: TransactionInternal.CurrentTransaction(),
                    stream: sinkStreamSink.Map(static value => value).Map(static value => value).Map(static value => value));

                return (streamLoop, made, belowStream);
            });

        int loopRank = loopedStream.Node.Rank;
        int allRank = map.AllStream.Node.Rank;
        int chosenRank = map.ChosenStream.Node.Rank;
        int belowRank = belowChosenStream.Node.Rank;

        foreach (IListener listener in listeners)
        {
            listener.Dispose();
        }

        await Assert.That(loopRank).IsGreaterThan(2);
        await Assert.That(allRank).IsGreaterThan(loopRank);
        await Assert.That(chosenRank).IsGreaterThan(loopRank);
        await Assert.That(belowRank).IsGreaterThan(chosenRank);
    }

    /// <summary>Who listens to the other output when the listener comes.</summary>
    public enum OtherListener
    {
        /// <summary>No listener, and the map is linked.</summary>
        None,

        /// <summary>A listener from before the transaction.</summary>
        Before,

        /// <summary>No listener, and the map is unlinked.</summary>
        Unlinked
    }

    /// <summary>A result of the map, as an object, thus the tests can compare instances.</summary>
    /// <summary>
    ///     An add to the last queue that throws leaves no flag that says the last
    ///     action is queued. Otherwise, the map never queues it again (B154).
    /// </summary>
    [Test]
    public async Task ALastActionThatCannotQueueLeavesNoFlag()
    {
        using Shape shape = Shape.Build();
        TwoOutputMap<int, Result> map = shape.Map;

        MethodInfo queueLast = typeof(TwoOutputMap<int, Result>).GetMethod(
                name: "QueueLast",
                bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TwoOutputMap has no method QueueLast.");

        FieldInfo lastQueued = typeof(TwoOutputMap<int, Result>).GetField(
                name: "lastQueued",
                bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("TwoOutputMap has no field lastQueued.");

        Exception? thrown = UnlinkQueueTests.WithALastQueueThatThrows(transaction =>
            queueLast.Invoke(obj: map, parameters: [transaction]));

        await Assert.That(thrown).IsTypeOf<IndexOutOfRangeException>();
        await Assert.That((bool)(lastQueued.GetValue(map) ?? true)).IsFalse();
    }

    private sealed class Result(in int value)
    {
        internal int Value { get; } = value;
    }

    /// <summary>
    ///     A sink and a map of it. The second output takes the even values. The
    ///     function multiplies by ten and counts its calls.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what the shape holds, which IDisposable does not.
    private sealed class Shape : IDisposable
    {
        private Shape()
        {
            this.SourceStreamSink = Stream.CreateSink<int>();

            this.Map =
                TwoOutputMap<int, Result>.Make(
                    sourceStream: this.SourceStreamSink,
                    f: value =>
                    {
                        this.Calls++;

                        return new Result(value * 10);
                    },
                    predicate: static value => value % 2 == 0);
        }

        internal StreamSink<int> SourceStreamSink { get; }

        internal TwoOutputMap<int, Result> Map { get; }

        internal int Calls { get; private set; }

        internal int SourceLinkCount => this.SourceStreamSink.Node.GetListenersCopy().Count;

        public void Dispose() => GC.KeepAlive(this.Map);

        internal static Shape Build() => new();
    }
}
