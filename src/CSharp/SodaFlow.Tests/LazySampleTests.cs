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

    // A lazy sample that nothing reads in its transaction gives the value at the end of that
    // transaction. Thus, a send after the sample in the same transaction changes the value, for a
    // behavior as for a cell.
    [Test]
    public async Task SampleLazyOfABehaviorGivesTheValueAtTheEndOfTheTransaction()
    {
        BehaviorSink<int> behavior = Behavior.CreateSink(1);
        CellSink<int> cell = Cell.CreateSink(1);

        (LazySample<int> FromBehavior, LazySample<int> FromCell) samples =
            Transaction.Run(() =>
            {
                (LazySample<int> FromBehavior, LazySample<int> FromCell) taken =
                    (FromBehavior: behavior.SampleLazy(), FromCell: cell.SampleLazy());

                behavior.Send(2);
                cell.Send(2);
                return taken;
            });

        await Assert.That(Read(samples.FromBehavior)).IsEqualTo(2);
        await Assert.That(Read(samples.FromCell)).IsEqualTo(2);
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
        CellSink<int> cell = Cell.CreateSink(2);

        await Assert.That(Read(cell.SampleLazy().Map(static v => v * 10))).IsEqualTo(20);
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
