using System;
using System.Collections.Generic;
using System.Threading.Tasks;
// ReSharper disable once RedundantUsingDirective - The Upcast of SodaFlow.Functional must be in scope. A
// test shows that a call does not bind to it.
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

public sealed class UpcastTests
{
    [Test]
    public async Task CellUpcastHoldsTheSameValuesAsTheBaseType()
    {
        List<string> first = ["a"];
        List<string> second = ["b"];
        CellSink<List<string>> sinkCellSink = Cell.CreateSink(first);
        Cell<IReadOnlyList<string>> upcastCell = sinkCellSink.Upcast<IReadOnlyList<string>>();
        List<IReadOnlyList<string>> seen = [];
        using IListener listener = upcastCell.Listen(seen.Add);

        sinkCellSink.Send(second);

        await Assert.That(upcastCell.Sample()).IsSameReferenceAs(second);
        await Assert.That(seen).IsEquivalentTo(expected: new IReadOnlyList<string>[] { first, second }, ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task StreamUpcastFiresTheSameValuesAsTheBaseType()
    {
        List<string> value = ["a"];
        StreamSink<List<string>> sinkStreamSink = Stream.CreateSink<List<string>>();
        Stream<IEnumerable<string>> upcastStream = sinkStreamSink.Upcast<IEnumerable<string>>();
        List<IEnumerable<string>> seen = [];
        using IListener listener = upcastStream.Listen(seen.Add);

        sinkStreamSink.Send(value);

        await Assert.That(seen).IsEquivalentTo(expected: new IEnumerable<string>[] { value }, ordering: CollectionOrdering.Matching);
        await Assert.That(seen[0]).IsSameReferenceAs(value);
    }

    [Test]
    public async Task BehaviorUpcastHoldsTheSameValuesAsTheBaseType()
    {
        List<string> first = ["a"];
        List<string> second = ["b"];
        BehaviorSink<List<string>> sink = Behavior.CreateSink(first);
        Behavior<IReadOnlyCollection<string>> upcast = sink.Upcast<IReadOnlyCollection<string>>();

        await Assert.That(upcast.Sample()).IsSameReferenceAs(first);

        sink.Send(second);

        await Assert.That(upcast.Sample()).IsSameReferenceAs(second);
    }

    // A cell is also an IBehavior. The ICell overload is more specific, thus the upcast of a cell
    // is a cell.
    [Test]
    public async Task UpcastOfACellIsACell()
    {
        Cell<string> cell = Cell.Constant("a");

        Cell<IComparable<string>> upcastCell = cell.Upcast<IComparable<string>>();

        await Assert.That(upcastCell.Sample()).IsEqualTo("a");
    }

    // SodaFlow.Functional has Upcast<T>(this T), which gives the object itself as T. Each object is
    // an object, thus that Upcast also takes Upcast<object>(). The ICell overload is more specific,
    // thus Upcast<object>() on a cell makes a Cell<object>, and not the cell typed as object.
    [Test]
    public async Task UpcastToObjectOfACellIsACellOfObject()
    {
        CellSink<string> sinkCellSink = Cell.CreateSink("a");

        Cell<object> upcastCell = sinkCellSink.Upcast<object>();
        sinkCellSink.Send("b");

        await Assert.That(upcastCell.Sample()).IsEqualTo("b");
        await Assert.That(upcastCell).IsNotSameReferenceAs(sinkCellSink);
    }

    // Covariance is only for reference types. Thus, a cell of int is not an ICell<object>, and the
    // compiler does not let Upcast take it as one.
    [Test]
    public async Task ACellOfAValueTypeIsNotACovariantCellOfObject()
    {
        await Assert.That(typeof(ICell<object>).IsAssignableFrom(typeof(Cell<string>))).IsTrue();
        await Assert.That(typeof(ICell<object>).IsAssignableFrom(typeof(Cell<int>))).IsFalse();
        await Assert.That(typeof(IStream<object>).IsAssignableFrom(typeof(StreamSink<string>))).IsTrue();
        await Assert.That(typeof(IBehavior<object>).IsAssignableFrom(typeof(BehaviorSink<string>))).IsTrue();
    }

    [Test]
    public async Task UpcastOfNullThrowsArgumentNullException()
    {
        ArgumentNullException? cellException =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => ((ICell<object>)null!).Upcast()).ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? streamException =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => ((IStream<object>)null!).Upcast()).ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? behaviorException =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => ((IBehavior<object>)null!).Upcast()).ThrowsExactly<ArgumentNullException>();

        await Assert.That(cellException?.ParamName).IsEqualTo("cell");
        await Assert.That(streamException?.ParamName).IsEqualTo("stream");
        await Assert.That(behaviorException?.ParamName).IsEqualTo("behavior");
    }

    [Test]
    public async Task UpcastOfAnotherImplementationThrowsArgumentException()
    {
        ArgumentException? e =
            await Assert.That(static () => new OtherCell().Upcast<object>()).ThrowsExactly<ArgumentException>();

        await Assert.That(e?.ParamName).IsEqualTo("cell");
    }

    private sealed class OtherCell : ICell<string>;
}
