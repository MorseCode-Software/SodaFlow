using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

/// <summary>
///     Covers the public surface of <see cref="LazySample{T}" />. Only SodaFlow
///     reads a sample, thus each test reads one through a constant cell.
/// </summary>
public sealed class LazySampleTests
{
    private static T Read<T>(LazySample<T> sample) => Cell.ConstantLazy(sample).Sample();

    // A lazy sample gives the committed value, as Sample does. Thus, a send after the sample in the
    // same transaction does not change the value, for a behavior as for a cell.
    [Test]
    public async Task SampleLazyOfABehaviorGivesTheCommittedValue()
    {
        BehaviorSink<int> behaviorSink = Behavior.CreateSink(1);
        CellSink<int> cellSink = Cell.CreateSink(1);

        (LazySample<int> FromBehavior, LazySample<int> FromCell) samples =
            Transaction.Run(() =>
            {
                (LazySample<int> FromBehavior, LazySample<int> FromCell) taken =
                    (FromBehavior: behaviorSink.SampleLazy(), FromCell: cellSink.SampleLazy());

                behaviorSink.Send(2);
                cellSink.Send(2);
                return taken;
            });

        await Assert.That(Read(samples.FromBehavior)).IsEqualTo(1);
        await Assert.That(Read(samples.FromCell)).IsEqualTo(1);
    }

    // HoldLazy starts from the value that Hold starts from with Sample, before and after a send in
    // the transaction. A listener of each cell gets the same values.
    [Test]
    public async Task AHoldLazyStartsFromTheValueOfAHoldOfSample()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        List<string> seen = [];

        (Cell<int> LazyBeforeCell, Cell<int> PlainBeforeCell, Cell<int> LazyAfterCell, Cell<int> PlainAfterCell,
            IListener Listener) made =
                Transaction.Run(() =>
                {
                    Stream<int> updatesStream = sourceCellSink.Updates();
                    Cell<int> lazyBeforeCell = updatesStream.HoldLazy(sourceCellSink.SampleLazy());
                    Cell<int> plainBeforeCell = updatesStream.Hold(sourceCellSink.Sample());

                    IListener listener =
                        Listener.Append(
                            listener1: lazyBeforeCell.Listen(v => seen.Add($"lazy before {v}")),
                            listener2: plainBeforeCell.Listen(v => seen.Add($"plain before {v}")));

                    sourceCellSink.Send(2);

                    Cell<int> lazyAfterCell = Stream.Never<int>().HoldLazy(sourceCellSink.SampleLazy());
                    Cell<int> plainAfterCell = Stream.Never<int>().Hold(sourceCellSink.Sample());

                    return (LazyBeforeCell: lazyBeforeCell, PlainBeforeCell: plainBeforeCell,
                        LazyAfterCell: lazyAfterCell, PlainAfterCell: plainAfterCell, Listener: listener);
                });

        made.Listener.Dispose();

        await Assert.That(made.LazyBeforeCell.Sample()).IsEqualTo(made.PlainBeforeCell.Sample());
        await Assert.That(made.LazyAfterCell.Sample()).IsEqualTo(made.PlainAfterCell.Sample());
        await Assert.That(made.LazyAfterCell.Sample()).IsEqualTo(1);

        await Assert.That(seen).IsEquivalentTo(expected: ["lazy before 2", "plain before 2"]);
    }

    // A map built in the transaction of a send to its cell starts from the function of the committed
    // value. A hold of the map of the updates starts from the same value. A snapshot in that
    // transaction reads that value. The send then comes as an update, and each cell holds the new
    // value.
    [Test]
    public async Task AMapBuiltInTheTransactionOfASendStartsAsAHold()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        StreamSink<int> triggerStreamSink = Stream.CreateSink<int>();
        List<string> seen = [];

        (Cell<int> MappedCell, Cell<int> HeldCell, IListener Listener) made =
            Transaction.Run(() =>
            {
                sourceCellSink.Send(2);
                triggerStreamSink.Send(0);

                Cell<int> mappedCell = sourceCellSink.Map(static v => v * 10);

                Cell<int> heldCell =
                    sourceCellSink.Updates().Map(static v => v * 10).Hold(sourceCellSink.Sample() * 10);

                IListener listener =
                    Listener.Append(
                        listener1: triggerStreamSink.Snapshot(mappedCell)
                            .Listen(v => seen.Add($"map {v}")),
                        listener2: triggerStreamSink.Snapshot(heldCell)
                            .Listen(v => seen.Add($"hold {v}")));

                return (MappedCell: mappedCell, HeldCell: heldCell, Listener: listener);
            });

        made.Listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: ["map 10", "hold 10"]);
        await Assert.That(made.MappedCell.Sample()).IsEqualTo(20);
        await Assert.That(made.HeldCell.Sample()).IsEqualTo(20);
    }

    // The listener reads the first cell, and that read fixes the value of the sample. The send after
    // it does not change the value. Thus, the two cells that start from the sample agree.
    [Test]
    public async Task EachCellThatStartsFromASampleThatAListenerReadGetsTheSameValue()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        List<int> seen = [];

        (Cell<int> FirstCell, Cell<int> SecondCell, IListener Listener) made =
            Transaction.Run(() =>
            {
                LazySample<int> lazy = sourceCellSink.SampleLazy();
                Cell<int> firstCell = Stream.Never<int>().HoldLazy(lazy);
                Cell<int> secondCell = Stream.Never<int>().HoldLazy(lazy);
                IListener listener = firstCell.Listen(seen.Add);
                sourceCellSink.Send(2);
                return (FirstCell: firstCell, SecondCell: secondCell, Listener: listener);
            });

        made.Listener.Dispose();

        await Assert.That(seen).IsEquivalentTo(expected: [1]);
        await Assert.That(made.FirstCell.Sample()).IsEqualTo(1);
        await Assert.That(made.SecondCell.Sample()).IsEqualTo(1);
    }

    // A read of a cell in the body of the transaction fixes the value of the sample, as a listener
    // does.
    [Test]
    public async Task EachCellThatStartsFromASampleThatTheBodyReadGetsTheSameValue()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);

        (Cell<int> FirstCell, Cell<int> SecondCell, int Read) made =
            Transaction.Run(() =>
            {
                LazySample<int> lazy = sourceCellSink.SampleLazy();
                Cell<int> firstCell = Stream.Never<int>().HoldLazy(lazy);
                Cell<int> secondCell = Stream.Never<int>().HoldLazy(lazy);
                int read = firstCell.Sample();
                sourceCellSink.Send(2);
                return (FirstCell: firstCell, SecondCell: secondCell, Read: read);
            });

        await Assert.That(made.Read).IsEqualTo(1);
        await Assert.That(made.FirstCell.Sample()).IsEqualTo(1);
        await Assert.That(made.SecondCell.Sample()).IsEqualTo(1);
    }

    [Test]
    public async Task DeferGivesTheValueOfItsFunction() =>
        await Assert.That(Read(LazySample.Defer(static () => 3))).IsEqualTo(3);

    [Test]
    public async Task MapTransformsTheValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(2);

        await Assert.That(Read(cellSink.SampleLazy().Map(static v => v * 10))).IsEqualTo(20);
    }

    [Test]
    public async Task LiftCombinesTwoToEightSamples()
    {
        LazySample<int> one = LazySample.Defer(static () => 1);
        LazySample<int> two = Cell.Constant(2).SampleLazy();
        LazySample<int> three = LazySample.Defer(static () => 3);
        LazySample<int> four = Cell.Constant(4).SampleLazy();
        LazySample<int> five = LazySample.Defer(static () => 5);
        LazySample<int> six = Cell.Constant(6).SampleLazy();
        LazySample<int> seven = LazySample.Defer(static () => 7);
        LazySample<int> eight = Cell.Constant(8).SampleLazy();

        await Assert.That(Read(one.Lift(sample2: two, f: static (a, b) => a + b))).IsEqualTo(3);

        await Assert.That(Read(one.Lift(sample2: two, sample3: three, f: static (a, b, c) => a + b + c)))
            .IsEqualTo(6);

        await Assert.That(
                Read(one.Lift(sample2: two, sample3: three, sample4: four, f: static (a, b, c, d) => a + b + c + d)))
            .IsEqualTo(10);

        await Assert.That(
                Read(
                    one.Lift(
                        sample2: two,
                        sample3: three,
                        sample4: four,
                        sample5: five,
                        f: static (a, b, c, d, e) => a + b + c + d + e)))
            .IsEqualTo(15);

        await Assert.That(
                Read(
                    one.Lift(
                        sample2: two,
                        sample3: three,
                        sample4: four,
                        sample5: five,
                        sample6: six,
                        f: static (a, b, c, d, e, f) => a + b + c + d + e + f)))
            .IsEqualTo(21);

        await Assert.That(
                Read(
                    one.Lift(
                        sample2: two,
                        sample3: three,
                        sample4: four,
                        sample5: five,
                        sample6: six,
                        sample7: seven,
                        f: static (a, b, c, d, e, f, g) => a + b + c + d + e + f + g)))
            .IsEqualTo(28);

        await Assert.That(
                Read(
                    one.Lift(
                        sample2: two,
                        sample3: three,
                        sample4: four,
                        sample5: five,
                        sample6: six,
                        sample7: seven,
                        sample8: eight,
                        f: static (a, b, c, d, e, f, g, h) => a + b + c + d + e + f + g + h)))
            .IsEqualTo(36);
    }

    [Test]
    public async Task EachMemberRejectsANullFunction()
    {
        LazySample<int> sample = LazySample.Defer(static () => 1);

        // ReSharper disable NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => LazySample.Defer<int>(null!)).ThrowsExactly<ArgumentNullException>();
        await Assert.That(() => sample.Map<int, int>(null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(() => sample.Lift<int, int, int>(sample2: sample, f: null!))
            .ThrowsExactly<ArgumentNullException>();
        // ReSharper restore NullableWarningSuppressionIsUsed
    }
}
