using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// A list argument with a null element throws ArgumentException at the call, and names the
// argument. Before, Lift, OrElse, and Merge threw NullReferenceException from inside SodaFlow.
public sealed class NullElementTests
{
    private static readonly Cell<int> PlainCell = Cell.Constant(1);
    private static readonly Behavior<int> PlainBehavior = Behavior.Constant(1);
    private static readonly Stream<int> PlainStream = Stream.Never<int>();

    [Test]
    public async Task CellLiftOfASequenceWithANullThrowsAtTheCall()
    {
        await ThrowsFor(paramName: "cells", call: static () => Sequence(first: PlainCell, second: null).Lift());

        await ThrowsFor(
            paramName: "cells",
            call: static () => Sequence(first: PlainCell, second: null).Lift(static v => v.Count));
    }

    [Test]
    public async Task CellLiftOfACollectionWithANullThrowsAtTheCall()
    {
        await ThrowsFor(paramName: "cells", call: static () => Collection(first: PlainCell, second: null).Lift());

        await ThrowsFor(
            paramName: "cells",
            call: static () => Collection(first: PlainCell, second: null).Lift(static v => v.Count));
    }

    [Test]
    public async Task BehaviorLiftOfASequenceWithANullThrowsAtTheCall()
    {
        await ThrowsFor(paramName: "behaviors", call: static () => Sequence(first: PlainBehavior, second: null).Lift());

        await ThrowsFor(
            paramName: "behaviors",
            call: static () => Sequence(first: PlainBehavior, second: null).Lift(static v => v.Count));
    }

    [Test]
    public async Task BehaviorLiftOfACollectionWithANullThrowsAtTheCall()
    {
        await ThrowsFor(
            paramName: "behaviors",
            call: static () => Collection(first: PlainBehavior, second: null).Lift());

        await ThrowsFor(
            paramName: "behaviors",
            call: static () => Collection(first: PlainBehavior, second: null).Lift(static v => v.Count));
    }

    [Test]
    public async Task OrElseAndMergeOfASequenceWithANullThrowAtTheCall()
    {
        await ThrowsFor(paramName: "streams", call: static () => Sequence(first: PlainStream, second: null).OrElse());

        await ThrowsFor(
            paramName: "streams",
            call: static () => Sequence(first: PlainStream, second: null).Merge(static (x, _) => x));
    }

    // Before, the composite kept the null, and its disposal skipped it.
    [Test]
    public async Task CreateCompositeWithANullListenerThrowsAtTheCall()
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await ThrowsFor(paramName: "listeners", call: static () => Listener.CreateComposite([Listener.Empty, null!]));

        await ThrowsFor(
            paramName: "listeners",
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            call: static () => Listener.CreateComposite([Listener.Empty, Listener.Empty, null!]),
            index: 2);
    }

    // The sequence gets the same check as the list.
    [Test]
    public async Task CreateCompositeOfASequenceWithANullListenerThrowsAtTheCall() =>
        await ThrowsFor(
            paramName: "listeners",
            call: static () => Listener.CreateComposite(Sequence(first: Listener.Empty, second: null)));

    // The copy of the sequence is its one read.
    [Test]
    public async Task CreateCompositeReadsASequenceOneTime()
    {
        int reads = 0;
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> values = [];

        IListener compositeListener =
            Listener.CreateComposite(Counted(items: [streamSink.Listen(values.Add)], onRead: () => reads++));

        streamSink.Send(1);
        compositeListener.Dispose();
        streamSink.Send(2);

        await Assert.That(reads).IsEqualTo(1);
        await Assert.That(values).IsEquivalentTo([1]);
    }

    // Before, OrElse and Merge of a list with only one element gave that element, thus they gave null.
    [Test]
    public async Task OrElseAndMergeOfAListWithOnlyANullThrowAtTheCall()
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await ThrowsFor(paramName: "streams", call: static () => new Stream<int>[] { null! }.OrElse(), index: 0);

        await ThrowsFor(
            paramName: "streams",
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            call: static () => new Stream<int>[] { null! }.Merge(static (x, _) => x),
            index: 0);
    }

    // The composite copies the list at the call. Before, it read the list when disposed. Thus, it
    // stopped a listener that was added after the call.
    [Test]
    public async Task CreateCompositeDoesNotStopAListenerAddedAfterTheCall()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> first = [];
        List<int> added = [];
        List<IListener> listeners = [streamSink.Listen(first.Add)];
        IListener compositeListener = Listener.CreateComposite(listeners);
        IListener extraListener = streamSink.Listen(added.Add);

        listeners.Add(extraListener);
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing a null that enters after the check.
        listeners.Add(null!);
        compositeListener.Dispose();
        streamSink.Send(1);
        extraListener.Dispose();

        await Assert.That(first).IsEmpty();
        await Assert.That(added).IsEquivalentTo([1]);
    }

    // Before, the composite read the list when disposed. Thus, it did not stop a listener that was
    // replaced by null after the call.
    [Test]
    public async Task CreateCompositeStopsAListenerReplacedByNullAfterTheCall()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> first = [];
        List<IListener> listeners = [streamSink.Listen(first.Add)];
        IListener compositeListener = Listener.CreateComposite(listeners);

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing a null that enters after the check.
        listeners[0] = null!;
        compositeListener.Dispose();
        streamSink.Send(1);

        await Assert.That(first).IsEmpty();
    }

    // The check reads a sequence while the operation copies it. Thus, the call reads the sequence
    // one time, as before.
    [Test]
    public async Task OrElseAndLiftReadASequenceOneTime()
    {
        int orElseReads = 0;
        int liftReads = 0;
        int[] expected = [1, 1];

        Stream<int> mergedStream = Counted(items: [PlainStream, PlainStream], onRead: () => orElseReads++).OrElse();
        Cell<IReadOnlyList<int>> liftedCell = Counted(items: [PlainCell, PlainCell], onRead: () => liftReads++).Lift();

        await Assert.That(mergedStream).IsNotNull();
        await Assert.That(liftedCell.Sample()).IsEquivalentTo(expected);
        await Assert.That(orElseReads).IsEqualTo(1);
        await Assert.That(liftReads).IsEqualTo(1);
    }

    private static async Task ThrowsFor(string paramName, Func<object> call, int index = 1)
    {
        ArgumentException? e = await Assert.That(call).ThrowsExactly<ArgumentException>();

        await Assert.That(e?.ParamName).IsEqualTo(paramName);
        await Assert.That(e?.Message).Contains($"index {index} ");
    }

    // A sequence that is not a collection, thus the operation cannot read its count.
    private static IEnumerable<T> Sequence<T>(T first, T? second)
        where T : class
    {
        yield return first;
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        yield return second!;
    }

    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
    private static IReadOnlyCollection<T> Collection<T>(T first, T? second) where T : class => [first, second!];

    private static IEnumerable<T> Counted<T>(IEnumerable<T> items, Action onRead)
    {
        onRead();

        foreach (T item in items)
        {
            yield return item;
        }
    }
}
