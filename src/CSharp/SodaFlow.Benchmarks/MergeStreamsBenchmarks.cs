using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What <c>OrElseStreams</c> and <c>MergeStreams</c> cost against the idioms that
///     give the same values. The idiom of <c>OrElseStreams</c> is the switch of an
///     <c>OrElse</c>, <c>items.Map(list => list.Select(selector).OrElse()).SwitchS()</c>.
///     The idiom of <c>MergeStreams</c> maps each stream to a collection of one value,
///     and is the switch of a <c>Merge</c> with a concatenation.
/// </summary>
/// <remarks>
///     <para>
///         A page of rows sorted by score. Each row has a stream sink of its own.
///         The arm <see cref="Arm.None" /> listens to the list of rows and merges
///         nothing. Thus, the cost of each method or idiom is its arm minus that
///         arm.
///     </para>
///     <para>
///         The edits are the steady state. The first change of the list after the
///         build costs more, because the collections of the merge grow to their
///         size.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class MergeStreamsBenchmarks
{
    /// <summary>What listens to the rows.</summary>
    public enum Arm
    {
        /// <summary>A listener of the list of rows, and no merge.</summary>
        None,

        /// <summary>A listener of <c>OrElseStreams</c>.</summary>
        OrElseStreams,

        /// <summary>A listener of the switch of an <c>OrElse</c>.</summary>
        SwitchOfAnOrElse,

        /// <summary>A listener of <c>MergeStreams</c>.</summary>
        MergeStreams,

        /// <summary>A listener of the switch of a <c>Merge</c> with a concatenation.</summary>
        SwitchOfAMerge
    }

    // Populated fully in the setup. Built small here, thus the field never has to be nullable.
    private Shape shape = Shape.Build(arm: Arm.None, rowCount: 1);

    private bool movedToTheFront;
    private int value;

    /// <summary>The number of rows.</summary>
    [Params(10, 100, 1_000)]
    public int RowCount { get; [UsedImplicitly] set; }

    /// <summary>What listens to the rows.</summary>
    [Params(Arm.None, Arm.OrElseStreams, Arm.SwitchOfAnOrElse, Arm.MergeStreams, Arm.SwitchOfAMerge)]
    public Arm Listening { get; [UsedImplicitly] set; }

    /// <summary>Stands the shape up.</summary>
    [GlobalSetup]
    public void Setup() => this.shape = Shape.Build(arm: this.Listening, rowCount: this.RowCount);

    /// <summary>Disposes the shape.</summary>
    [GlobalCleanup]
    public void Cleanup() => this.shape.Dispose();

    /// <summary>Builds the rows and the listener, and disposes them.</summary>
    [Benchmark]
    public void BuildAndFirstListen()
    {
        using Shape built = Shape.Build(arm: this.Listening, rowCount: this.RowCount);
    }

    /// <summary>One row in the middle of the page leaves, or comes back.</summary>
    [Benchmark]
    public void OneRowLeavesOrComes() => this.shape.LeaveOrCome();

    /// <summary>One row in the middle of the page moves to the front, or back.</summary>
    [Benchmark]
    public void OneRowMoves()
    {
        this.movedToTheFront = !this.movedToTheFront;
        this.shape.Move(this.movedToTheFront);
    }

    /// <summary>The stream of one row fires.</summary>
    [Benchmark]
    public void OneFiring() => this.shape.Fire(++this.value);

    private sealed class Shape : IDisposable
    {
        private readonly StreamSink<CollectionEdit<int, int, int>> edits;
        private readonly int edited;
        private readonly IListener listener;
        private readonly MappedItems<Row> rows;
        private readonly StreamSink<int>[] sinks;
        private bool present = true;

        private Shape(Arm arm, int rowCount)
        {
            this.edits = Stream.CreateSink<CollectionEdit<int, int, int>>();
            this.edited = rowCount / 2;
            StreamSink<int>[] sinksOfTheKeys = new StreamSink<int>[rowCount];

            for (int key = 0; key < rowCount; key++)
            {
                sinksOfTheKeys[key] = Stream.CreateSink<int>();
            }

            this.sinks = sinksOfTheKeys;

            ReactiveCollection<int, int, int> collection =
                ReactiveCollection<int, int, int>.Create(
                    keySelector: static identity => identity,
                    initialItems: [.. Enumerable.Range(start: 0, count: rowCount).Select(static key => Item(key))],
                    this.edits);

            this.rows =
                collection
                    .SortBy(static (_, score) => score)
                    .Map(key => new Row(sinksOfTheKeys[key]));

            this.listener = arm switch
            {
                Arm.OrElseStreams => this.rows.ItemsCell.OrElseStreams(static row => row.Events).Listen(Ignore),
                Arm.SwitchOfAnOrElse => this.rows.ItemsCell
                    .Map(static items => items.Select(static Stream<int> (row) => row.Events).OrElse())
                    .SwitchS()
                    .Listen(Ignore),
                Arm.MergeStreams => this.rows.ItemsCell.MergeStreams(static row => row.Events).Listen(Ignore),
                Arm.SwitchOfAMerge => this.rows.ItemsCell
                    .Map(static items => items
                        .Select(static row => row.Events.Map(static IReadOnlyCollection<int> (fired) => [fired]))
                        .Merge(static IReadOnlyCollection<int> (left, right) => [.. left, .. right]))
                    .SwitchS()
                    .Listen(Ignore),
                _ => this.rows.ItemsCell.Listen(Ignore)
            };
        }

        public void Dispose()
        {
            this.listener.Dispose();
            this.rows.Dispose();
        }

        internal static Shape Build(Arm arm, int rowCount) => new(arm: arm, rowCount: rowCount);

        internal void LeaveOrCome()
        {
            this.edits.Send(
                this.present
                    ? CollectionEdit<int, int, int>.Remove(this.edited)
                    : CollectionEdit<int, int, int>.Add(Item(this.edited)));

            this.present = !this.present;
        }

        internal void Move(bool toTheFront) =>
            this.edits.Send(
                CollectionEdit<int, int, int>.Update(
                    key: this.edited,
                    transform: toTheFront ? static _ => -1 : this.ScoreOfTheEditedKey));

        internal void Fire(int fired) => this.sinks[0].Send(fired);

        private static Item<int, int> Item(int key) => new(identity: key, state: key);

        private static void Ignore<T>(T fired)
        {
        }

        private int ScoreOfTheEditedKey(int _) => this.edited;
    }

    private sealed class Row(StreamSink<int> events)
    {
        internal StreamSink<int> Events { get; } = events;
    }
}
