using System;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers what a lazy sample gives after the transaction that took it failed.
///     A <see cref="Lazy{T}" /> kept the first value it gave. Thus, a transaction
///     that failed after the sample phase left that value in each cell that
///     started from it.
/// </summary>
public sealed class LazySampleTests
{
    // A hold whose initial value throws fails the transaction in its sample phase. The captures
    // and the forces that the code registered before it ran first. That is the failure that a
    // Lazy did not take back: the captures ran, and the code stored the values that they gave.
    private static void FailInTheSamplePhase() =>
        Stream.Never<int>()
            .HoldLazy(LazySample.Defer<int>(static () => throw new InvalidOperationException("from the sample phase")));

    // A read in the body forces the sample, and the sample keeps the value. The sample phase of the
    // transaction then does not read the sample again. A pure function gives the same value at a
    // second run, thus only a count of the runs shows a second read. The projection of a collection
    // view makes a mapped sample whose function has an effect.
    [Test]
    public async Task TheSamplePhaseDoesNotRunTheFunctionOfAMappedSampleThatTheBodyForced()
    {
        CellSink<int> sourceCellSink = Cell.CreateSink(1);
        int runs = 0;

        (Cell<int> HeldCell, int Read) made =
            Transaction.Run(() =>
            {
                LazySample<int> sample =
                    sourceCellSink.SampleLazyMappedImpl(value =>
                    {
                        runs++;
                        return value * 10;
                    });

                Cell<int> heldCell = Stream.Never<int>().HoldLazy(sample);
                return (HeldCell: heldCell, Read: heldCell.Sample());
            });

        await Assert.That(made.Read).IsEqualTo(10);
        await Assert.That(made.HeldCell.Sample()).IsEqualTo(10);
        await Assert.That(runs).IsEqualTo(1);
    }

    [Test]
    public async Task ASampleTakenInATransactionThatFailsAfterItsCaptureGivesTheCommittedValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        LazySample<int>? sample = null;
        LazySample<int>? mapped = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    sample = cellSink.SampleLazyImpl();
                    mapped = sample.MapImpl(static v => v * 10);
                    cellSink.Send(5);
                    FailInTheSamplePhase();
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(cellSink.Sample()).IsEqualTo(1);
        await Assert.That(sample?.Force()).IsEqualTo(1);
        await Assert.That(mapped?.Force()).IsEqualTo(10);
    }

    [Test]
    public async Task AHoldLazyMadeInATransactionThatFailsStartsFromTheCommittedValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        StreamSink<int> updatesStreamSink = Stream.CreateSink<int>();
        Cell<int>? heldCell = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    heldCell = updatesStreamSink.HoldLazy(cellSink.SampleLazy());
                    cellSink.Send(5);
                    FailInTheSamplePhase();
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(heldCell?.Sample()).IsEqualTo(1);

        updatesStreamSink.Send(7);

        await Assert.That(heldCell?.Sample()).IsEqualTo(7);
    }

    [Test]
    public async Task AnAccumLazyMadeInATransactionThatFailsStartsFromTheCommittedValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        StreamSink<int> additionsStreamSink = Stream.CreateSink<int>();
        Cell<int>? totalCell = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    totalCell =
                        additionsStreamSink.AccumLazy(initialState: cellSink.SampleLazy(), f: static (a, s) => s + a);

                    cellSink.Send(5);
                    FailInTheSamplePhase();
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(totalCell?.Sample()).IsEqualTo(1);

        additionsStreamSink.Send(2);

        await Assert.That(totalCell?.Sample()).IsEqualTo(3);
    }

    // A looped cell forces its sample when a read asks for its value. A read after the sample
    // phase gets the captured value, and the transaction can fail after that read. The
    // placeholder is the cell under test here, because that is the object that holds the sample.
    [Test]
    public async Task ALoopedCellReadInATransactionThatFailsStartsFromTheCommittedValue()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);
        LoopedCell<int>? placeholder = null;

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    (_, placeholder) = Cell.Loop<int>().WithCaptures(l => (Cell: cellSink, Captures: l));
                    cellSink.Send(5);

                    LoopedCell<int> placeholderNow = placeholder;
                    Stream.Never<int>().HoldLazy(LazySample.Defer(placeholderNow.Sample));
                    FailInTheSamplePhase();
                }))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(placeholder?.Sample()).IsEqualTo(1);
    }

    [Test]
    public async Task ASampleThatForcesItselfThrows()
    {
        LazySample<int>[] box = new LazySample<int>[1];
        box[0] = new LazySample<int>(transaction => box[0].Force(transaction));

        Exception? thrown = await Assert.That(box[0].Force).ThrowsExactly<InvalidOperationException>();

        await Assert.That(thrown?.Message)
            .IsEqualTo(
                "This lazy sample forces itself. The loop that it samples is not closed, or the initial value of a "
                + "cell reads that cell.");
    }
}
