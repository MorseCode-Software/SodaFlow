using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers the core overloads that the published SodaFlow 6.0.0 and
///     SodaFlow.FSharp 6.0.0 call. These wrappers accept each 6.x core. Thus, a
///     6.x core must keep each overload with its signature. Each overload must
///     do the same work as the overload that the current wrappers call.
/// </summary>
#pragma warning disable CS0618 // The tests call the obsolete overloads that the published wrappers call.
public sealed class PublishedWrapperOverloadTests
{
    [Test]
    public async Task OrElseImplOfASequenceKeepsTheFirstValue()
    {
        StreamSink<int> firstStreamSink = Stream.CreateSink<int>();
        StreamSink<int> secondStreamSink = Stream.CreateSink<int>();
        List<int> values = [];

        IListener listener = Sequence(first: firstStreamSink, second: secondStreamSink)
            .OrElseImpl<int, Stream<int>>()
            .Listen(values.Add);

        Transaction.RunVoid(() =>
        {
            secondStreamSink.Send(2);
            firstStreamSink.Send(1);
        });

        secondStreamSink.Send(3);
        listener.Dispose();

        await Assert.That(values).IsEquivalentTo(expected: [1, 3], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task LiftCellsImplOfASequenceAndOfACollectionGiveTheLift()
    {
        Cell<int> oneCell = Cell.Constant(1);
        Cell<int> twoCell = Cell.Constant(2);

        Cell<int> sequenceCell = Sequence(first: oneCell, second: twoCell)
            .LiftCellsImpl<int, Cell<int>, int>(static v => v[0] * 10 + v[1]);

        Cell<int> collectionCell = Collection(first: oneCell, second: twoCell)
            .LiftCellsImpl<int, Cell<int>, int>(static v => v[0] * 10 + v[1]);

        await Assert.That(sequenceCell.Sample()).IsEqualTo(12);
        await Assert.That(collectionCell.Sample()).IsEqualTo(12);
    }

    [Test]
    public async Task LiftBehaviorsImplOfASequenceAndOfACollectionGiveTheLift()
    {
        Behavior<int> oneBehavior = Behavior.Constant(1);
        Behavior<int> twoBehavior = Behavior.Constant(2);

        Behavior<int> sequenceBehavior = Sequence(first: oneBehavior, second: twoBehavior)
            .LiftBehaviorsImpl<int, Behavior<int>, int>(static v => v[0] * 10 + v[1]);

        Behavior<int> collectionBehavior = Collection(first: oneBehavior, second: twoBehavior)
            .LiftBehaviorsImpl<int, Behavior<int>, int>(static v => v[0] * 10 + v[1]);

        await Assert.That(sequenceBehavior.Sample()).IsEqualTo(12);
        await Assert.That(collectionBehavior.Sample()).IsEqualTo(12);
    }

    // The published wrappers do not give an argument name. Thus, each overload gives the name of
    // the argument of the public member that calls it.
    [Test]
    public async Task ANullElementGivesTheNameOfTheArgumentOfThePublicMember()
    {
        Stream<int> plainStream = Stream.Never<int>();
        Cell<int> plainCell = Cell.Constant(1);
        Behavior<int> plainBehavior = Behavior.Constant(1);

        await ThrowsFor(
            paramName: "streams",
            call: () => Sequence(first: plainStream, second: null).OrElseImpl<int, Stream<int>>());

        await ThrowsFor(
            paramName: "cells",
            call: () => Sequence(first: plainCell, second: null)
                .LiftCellsImpl<int, Cell<int>, int>(static v => v.Count));

        await ThrowsFor(
            paramName: "cells",
            call: () => Collection(first: plainCell, second: null)
                .LiftCellsImpl<int, Cell<int>, int>(static v => v.Count));

        await ThrowsFor(
            paramName: "behaviors",
            call: () => Sequence(first: plainBehavior, second: null)
                .LiftBehaviorsImpl<int, Behavior<int>, int>(static v => v.Count));

        await ThrowsFor(
            paramName: "behaviors",
            call: () => Collection(first: plainBehavior, second: null)
                .LiftBehaviorsImpl<int, Behavior<int>, int>(static v => v.Count));
    }

    private static async Task ThrowsFor(string paramName, Func<object> call)
    {
        ArgumentException? e = await Assert.That(call).ThrowsExactly<ArgumentException>();

        await Assert.That(e?.ParamName).IsEqualTo(paramName);
    }

    // A sequence that is not a collection. Thus, the call goes to the overload for a sequence.
    private static IEnumerable<T> Sequence<T>(T first, T? second)
        where T : class
    {
        yield return first;
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        yield return second!;
    }

    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
    private static IReadOnlyCollection<T> Collection<T>(T first, T? second) where T : class => [first, second!];
}
#pragma warning restore CS0618
