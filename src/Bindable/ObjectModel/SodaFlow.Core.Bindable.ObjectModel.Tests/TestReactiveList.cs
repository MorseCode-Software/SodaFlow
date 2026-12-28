using System;
using System.Collections.Generic;
using System.Reflection;
using SodaFlow.Collections;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     A list that a test changes by operations. Each send gives the change and the
///     items after it in one transaction, as <c>Map</c> does. Thus, the two members
///     of <see cref="List" /> agree in each transaction.
/// </summary>
/// <remarks>
///     Only SodaFlow derives from <see cref="ReactiveList{T}" />, and the
///     constructors of a change and of an operation are internal. An
///     InternalsVisibleTo of the core for this assembly changes which members the
///     other tests call. Thus, this class makes a <see cref="MappedItems{TResult}" />
///     on its own cell and stream, and the changes, through reflection.
/// </remarks>
/// <typeparam name="T">The type of the items.</typeparam>
internal sealed class TestReactiveList<T>
{
    private const BindingFlags Internal = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Func<int, T, ListOperation<T>> InsertOperation =
        Factory<Func<int, T, ListOperation<T>>>(type: typeof(ListOperation<T>), name: "Insert");

    private static readonly Func<int, T, ListOperation<T>> RemoveOperation =
        Factory<Func<int, T, ListOperation<T>>>(type: typeof(ListOperation<T>), name: "Remove");

    private static readonly Func<int, int, T, ListOperation<T>> MoveOperation =
        Factory<Func<int, int, T, ListOperation<T>>>(type: typeof(ListOperation<T>), name: "Move");

    private static readonly Func<int, T, T, ListOperation<T>> ReplaceOperation =
        Factory<Func<int, T, T, ListOperation<T>>>(type: typeof(ListOperation<T>), name: "Replace");

    private static readonly Func<IReadOnlyList<ListOperation<T>>, int, ListChange<T>> ChangeOfOperations =
        Factory<Func<IReadOnlyList<ListOperation<T>>, int, ListChange<T>>>(
            type: typeof(ListChange<T>),
            name: "FromOperations");

    private static readonly Func<IReadOnlyList<T>, ListChange<T>> ResetChange =
        Factory<Func<IReadOnlyList<T>, ListChange<T>>>(type: typeof(ListChange<T>), name: "Reset");

    private readonly CellSink<IReadOnlyList<T>> itemsCellSink;
    private readonly StreamSink<ListChange<T>> listChangesStreamSink = Stream.CreateSink<ListChange<T>>();

    internal TestReactiveList(params T[] items)
    {
        this.itemsCellSink = Cell.CreateSink<IReadOnlyList<T>>(items);

        ConstructorInfo constructor =
            typeof(MappedItems<T>).GetConstructors(Internal)[0];

        this.List = (MappedItems<T>)constructor.Invoke(
            [this.itemsCellSink, this.listChangesStreamSink, (Action)(static () => { })]);
    }

    /// <summary>The list, with the cell and the stream of this object.</summary>
    internal ReactiveList<T> List { get; }

    internal Cell<IReadOnlyList<T>> ItemsCell => this.itemsCellSink;

    internal Stream<ListChange<T>> ListChangesStream => this.listChangesStreamSink;

    internal static ListOperation<T> Insert(int index, T item) => InsertOperation(arg1: index, arg2: item);

    internal static ListOperation<T> Remove(int index, T item) => RemoveOperation(arg1: index, arg2: item);

    internal static ListOperation<T> Move(int oldIndex, int index, T item) =>
        MoveOperation(arg1: oldIndex, arg2: index, arg3: item);

    internal static ListOperation<T> Replace(int index, T oldItem, T item) =>
        ReplaceOperation(arg1: index, arg2: oldItem, arg3: item);

    /// <summary>
    ///     Sends the operations as one change, in the open transaction or in a new
    ///     one.
    /// </summary>
    internal void Send(params ListOperation<T>[] operations) =>
        Transaction.RunVoid(() =>
        {
            // A sample in a transaction gives the items from before it. Thus, a transaction that
            // fails leaves the next send with the correct items.
            List<T> after = [.. this.itemsCellSink.Sample()];
            ChangeOfOperations(arg1: operations, arg2: 0).ApplyTo(after);
            this.listChangesStreamSink.Send(ChangeOfOperations(arg1: operations, arg2: after.Count));
            this.itemsCellSink.Send(after);
        });

    /// <summary>Sends a reset to new items, in the open transaction or in a new one.</summary>
    internal void SendReset(params T[] items) =>
        Transaction.RunVoid(() =>
        {
            this.listChangesStreamSink.Send(ResetChange(items));
            this.itemsCellSink.Send(items);
        });

#pragma warning disable CA2263 // The reference assemblies of net472 do not have the generic CreateDelegate.
    private static TDelegate Factory<TDelegate>(Type type, string name)
        where TDelegate : Delegate =>
        (TDelegate)(type.GetMethod(name: name, bindingAttr: Internal)
                    ?? throw new InvalidOperationException($"{type.Name} has no member {name}."))
            .CreateDelegate(typeof(TDelegate));
#pragma warning restore CA2263
}
