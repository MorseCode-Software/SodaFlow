using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests the read of a derived cell that nothing listens to. The read asks
///     each input for its version. A derived cell keeps the largest version of its
///     inputs while no version changes. See <see cref="BehaviorVersions" />.
/// </summary>
public sealed class VersionCacheTests
{
    // The limit of one read. A read that visits each layer one time takes less than a millisecond. A
    // read that walks each path to the source took more than 30 seconds for each of these shapes.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    // Each layer lifts the layer before it with itself.
    [Test]
    public async Task AReadOfLayersThatShareTheirInputVisitsEachLayerOneTime()
    {
        StrongBox<int> calls = new(0);
        CellSink<long> source = Cell.CreateSink(1L);
        Cell<long> x = source;

        for (int i = 0; i < 32; i++)
        {
            x = x.Lift(
                cell2: x,
                f: (a, b) =>
                {
                    Interlocked.Increment(ref calls.Value);

                    return a + b;
                });
        }

        Cell<long> last = x;

        // The first send unlinks each layer, because nothing listens.
        source.Send(2);
        source.Send(3);
        calls.Value = 0;

        (long first, TimeSpan firstTime) = Read(last);
        int callsOfTheFirstRead = calls.Value;
        (long second, TimeSpan secondTime) = Read(last);

        await Assert.That(first).IsEqualTo(3L << 32);
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(callsOfTheFirstRead).IsEqualTo(32);
        await Assert.That(calls.Value).IsEqualTo(32);
        await Assert.That(firstTime).IsLessThan(Limit);
        await Assert.That(secondTime).IsLessThan(Limit);
    }

    // Each layer lifts the two layers before it.
    [Test]
    public async Task AReadOfLayersThatShareTwoInputsVisitsEachLayerOneTime()
    {
        CellSink<long> source = Cell.CreateSink(1L);
        Cell<long> previous = source;
        Cell<long> x = source.Map(static v => v);

        for (int i = 0; i < 46; i++)
        {
            Cell<long> next = previous.Lift(cell2: x, f: static (a, b) => a + b);
            previous = x;
            x = next;
        }

        Cell<long> last = x;

        source.Send(2);
        source.Send(3);

        (long first, TimeSpan firstTime) = Read(last);
        (long second, TimeSpan secondTime) = Read(last);

        await Assert.That(second).IsEqualTo(first);
        await Assert.That(firstTime).IsLessThan(Limit);
        await Assert.That(secondTime).IsLessThan(Limit);
    }

    // A send changes a version, thus the next read gets the new value.
    [Test]
    public async Task AReadAfterASendGetsTheNewValue()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> doubled = source.Map(static v => v * 2);
        Cell<int> sum = doubled.Lift(cell2: source, f: static (a, b) => a + b);

        source.Send(2);
        int before = sum.Sample();
        source.Send(5);
        int after = sum.Sample();

        await Assert.That(before).IsEqualTo(6);
        await Assert.That(after).IsEqualTo(15);
    }

    // A switch reads the version of the cell that it selects. A send to that cell, and a change of
    // the selection, each change what the next read gets.
    [Test]
    public async Task AReadOfASwitchGetsEachChangeOfItsSelection()
    {
        CellSink<int> a = Cell.CreateSink(1);
        CellSink<int> b = Cell.CreateSink(10);
        CellSink<Cell<int>> selected = Cell.CreateSink<Cell<int>>(a);
        Cell<int> doubled = selected.SwitchC().Map(static v => v * 2);

        a.Send(2);
        int first = doubled.Sample();
        a.Send(3);
        int afterASendToTheSelection = doubled.Sample();
        selected.Send(b);
        int afterANewSelection = doubled.Sample();
        b.Send(20);
        int afterASendToTheNewSelection = doubled.Sample();

        await Assert.That(first).IsEqualTo(4);
        await Assert.That(afterASendToTheSelection).IsEqualTo(6);
        await Assert.That(afterANewSelection).IsEqualTo(20);
        await Assert.That(afterASendToTheNewSelection).IsEqualTo(40);
    }

    // A looped cell gets its value when the loop closes.
    [Test]
    public async Task AReadOfAMapOfALoopedCellGetsTheValueOfItsDefinition()
    {
        CellSink<int> source = Cell.CreateSink(1);

        (_, Cell<int> doubled) =
            Cell.Loop<int>().WithCaptures(loop => (Cell: source, Captures: loop.Map(static v => v * 2)));

        source.Send(2);
        int first = doubled.Sample();
        source.Send(3);
        int second = doubled.Sample();

        await Assert.That(first).IsEqualTo(4);
        await Assert.That(second).IsEqualTo(6);
    }

    // A hold with a lazy first value gets that value at the first read, and a send after that
    // changes it.
    [Test]
    public async Task AReadOfAMapOfALazyHoldGetsEachValue()
    {
        CellSink<int> source = Cell.CreateSink(1);
        StreamSink<int> sends = Stream.CreateSink<int>();

        Cell<int> doubled =
            Transaction.Run(() => sends.HoldLazy(source.SampleLazy()).Map(static v => v * 2));

        sends.Send(5);
        int first = doubled.Sample();
        sends.Send(7);
        int second = doubled.Sample();

        await Assert.That(first).IsEqualTo(10);
        await Assert.That(second).IsEqualTo(14);
    }

    // A transaction that fails discards its update. A read in that transaction got the update, and a
    // read after it gets the value from before the transaction.
    [Test]
    public async Task AReadAfterATransactionThatFailedGetsTheCommittedValue()
    {
        CellSink<int> source = Cell.CreateSink(1);
        Cell<int> doubled = source.Map(static v => v * 2);

        source.Send(2);
        int before = doubled.Sample();

        await Assert.That(() =>
                Transaction.RunVoid(() =>
                {
                    source.Send(9);
                    _ = doubled.Sample();

                    throw new InvalidOperationException("fail");
                }))
            .ThrowsExactly<InvalidOperationException>();

        int after = doubled.Sample();

        await Assert.That(before).IsEqualTo(4);
        await Assert.That(after).IsEqualTo(4);
    }

    private static (long Value, TimeSpan Time) Read(Cell<long> cell)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        long value = cell.Sample();

        return (value, stopwatch.Elapsed);
    }
}
