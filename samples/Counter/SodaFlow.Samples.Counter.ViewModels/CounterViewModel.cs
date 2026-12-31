using System;
using System.Globalization;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Functional;

namespace SodaFlow.Samples.Counter.ViewModels;

/// <summary>
///     A counter, in approximately twenty lines of graph.
/// </summary>
/// <remarks>
///     <para>
///         See the code that is not here. There is no <c>count</c> field, no
///         <c>OnPropertyChanged("Count")</c>, and no code that must remember to
///         examine the enabled state of Reset again. The count is a fold across a
///         stream of edits, the label is a function of the count, and the enabled
///         state of Reset is a second function of the count. Thus, the three
///         values are always in agreement.
///     </para>
///     <para>
///         The view binds to <c>SomeProperty.Value</c> and never to
///         <c>SomeProperty</c>. That is the operation of the bindable object
///         model. Each property is an object that raises PropertyChanged for
///         "Value".
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage
public sealed class CounterViewModel
    : ICounterViewModel
{
    private readonly DisposableGroup disposables = new();

    #region Constructor

    private CounterViewModel(
        IOneWayBindableValue<int> count,
        IOneWayBindableValue<string> countText,
        IBindableAction increment,
        IBindableAction decrement,
        IBindableAction reset)
    {
        this.Count = this.disposables.Add(count);
        this.CountText = this.disposables.Add(countText);
        this.Increment = this.disposables.Add(increment);
        this.Decrement = this.disposables.Add(decrement);
        this.Reset = this.disposables.Add(reset);
    }

    #endregion

    /// <inheritdoc />
    public IOneWayBindableValue<int> Count { get; }

    /// <inheritdoc />
    public IOneWayBindableValue<string> CountText { get; }

    /// <inheritdoc />
    public IBindableAction Increment { get; }

    /// <inheritdoc />
    public IBindableAction Decrement { get; }

    /// <inheritdoc />
    public IBindableAction Reset { get; }

    /// <inheritdoc />
    /// <remarks>
    ///     Each bindable holds a subscription into the graph, and its disposal
    ///     releases that subscription. The group disposes each object that the
    ///     constructor added to it. It takes each <see cref="IDisposable" /> and not
    ///     only bindables. A graph with MapAsync also adds its AsyncMapStatus, as the
    ///     search sample shows.
    /// </remarks>
    public void Dispose() => this.disposables.Dispose();

    public static ICounterViewModel Create(IBindableFactory bindableFactory) =>
        // There is one transaction for the full graph. No code here fires during the
        // construction, thus this transaction changes no behavior in this sample. It stays the
        // correct practice, because a graph with a Values() stream loses its first value without
        // a transaction, and gives no message.
        Transaction.Run(() =>
        {
            StreamSink<Unit> incrementStreamSink = Stream.CreateSink<Unit>();
            StreamSink<Unit> decrementStreamSink = Stream.CreateSink<Unit>();
            StreamSink<Unit> resetStreamSink = Stream.CreateSink<Unit>();

            // Each button gives a function of the current count and not a number. Thus, Reset
            // uses the same stream as the other two buttons, and does not use a mechanism of its
            // own.
            Stream<Func<int, int>> editsStream =
                new[]
                {
                    incrementStreamSink.MapTo(static (int n) => n + 1),
                    decrementStreamSink.MapTo(static (int n) => n - 1),
                    resetStreamSink.MapTo(static (int _) => 0)
                }.OrElse();

            Cell<int> countCell = editsStream.Accum(initialState: 0, f: static (edit, n) => edit(n));

            return new CounterViewModel(
                count: bindableFactory.CreateOneWay(countCell),
                countText: bindableFactory.CreateOneWay(
                    countCell.Map(static n => n.ToString(CultureInfo.CurrentCulture))),
                increment: bindableFactory.CreateBindableAction(incrementStreamSink),
                decrement: bindableFactory.CreateBindableAction(decrementStreamSink),

                // The enabled state is one more cell. No code raises CanExecuteChanged
                // manually. The command follows the cell, and the cell follows the count.
                reset: bindableFactory.CreateBindableAction(
                    firingsStreamSink: resetStreamSink,
                    isEnabledCell: countCell.Map(static n => n != 0)));
        });
}
