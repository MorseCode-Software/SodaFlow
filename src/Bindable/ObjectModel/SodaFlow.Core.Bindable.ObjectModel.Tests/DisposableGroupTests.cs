using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests the group that disposes the objects of a view model. The tests cover
///     the sequence, a second disposal, an object that comes after the disposal, and
///     a disposal that throws.
/// </summary>
public sealed class DisposableGroupTests
{
    [Test]
    public async Task DisposesEachObjectOneTimeInTheSequenceOfTheAdds()
    {
        List<string> disposed = [];
        DisposableGroup group = new();

        _ = group.Add(new Recorder(name: "first", disposed: disposed));
        _ = group.Add(new Recorder(name: "second", disposed: disposed));
        _ = group.Add(new Recorder(name: "third", disposed: disposed));

        await Assert.That(disposed).IsEmpty();

        group.Dispose();
        group.Dispose();

        await Assert.That(disposed)
            .IsEquivalentTo(expected: ["first", "second", "third"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AddGivesBackTheObjectThatItTakes()
    {
        DisposableGroup group = new();
        CellSink<int> cellSink = Cell.CreateSink(1);

        IOneWayBindableValue<int> built = cellSink.ToOneWayImpl(scheduler: BindingScheduler.Immediate);
        IOneWayBindableValue<int> value = group.Add(built);
        int raised = 0;

        // A binding attaches a handler. The value follows its cell while it has one.
        value.PropertyChanged += (_, _) => raised++;
        cellSink.Send(2);

        group.Dispose();
        cellSink.Send(3);

        await Assert.That(value).IsSameReferenceAs(built);
        await Assert.That(raised).IsEqualTo(1).Because("the disposed value stops following its cell");
    }

    [Test]
    public async Task AnObjectAddedAfterTheDisposalIsDisposedAtOnce()
    {
        List<string> disposed = [];
        DisposableGroup group = new();

        group.Dispose();

        Recorder late = group.Add(new Recorder(name: "late", disposed: disposed));

        await Assert.That(late.Name).IsEqualTo("late");
        await Assert.That(disposed).IsEquivalentTo(expected: ["late"], ordering: CollectionOrdering.Matching);

        group.Dispose();

        await Assert.That(disposed.Count).IsEqualTo(1);
    }

    // A disposal that adds to the group runs while the group disposes. The group has let go of its
    // list, thus Add disposes the new object at once, and nothing waits.
    [Test]
    public async Task AnObjectThatADisposalAddsIsDisposedAtOnce()
    {
        List<string> disposed = [];
        DisposableGroup group = new();

        _ = group.Add(new Recorder(
            name: "first",
            disposed: disposed,
            // ReSharper disable once AccessToDisposedClosure - The add to the group during its disposal is what this test checks.
            onDispose: () => group.Add(new Recorder(name: "added during the disposal", disposed: disposed))));

        _ = group.Add(new Recorder(name: "second", disposed: disposed));

        group.Dispose();

        await Assert.That(disposed)
            .IsEquivalentTo(
                expected: ["first", "added during the disposal", "second"],
                ordering: CollectionOrdering.Matching);
    }

    // A disposal that waits for an add on a different thread. Dispose holds no lock while it
    // disposes, thus that add does not wait, and it disposes its object at once.
    [Test]
    public async Task ADisposalThatWaitsForAnAddOnADifferentThreadDoesNotDeadlock()
    {
        List<string> disposed = [];
        bool addReturned = false;
        DisposableGroup group = new();

        _ = group.Add(new Recorder(
            name: "first",
            disposed: disposed,
            onDispose: () =>
            {
                // ReSharper disable once AccessToDisposedClosure - The add to the group during its disposal is what this test checks.
                Thread adder = new(() => group.Add(new Recorder(name: "added by a different thread", disposed: disposed)))
                {
                    IsBackground = true
                };

                adder.Start();
                addReturned = adder.Join(TimeSpan.FromSeconds(5));
            }));

        group.Dispose();

        await Assert.That(addReturned).IsTrue().Because("the add of the different thread does not wait for the disposal");

        await Assert.That(disposed)
            .IsEquivalentTo(
                expected: ["first", "added by a different thread"],
                ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task OneThrowComesOutAfterTheOtherObjects()
    {
        List<string> disposed = [];
        InvalidOperationException failure = new("first");
        DisposableGroup group = new();

        _ = group.Add(new Recorder(name: "first", disposed: disposed, onDispose: () => throw failure));
        _ = group.Add(new Recorder(name: "second", disposed: disposed));

        Exception? thrown = Catch(group.Dispose);

        await Assert.That(thrown).IsSameReferenceAs(failure);
        await Assert.That(disposed).IsEquivalentTo(expected: ["first", "second"], ordering: CollectionOrdering.Matching);

        // The group is disposed, also after a throw.
        await Assert.That(Catch(group.Dispose)).IsNull();
    }

    [Test]
    public async Task TwoThrowsComeOutTogetherInTheSequenceOfTheObjects()
    {
        List<string> disposed = [];
        InvalidOperationException first = new("first");
        InvalidOperationException third = new("third");
        DisposableGroup group = new();

        _ = group.Add(new Recorder(name: "first", disposed: disposed, onDispose: () => throw first));
        _ = group.Add(new Recorder(name: "second", disposed: disposed));
        _ = group.Add(new Recorder(name: "third", disposed: disposed, onDispose: () => throw third));

        Exception? thrown = Catch(group.Dispose);

        await Assert.That(thrown).IsTypeOf<AggregateException>();

        // ReSharper disable once NullableWarningSuppressionIsUsed - The assertion before this one checks the type.
        await Assert.That(((AggregateException)thrown!).InnerExceptions)
            .IsEquivalentTo(expected: new Exception[] { first, third }, ordering: CollectionOrdering.Matching);

        await Assert.That(disposed)
            .IsEquivalentTo(expected: ["first", "second", "third"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task AddRefusesNull()
    {
        DisposableGroup group = new();

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(() => group.Add<IDisposable>(null!)).Throws<ArgumentNullException>();
    }

    // Threads add while a different thread disposes. Each object gets one disposal: from the group
    // when it got into the list, or from Add when it came after the disposal. In each round, the
    // disposal waits until the adders made half of their adds. Thus, adds come before and during the
    // disposal, and in many rounds also after it. Many small rounds give the race many chances.
    [Test]
    public async Task AnAddOnADifferentThreadFromTheDisposalDisposesEachObjectOneTime()
    {
        const int rounds = 300;
        const int threads = 4;
        const int perThread = 64;

        int notOnce = 0;

        for (int round = 0; round < rounds; round++)
        {
            DisposableGroup group = new();
            Counter[] counters = [.. Enumerable.Range(start: 0, count: threads * perThread).Select(static _ => new Counter())];
            int added = 0;
            using Barrier start = new(threads);

            Thread[] adders =
            [
                .. Enumerable.Range(start: 0, count: threads)
                    .Select(thread => new Thread(() =>
                    {
                        // ReSharper disable once AccessToDisposedClosure - The test joins each thread before the disposal of the barrier.
                        start.SignalAndWait();

                        for (int index = thread * perThread; index < (thread + 1) * perThread; index++)
                        {
                            // ReSharper disable once AccessToDisposedClosure - An add during and after the disposal is what this test checks.
                            _ = group.Add(counters[index]);

                            // ReSharper disable once AccessToModifiedClosure - The adders count their adds here, and the disposal waits for half of them.
                            _ = Interlocked.Increment(ref added);
                        }
                    }))
            ];

            foreach (Thread adder in adders)
            {
                adder.Start();
            }

            SpinWait spin = default;

            while (Volatile.Read(ref added) < threads * perThread / 2)
            {
                spin.SpinOnce();
            }

            group.Dispose();

            foreach (Thread adder in adders)
            {
                adder.Join();
            }

            notOnce += counters.Count(static counter => counter.Count != 1);
        }

        await Assert.That(notOnce).IsEqualTo(0);
    }

    private static Exception? Catch(Action action)
    {
        try
        {
            action();

            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    // ReSharper disable once ConvertToPrimaryConstructor - A primary constructor cannot satisfy the
    // settings of this solution here, as ActionDisposable in TestUtility says.
    private sealed class Recorder : IDisposable
    {
        private readonly List<string> disposed;
        private readonly Action? onDispose;

        public Recorder(string name, List<string> disposed, Action? onDispose = null)
        {
            this.Name = name;
            this.disposed = disposed;
            this.onDispose = onDispose;
        }

        internal string Name { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            this.disposed.Add(this.Name);
            this.onDispose?.Invoke();
        }
    }

    private sealed class Counter : IDisposable
    {
        private int count;

        internal int Count => Volatile.Read(ref this.count);

        /// <inheritdoc />
        public void Dispose() => Interlocked.Increment(ref this.count);
    }
}
