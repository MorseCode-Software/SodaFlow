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

    // Each cell starts from the value of the source at the build, as the hold of Sample does. The
    // transaction that built the cells fails, and the source changes before the first read of each
    // cell.
    [Test]
    public async Task EachLazyFormThatAFailedTransactionBuiltStartsFromTheValueAtTheBuild()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> collected = [];
        Cell<int>? plainCell = null;
        Cell<int>? heldCell = null;
        Cell<int>? mappedCell = null;
        Cell<int>? constantCell = null;
        Cell<int>? loopCell = null;
        Cell<int>? accumCell = null;
        IListener? listener = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    plainCell = streamSink.Hold(sourceCellSink.Sample());
                    heldCell = streamSink.HoldLazy(sourceCellSink.SampleLazy());
                    mappedCell = streamSink.HoldLazy(sourceCellSink.SampleLazy().Map(static v => v * 2));
                    constantCell = Cell.ConstantLazy(sourceCellSink.SampleLazy());

                    loopCell = Cell.Loop<int>()
                        .WithoutCaptures(loopedCell =>
                            streamSink.Snapshot(cell: loopedCell, f: static (a, v) => a + v)
                                .HoldLazy(sourceCellSink.SampleLazy()));

                    accumCell =
                        streamSink.AccumLazy(initialState: sourceCellSink.SampleLazy(), f: static (a, s) => s + a);

                    listener = streamSink
                        .CollectLazy(initialState: sourceCellSink.SampleLazy(), f: static (a, s) => (s, s + a))
                        .Listen(collected.Add);

                    throw new FormatException("body");
                }))
            .ThrowsExactly<FormatException>();

        sourceCellSink.Send(10);

        await Assert.That(plainCell?.Sample()).IsEqualTo(1);
        await Assert.That(heldCell?.Sample()).IsEqualTo(1);
        await Assert.That(mappedCell?.Sample()).IsEqualTo(2);
        await Assert.That(constantCell?.Sample()).IsEqualTo(1);
        await Assert.That(loopCell?.Sample()).IsEqualTo(1);

        streamSink.Send(100);
        listener?.Dispose();

        await Assert.That(accumCell?.Sample()).IsEqualTo(101);
        await Assert.That(collected).IsEquivalentTo(expected: [1]);
    }

    // The first hold throws in the sample phase. The sample of the second hold comes after it, thus
    // the sample phase does not read that sample.
    [Test]
    public async Task ACellWhoseSampleIsAfterAThrowInTheSamplePhaseStartsFromTheValueAtTheBuild()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        Cell<int>? heldCell = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    _ = Stream.Never<int>()
                        .HoldLazy(LazySample.Defer<int>(static () => throw new FormatException("sample phase")));

                    heldCell = Stream.Never<int>().HoldLazy(sourceCellSink.SampleLazy());
                }))
            .ThrowsExactly<FormatException>()
            .WithMessage("sample phase");

        sourceCellSink.Send(10);

        await Assert.That(heldCell?.Sample()).IsEqualTo(1);
    }

    // A loop that the failed body did not define has no value, and no later code can define it.
    // Thus, the caller gets only the exception of the body, and a read of the cell throws.
    [Test]
    public async Task ACellThatStartsFromALoopThatAFailedBodyDidNotDefineHasNoValue()
    {
        Cell<int>? heldCell = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                    Cell.Loop<int>()
                        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed - The body throws before the loop has a value.
                        .WithoutCaptures(loopedCell =>
                        {
                            heldCell = Stream.Never<int>().HoldLazy(loopedCell.SampleLazy());

                            throw new FormatException("body");
                        })))
            .ThrowsExactly<FormatException>()
            .WithMessage("body");

        await Assert.That(() => heldCell?.Sample())
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(
                "LoopedCell was sampled before it was looped. Inside the loop, use SampleLazy, which gives the value "
                + "after the loop closes.");
    }

    // The body fails before the sample phase. The read of the sample after the failure throws for a
    // different cause, and the caller gets that exception after the exception of the body.
    [Test]
    public async Task AReadAfterAFailedBodyThatThrowsGivesItsExceptionAfterTheBody()
    {
        Exception? thrown = null;

        try
        {
            Transaction.RunVoid(static () =>
            {
                Cell<int> mappedCell =
                    Cell.Constant(0).Map(static int (_) => throw new InvalidOperationException("function"));

                _ = Stream.Never<int>().HoldLazy(mappedCell.SampleLazy());

                throw new FormatException("body");
            });
        }
        catch (Exception e)
        {
            thrown = e;
        }

        await Assert.That(thrown).IsTypeOf<AggregateException>();
        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion above checks it.
        AggregateException aggregate = (AggregateException)thrown!;
        await Assert.That(aggregate.InnerExceptions.Count).IsEqualTo(2);
        await Assert.That(aggregate.InnerExceptions[0]).IsTypeOf<FormatException>();
        await Assert.That(aggregate.InnerExceptions[0].Message).IsEqualTo("body");
        await Assert.That(aggregate.InnerExceptions[1]).IsTypeOf<InvalidOperationException>();
        await Assert.That(aggregate.InnerExceptions[1].Message).IsEqualTo("function");
    }

    // The map comes first in the sample phase, and its function throws. The sample of the map comes
    // after it, and a read of it throws the same exception. The caller gets that exception one time.
    [Test]
    public async Task ASampleOfAMapWhoseFunctionThrowsInTheSamplePhaseGivesOnlyThatException() =>
        await Assert.That(static () =>
                Transaction.RunVoid(static () =>
                    _ = Stream.Never<int>()
                        .HoldLazy(
                            Cell.Constant(0)
                                .Map(static int (_) => throw new InvalidOperationException("function"))
                                .SampleLazy())))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("function");

    // The body reads the cell, and the read of its sample throws. That throw fails the transaction,
    // and the sample does not give it again after the failure.
    [Test]
    public async Task ABodyThatAReadOfASampleFailedGivesOnlyThatException() =>
        await Assert.That(static () =>
                Transaction.RunVoid(static () =>
                {
                    Cell<int> mappedCell =
                        Cell.Constant(0).Map(static int (_) => throw new InvalidOperationException("function"));

                    _ = Stream.Never<int>().HoldLazy(mappedCell.SampleLazy()).Sample();
                }))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage("function");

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
