using System;
using System.Collections.Generic;
using System.Linq;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using JetBrains.Annotations;
using SodaFlow.Collections;

namespace SodaFlow.Benchmarks;

/// <summary>
///     What a change of one list costs when several <c>OrElseStreams</c> or
///     <c>MergeStreams</c> merge the streams of that list.
/// </summary>
/// <remarks>
///     <para>
///         Each merge links its new list in the same transaction. A link after a
///         merge can throw, and the merge then links its previous list again.
///         These figures show if several merges in one transaction cost more for
///         each merge than one merge costs. <see cref="MergeStreamsBenchmarks" />
///         has one merge in each transaction.
///     </para>
/// </remarks>
[MemoryDiagnoser]
[SimpleJob(RuntimeMoniker.Net472)]
[SimpleJob(RuntimeMoniker.Net10_0)]
// Not sealed, and not private to this file: BenchmarkDotNet derives from this and finds it by
// reflection. See BindableValueBenchmarks.
// ReSharper disable once ClassCanBeSealed.Global
// ReSharper disable once MemberCanBeFileLocal
public class SeveralMergesBenchmarks
{
    /// <summary>The method that merges the streams of the rows.</summary>
    public enum Method
    {
        /// <summary><c>OrElseStreams</c>.</summary>
        OrElseStreams,

        /// <summary><c>MergeStreams</c>.</summary>
        MergeStreams
    }

    // Populated fully in the setup. Built small here, thus the field never has to be nullable.
    private Shape shape = new(method: Method.OrElseStreams, rowCount: 1, mergeCount: 1);

    private bool movedToTheFront;

    /// <summary>The number of rows.</summary>
    [Params(10, 1_000)]
    public int RowCount { get; [UsedImplicitly] set; }

    /// <summary>The number of merges of the list.</summary>
    [Params(1, 4)]
    public int MergeCount { get; [UsedImplicitly] set; }

    /// <summary>The method that merges the streams of the rows.</summary>
    [Params(Method.OrElseStreams, Method.MergeStreams)]
    public Method Merging { get; [UsedImplicitly] set; }

    /// <summary>Stands the shape up.</summary>
    [GlobalSetup]
    public void Setup() =>
        this.shape = new Shape(method: this.Merging, rowCount: this.RowCount, mergeCount: this.MergeCount);

    /// <summary>Disposes the shape.</summary>
    [GlobalCleanup]
    public void Cleanup() => this.shape.Dispose();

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

    private sealed class Shape : IDisposable
    {
        private readonly StreamSink<CollectionEdit<int, int, int>> edits;
        private readonly int edited;
        private readonly List<IListener> listeners = [];
        private readonly MappedItems<Row> rows;
        private bool present = true;

        internal Shape(Method method, int rowCount, int mergeCount)
        {
            this.edits = Stream.CreateSink<CollectionEdit<int, int, int>>();
            this.edited = rowCount / 2;
            StreamSink<int>[] sinksOfTheKeys = new StreamSink<int>[rowCount];

            for (int key = 0; key < rowCount; key++)
            {
                sinksOfTheKeys[key] = Stream.CreateSink<int>();
            }

            ReactiveCollection<int, int, int> collection =
                ReactiveCollection<int, int, int>.Create(
                    keySelector: static identity => identity,
                    initialItems: [.. Enumerable.Range(start: 0, count: rowCount).Select(static key => Item(key))],
                    this.edits);

            this.rows =
                collection
                    .SortBy(static (_, score) => score)
                    .Map(key => new Row(sinksOfTheKeys[key]));

            for (int merge = 0; merge < mergeCount; merge++)
            {
                this.listeners.Add(
                    method == Method.MergeStreams
                        ? this.rows.ItemsCell.MergeStreams(static row => row.Events).Listen(Ignore)
                        : this.rows.ItemsCell.OrElseStreams(static row => row.Events).Listen(Ignore));
            }
        }

        public void Dispose()
        {
            foreach (IListener listener in this.listeners)
            {
                listener.Dispose();
            }

            this.rows.Dispose();
        }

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

        private static Item<int, int> Item(int key) => new(identity: key, state: key);

        private static void Ignore<T>(T fired)
        {
        }

        private int ScoreOfTheEditedKey(int _) => this.edited;
    }

    private sealed class Row(in StreamSink<int> events)
    {
        internal StreamSink<int> Events { get; } = events;
    }
}
