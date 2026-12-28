using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     The work that a MapAsync pipeline does for one value from the source
///     stream. It gives a <see cref="MapAsyncResult{TResult}" /> and not a result,
///     because the two answers are not the same:
///     <see cref="ResultFactory{TResult}.FromValue" /> carries a value that the
///     operation has, and <see cref="ResultFactory{TResult}.Construct" /> carries
///     a function that the pipeline calls in the transaction that sends the
///     result. Use the second one when the result contains a cell, a stream, or
///     another part of a SodaFlow graph, because such a part must come into
///     existence in that transaction.
/// </summary>
/// <typeparam name="TInput">The type in the source stream.</typeparam>
/// <typeparam name="TResult">The type that the pipeline publishes.</typeparam>
/// <param name="input">
///     The value from the source stream, as the pipeline admitted
///     it.
/// </param>
/// <param name="resultFactory">Makes the two kinds of answer. It has no state.</param>
/// <param name="token">
///     Cancels this operation. It combines the cancellation of this item with the
///     cancellation of the strategy. An operation that does not monitor it runs to
///     its end, and the pipeline then does not publish its result.
/// </param>
/// <returns>A Task with the value, or with the function that makes the value.</returns>
[PublicAPI]
public delegate Task<MapAsyncResult<TResult>> MapAsyncOperation<in TInput, TResult>(
    TInput input,
    ResultFactory<TResult> resultFactory,
    CancellationToken token);

/// <summary>The two states of a tracked item: a wait for a slot, or execution.</summary>
[PublicAPI]
public enum AsyncItemStatus
{
    /// <summary>
    ///     The pipeline admits and tracks the item, and no strategy promoted it to
    ///     Running.
    /// </summary>
    Queued,

    /// <summary>
    ///     A strategy promoted the item. The pipeline calls its operation, or called
    ///     it.
    /// </summary>
    Running
}

/// <summary>
///     An input value that a MapAsync pipeline tracks, with its current status
///     and its number in the pipeline.
/// </summary>
/// <remarks>
///     Two items are equal when their values and their statuses are equal. The
///     comparison does not read <see cref="Id" />.
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
public readonly struct AsyncItem<TInput> : IEquatable<AsyncItem<TInput>>
{
    // The number of the item, above one bit that is 1 for Running. The two are in the four bytes that the
    // status had alone. Thus, the number adds nothing to an item, whatever the type of its value is. A
    // snapshot of a long queue holds many items.
    private readonly uint idAndStatus;

    /// <summary>
    ///     Holds an input value with its status, and with 0 as its
    ///     <see cref="Id" />. The items of a pipeline have a number, and the
    ///     execution engine makes them.
    /// </summary>
    /// <param name="value">The initial input value from the source stream.</param>
    /// <param name="status">The status of that value: Queued or Running.</param>
    public AsyncItem(TInput value, AsyncItemStatus status)
        : this(value: value, status: status, id: 0)
    {
    }

    internal AsyncItem(TInput value, AsyncItemStatus status, long id)
    {
        this.Value = value;
        this.idAndStatus = unchecked((uint)id << 1) | (status == AsyncItemStatus.Running ? 1U : 0U);
    }

    /// <summary>The initial input value from the source stream.</summary>
    public TInput Value { get; }

    /// <summary>
    ///     The status of this value: a wait for a strategy to promote it, or Running.
    /// </summary>
    public AsyncItemStatus Status =>
        (this.idAndStatus & 1U) == 0U ? AsyncItemStatus.Queued : AsyncItemStatus.Running;

    /// <summary>
    ///     The number of this item in its pipeline. It tells two items with equal
    ///     values apart. An item of a different pipeline can have the same number.
    /// </summary>
    /// <remarks>
    ///     The numbers go up from 1. After 2,147,483,647 values, a pipeline gives them
    ///     again from 0. Thus, two items have the same number only where the pipeline
    ///     admitted that many values between them.
    /// </remarks>
    public int Id => (int)(this.idAndStatus >> 1);

    /// <summary>
    ///     Compares the value and the status with those of a different item.
    /// </summary>
    /// <param name="obj">The object to compare with this item.</param>
    /// <returns>
    ///     <see langword="true" /> if <paramref name="obj" /> is an item with an equal
    ///     value and an equal status. Otherwise, <see langword="false" />.
    /// </returns>
    public override bool Equals(object? obj) => obj is AsyncItem<TInput> other && this.Equals(other);

    /// <summary>
    ///     Compares the value and the status with those of a different item.
    /// </summary>
    /// <param name="other">The item to compare with this item.</param>
    /// <returns>
    ///     <see langword="true" /> if the two have equal values and equal statuses.
    ///     Otherwise, <see langword="false" />.
    /// </returns>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this comparison reads.
    public bool Equals(AsyncItem<TInput> other) =>
        this.Status == other.Status && EqualityComparer<TInput>.Default.Equals(x: this.Value, y: other.Value);

    /// <summary>
    ///     Gives true when two items have equal values and equal statuses.
    /// </summary>
    /// <param name="x">The first item.</param>
    /// <param name="y">The second item.</param>
    /// <returns>
    ///     <see langword="true" /> if the two have equal values and equal statuses.
    ///     Otherwise, <see langword="false" />.
    /// </returns>
    public static bool operator ==(AsyncItem<TInput> x, AsyncItem<TInput> y) => x.Equals(y);

    /// <summary>
    ///     Gives true when two items are different. This negates
    ///     <see cref="op_Equality" />.
    /// </summary>
    /// <param name="x">The first item.</param>
    /// <param name="y">The second item.</param>
    /// <returns>
    ///     <see langword="true" /> if the two have different values or different
    ///     statuses. Otherwise, <see langword="false" />.
    /// </returns>
    public static bool operator !=(AsyncItem<TInput> x, AsyncItem<TInput> y) => !x.Equals(y);

    /// <summary>Gives a hash code of the value and the status.</summary>
    /// <returns>The hash code.</returns>
    public override int GetHashCode()
    {
        int valueHashCode = this.Value is null ? 0 : EqualityComparer<TInput>.Default.GetHashCode(this.Value);

        return unchecked((valueHashCode * 397) ^ (int)this.Status);
    }
}

/// <summary>
///     The items that a MapAsync pipeline tracks at one update, Queued or Running.
///     <see cref="AsyncMapStatus{TInput}.ItemsCell" /> gives one snapshot for each
///     update.
/// </summary>
/// <remarks>
///     <para>
///         For performance, read the items through this type and not through
///         <see cref="IReadOnlyList{T}" />. The two give the same items.
///     </para>
///     <para>
///         The contents of a snapshot do not change after its update.
///     </para>
/// </remarks>
/// <typeparam name="TInput">The type of the input values.</typeparam>
[PublicAPI]
// The snapshot makes its array of items at the first read that needs them, and keeps that array
// for each read after it. Thus, an update that no code reads makes no copy of the queue. A foreach
// on a variable of this type uses a struct enumerator. That enumerator allocates nothing, and it
// does not use an interface. The index and Count also do not use an interface. Through
// IReadOnlyList<T>, each call uses the interface, and a foreach allocates an enumerator. A
// snapshot that a caller keeps after a read holds only its items. A snapshot that a caller keeps
// and never reads also holds the internal records of the pipeline at that update.
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncItemsSnapshot<TInput> : IReadOnlyList<AsyncItem<TInput>>
{
    // The largest number of items that ToString shows. A debugger calls ToString, and a long
    // queue then gives a long text.
    private const int ToStringItemLimit = 20;

    // The items, from the first read that needs them. A read uses a plain read of this field,
    // and not Volatile.Read. That is safe:
    // - The exchange in Build puts the array here with a full fence, and the array does not
    //   change after that. .NET does not move a read through a reference before the read of
    //   that reference. Thus, a reader that gets the array also gets its items.
    // - A reader that gets null calls Build. Build makes an equal array, or gives the array
    //   that another build kept. Two threads can make an array at the same time. The exchange
    //   keeps only the first array, and each reader then uses that one.
    private AsyncItem<TInput>[]? items;

    // private protected, and not protected: the execution manager in this assembly makes the
    // one subclass. External code cannot make a snapshot.
    private protected AsyncItemsSnapshot()
    {
    }

    /// <summary>The number of items.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    public int Count => this.items?.Length ?? this.CountBeforeTheBuild();

    /// <summary>The item at <paramref name="index" />.</summary>
    /// <param name="index">The position of the item, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    ///     <paramref name="index" /> is not a position in the snapshot. The index of an
    ///     array through <see cref="IReadOnlyList{T}" /> throws the same exception.
    /// </exception>
    // ReSharper disable once InheritdocConsiderUsage
    public AsyncItem<TInput> this[int index]
    {
        get
        {
            AsyncItem<TInput>[] all = this.items ?? this.Build();

            return (uint)index < (uint)all.Length
                ? all[index]
                : throw new ArgumentOutOfRangeException(paramName: nameof(index));
        }
    }

    /// <summary>Gives an enumerator of the items.</summary>
    /// <returns>The enumerator.</returns>
    public Enumerator GetEnumerator() => new(this.items ?? this.Build());

    IEnumerator<AsyncItem<TInput>> IEnumerable<AsyncItem<TInput>>.GetEnumerator() =>
        ((IEnumerable<AsyncItem<TInput>>)(this.items ?? this.Build())).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<AsyncItem<TInput>>)this).GetEnumerator();

    /// <summary>
    ///     Gives the count, and the value and the status of each item, in the
    ///     sequence of the snapshot. For example: <c>Count = 2: a (Running), b (Queued)</c>.
    ///     The text shows the first 20 items, and then "..." for the items after them.
    /// </summary>
    public override string ToString()
    {
        AsyncItem<TInput>[] all = this.items ?? this.Build();
        StringBuilder text = new("Count = ");

        text.Append(all.Length.ToString(CultureInfo.InvariantCulture));

        for (int i = 0; i < all.Length && i < ToStringItemLimit; i++)
        {
            text.Append(i == 0 ? ": " : ", ")
                .Append(all[i].Value is { } value ? Convert.ToString(value: value, provider: CultureInfo.InvariantCulture) : "null")
                .Append(" (")
                .Append(all[i].Status == AsyncItemStatus.Running ? "Running" : "Queued")
                .Append(')');
        }

        if (all.Length > ToStringItemLimit)
        {
            text.Append(", ...");
        }

        return text.ToString();
    }

    // The count of the source before the first build. Null after the release of the source.
    private protected abstract int? CountOfTheSource();

    // Makes the items from the source. Null after the release of the source.
    private protected abstract AsyncItem<TInput>[]? MakeItems();

    // Releases the source. Build calls this only after it set the items.
    private protected abstract void ReleaseTheSource();

    // Count before the first build. Where the source is gone, a build already set the items.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int CountBeforeTheBuild() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - A build sets the items before it releases the source.
        this.CountOfTheSource() ?? Volatile.Read(ref this.items)!.Length;

    // Not inlined. Thus, the read of the field in the index and in GetEnumerator stays small
    // enough to inline into the caller, and only the first read calls this.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private AsyncItem<TInput>[] Build()
    {
        if (this.MakeItems() is not { } built)
        {
            // Another build kept its array, and then released the source.
            // ReSharper disable once NullableWarningSuppressionIsUsed - A build sets the items before it releases the source.
            return Volatile.Read(ref this.items)!;
        }

        AsyncItem<TInput>[] kept =
            Interlocked.CompareExchange(location1: ref this.items, value: built, comparand: null) ?? built;

        // The items are in place. Release the source, thus a snapshot that a caller keeps does
        // not keep the internal records of the pipeline.
        this.ReleaseTheSource();

        return kept;
    }

    /// <summary>The enumerator of the items of a snapshot.</summary>
    [PublicAPI]
    // The enumerator is a struct, thus a foreach on a snapshot allocates nothing. It reads the array
    // of items one time, when the snapshot makes it. The array does not change after that.
    public struct Enumerator
    {
        private readonly AsyncItem<TInput>[] items;
        private int index;

        internal Enumerator(AsyncItem<TInput>[] items)
        {
            this.items = items;
            this.index = -1;
        }

        /// <summary>The item at the position of the enumerator.</summary>
        public readonly AsyncItem<TInput> Current => this.items[this.index];

        /// <summary>Moves the enumerator to the next item.</summary>
        /// <returns>
        ///     <see langword="true" /> if there is an item at the new position.
        ///     Otherwise, <see langword="false" />.
        /// </returns>
        public bool MoveNext() => ++this.index < this.items.Length;
    }
}

/// <summary>
///     The answer of a <see cref="MapAsyncOperation{TInput,TResult}" />: a result,
///     or a function that makes one. The pipeline calls such a function in the
///     transaction that sends the result. Make one with
///     <see cref="ResultFactory{TResult}" />, which the operation receives.
/// </summary>
/// <typeparam name="TResult">The type that the pipeline publishes.</typeparam>
[PublicAPI]
public sealed class MapAsyncResult<TResult>
{
    private readonly Func<TResult>? constructResult;
    private readonly TResult? result;

    internal MapAsyncResult(TResult result) => this.result = result;

    internal MapAsyncResult(Func<TResult> constructResult) => this.constructResult = constructResult;

    // ReSharper disable once NullableWarningSuppressionIsUsed - result is not null if constructResult is null
    internal TResult GetResult() => this.constructResult != null ? this.constructResult() : this.result!;
}

/// <summary>
///     Makes the answer of a <see cref="MapAsyncOperation{TInput,TResult}" />. The
///     pipeline gives one to each call of the operation. It holds no state, and a
///     caller cannot make one.
/// </summary>
/// <typeparam name="TResult">The type that the pipeline publishes.</typeparam>
[PublicAPI]
public sealed class ResultFactory<TResult>
{
    internal static readonly ResultFactory<TResult> Instance = new();

    private ResultFactory()
    {
    }

    /// <summary>
    ///     Carries a result that the operation has. Use this one when the operation
    ///     makes no part of a SodaFlow graph.
    /// </summary>
    /// <param name="value">The value to publish.</param>
    /// <returns>The answer to return from the operation.</returns>
    public MapAsyncResult<TResult> FromValue(TResult value) => new(value);

    /// <summary>
    ///     Carries a function that makes the result. The pipeline calls it one time,
    ///     in the transaction that sends the result, which is what a result with a
    ///     cell or a stream in it must have. Keep the function short, because it holds
    ///     that transaction while it runs.
    ///     The pipeline calls it only for an item that it publishes: the strategy
    ///     decides that first, and this function runs after that decision. Thus, an
    ///     item that a cancellation stopped, or that a strategy refused, makes no
    ///     result at all.
    /// </summary>
    /// <param name="makeResult">Makes the value to publish.</param>
    /// <returns>The answer to return from the operation.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="makeResult" /> is null.
    /// </exception>
    public MapAsyncResult<TResult> Construct(Func<TResult> makeResult)
    {
        ThrowHelper.ThrowIfNull(argument: makeResult, paramName: nameof(makeResult));

        return new MapAsyncResult<TResult>(makeResult);
    }
}

/// <summary>
///     The status of a MapAsync pipeline. It tells if an operation runs, and
///     gives each input value that the pipeline tracks now with the status of that
///     value. It is also the only handle to stop the pipeline. See
///     <see cref="AsyncMapStatus.Dispose" />. This type adds
///     <see cref="ItemsCell" /> to <see cref="AsyncMapStatus" />, which is what
///     makes it generic: a caller that reads only
///     <see cref="AsyncMapStatus.IsRunningCell" /> or stops the pipeline can hold
///     the base type. <see cref="AsyncMapStatus{TInput,TResult}" /> extends this
///     one with Execute, thus the count of the type parameters a caller keeps
///     selects what that caller can do. <see cref="AsyncPipeline{TInput,TResult}" />
///     also adds the streams of the results and of the failures.
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public class AsyncMapStatus<TInput> : AsyncMapStatus
{
    // private protected, and not internal: AsyncMapStatus<TInput, TResult> and AsyncPipeline<TInput,
    // TResult> are the subclasses, and they are in this assembly. This prevents a subclass by external
    // code, as the base does.
    private protected AsyncMapStatus(
        Cell<bool> isRunningCell,
        Cell<AsyncItemsSnapshot<TInput>> itemsCell,
        Action dispose)
        : base(isRunningCell: isRunningCell, dispose: dispose) =>
        this.ItemsCell = itemsCell;

    /// <summary>
    ///     Each value that the pipeline tracks now, Queued or Running. The sequence is
    ///     not specified, but each update is one snapshot that agrees with itself.
    /// </summary>
    /// <remarks>
    ///     An item enters this list in the transaction of the value that the pipeline
    ///     admits. An item leaves the list in a subsequent transaction, when the item
    ///     ends. A cancellation does not end an item in the transaction of the
    ///     cancellation stream. A Queued item leaves immediately after that
    ///     transaction. A Running item leaves when its operation ends.
    /// </remarks>
    public Cell<AsyncItemsSnapshot<TInput>> ItemsCell { get; }

    /// <summary>The same cell as <see cref="ItemsCell" />.</summary>
    public Cell<AsyncItemsSnapshot<TInput>> Items => this.ItemsCell;
}

/// <summary>
///     The status of a MapAsync pipeline, with the Execute methods. MapAsync
///     answers with this type. A caller that wants only
///     <see cref="AsyncMapStatus.IsRunningCell" /> and the disposal holds
///     <see cref="AsyncMapStatus" />. One that also wants
///     <see cref="AsyncMapStatus{TInput}.ItemsCell" /> holds
///     <see cref="AsyncMapStatus{TInput}" />, and one that also wants an Execute
///     method holds this type. Thus, the count of the type parameters a caller
///     keeps says what that caller does with the pipeline.
///     <para>
///         Execute has one purpose. The operation of a MapAsync pipeline calls a
///         second MapAsync pipeline with it, and waits for the result of that one
///         value. See <see cref="Execute(TInput)" />.
///     </para>
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
/// <typeparam name="TResult">The type of the results.</typeparam>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class AsyncMapStatus<TInput, TResult> : AsyncMapStatus<TInput>
{
    private readonly Func<TInput, CancellationToken, Task<TResult>> execute;
    private readonly Func<Cell<TInput>, CancellationToken, Task<TResult>> executeCell;
    private readonly ExecuteIfSomeAction<TInput, TResult> executeIfSome;

    internal AsyncMapStatus(
        Cell<bool> isRunningCell,
        Cell<AsyncItemsSnapshot<TInput>> itemsCell,
        Action dispose,
        Func<TInput, CancellationToken, Task<TResult>> execute,
        Func<Cell<TInput>, CancellationToken, Task<TResult>> executeCell,
        ExecuteIfSomeAction<TInput, TResult> executeIfSome)
        : base(isRunningCell: isRunningCell, itemsCell: itemsCell, dispose: dispose)
    {
        this.execute = execute;
        this.executeCell = executeCell;
        this.executeIfSome = executeIfSome;
    }

    /// <summary>
    ///     Puts one value into this pipeline and answers with the Task of that value
    ///     alone.
    ///     <para>
    ///         This method has one purpose. The operation of a MapAsync pipeline calls
    ///         a second MapAsync pipeline with it, and waits for the result of that
    ///         one value. Thus, an operation can be a pipeline of its own, and the
    ///         strategy of the inner pipeline controls the inner work. An operation is
    ///         an async method, thus it can await the Task.
    ///     </para>
    ///     <para>
    ///         Other code does not use this method. Code that has a value for a
    ///         pipeline sends that value on the source stream of the pipeline, and
    ///         reads the results stream.
    ///     </para>
    ///     <para>
    ///         The value goes through the strategy as a value from the source stream
    ///         does, thus the call obeys the concurrency rules of the pipeline. The
    ///         result reaches the results stream also, and this method gives the same
    ///         object.
    ///     </para>
    ///     <para>
    ///         The Task ends one time, in each condition. It gives the result where
    ///         the operation gives one and the strategy publishes it. That result is
    ///         the same object that the results stream gets. It carries the exception
    ///         where the operation throws and the strategy publishes that, and the
    ///         errors stream gets the same exception.
    ///     </para>
    ///     <para>
    ///         A listener or a strategy that throws can stop the send of the outcome.
    ///         The Task then fails with the
    ///         <see cref="MapAsyncDeliveryExceptionBase" /> that the errors stream
    ///         gets. A <see cref="MapAsyncEndNotRecordedExceptionBase" /> says that
    ///         the item also stays in ItemsCell.
    ///     </para>
    ///     <para>
    ///         These conditions cancel the Task. A cancellation that stops the value
    ///         cancels it. A strategy that refuses the value cancels it. A strategy
    ///         that does not publish the outcome cancels it also. Such a strategy says
    ///         that no code wants the result, which is a cancellation at a different
    ///         moment. A disposal of the pipeline before the admission of the value
    ///         cancels it.
    ///     </para>
    ///     <para>
    ///         One condition gives no end to the Task, and it is not in the position
    ///         that this method is for. A strategy that keeps a value in the queue
    ///         permanently, and does not cancel that value, gives no end for the
    ///         pipeline to read. Each strategy in this library ends each value. The
    ///         documented method for a strategy to refuse a value cancels that value,
    ///         thus that method ends the Task.
    ///     </para>
    ///     <para>
    ///         A transaction that fails cancels the Task. Where no transaction is
    ///         open, this method opens one. An exception from that transaction goes to
    ///         handleException, and this method does not throw it.
    ///     </para>
    ///     <para>
    ///         A call with a transaction open is legal. This method defers the value
    ///         to a transaction of its own in that condition. The pipeline then admits
    ///         the value after the transaction of the caller ends. An operation runs
    ///         with no transaction open, also the code before its first await. Thus,
    ///         a call from an operation sends the value immediately.
    ///     </para>
    /// </summary>
    /// <param name="value">The value to put into the pipeline.</param>
    /// <returns>The Task of this value alone.</returns>
    public Task<TResult> Execute(TInput value) => this.execute(arg1: value, arg2: CancellationToken.None);

    /// <summary>
    ///     Puts the value of a cell into this pipeline and answers with the Task of
    ///     that value alone. This method reads the cell in the transaction that puts
    ///     the value in. Thus, the pipeline admits the value that the cell has at that
    ///     instant. A caller that samples a cell and then calls
    ///     <see cref="Execute(TInput)" /> has two transactions, and the value of the
    ///     cell can change between them. A deferral carries the read with it. The read
    ///     and the send are thus together in each condition.
    ///     <para>
    ///         This method has the same one purpose as <see cref="Execute(TInput)" />,
    ///         and the Task obeys the same rules. Read the remarks of that method.
    ///     </para>
    /// </summary>
    /// <param name="value">The cell to read.</param>
    /// <returns>The Task of the value that the cell gives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value" /> is null.</exception>
    public Task<TResult> Execute(Cell<TInput> value) => this.executeCell(arg1: value, arg2: CancellationToken.None);

    /// <summary>
    ///     This is <see cref="Execute(TInput)" /> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a
    ///     cancellation of its item also cancels the work that it waits for.
    /// </summary>
    /// <remarks>
    ///     A cancellation of the token cancels the value as a cancellation stream of
    ///     the pipeline does. It cancels the Task also, and the Task then carries the
    ///     token. Where a cancellation of the token comes before the call, the
    ///     pipeline admits nothing. In an open transaction, the cancellation occurs
    ///     after that transaction. After the end of the value, the token has no effect.
    /// </remarks>
    /// <param name="value">The value to put into the pipeline.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation
    ///     of an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>The Task of this value alone.</returns>
    public Task<TResult> Execute(TInput value, CancellationToken token) => this.execute(arg1: value, arg2: token);

    /// <summary>
    ///     This is <see cref="Execute(Cell{TInput})" /> with a token that cancels
    ///     this one value. An operation gives its own token here. Thus, a
    ///     cancellation of its item also cancels the work that it waits for.
    /// </summary>
    /// <remarks>
    ///     A cancellation of the token cancels the value as a cancellation stream of
    ///     the pipeline does. It cancels the Task also, and the Task then carries the
    ///     token. Where a cancellation of the token comes before the call, the
    ///     pipeline admits nothing. In an open transaction, the cancellation occurs
    ///     after that transaction. After the end of the value, the token has no effect.
    /// </remarks>
    /// <param name="value">The cell to read.</param>
    /// <param name="token">
    ///     Cancels this one value. An item that waits does not start, and the operation
    ///     of an item that runs gets the cancellation through its own token. The
    ///     pipeline never publishes the outcome.
    /// </param>
    /// <returns>The Task of the value that the cell gives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value" /> is null.</exception>
    public Task<TResult> Execute(Cell<TInput> value, CancellationToken token) =>
        this.executeCell(arg1: value, arg2: token);

    // The Execute path for an input that can be missing. This assembly cannot refer to the Maybe
    // type of each language, thus each wrapper adds the public overload and calls this method.
    // `read` runs in the transaction of the send, as the read of the cell does for
    // Execute(Cell<TInput>). Where it gives no value, the pipeline admits nothing and calls
    // `onNone` in that transaction.
    internal void ExecuteIfSome(
        Func<MaybeInternal<TInput>> read,
        ExecuteCompletion<TResult> completion,
        Action onNone) =>
        this.executeIfSome(read: read, completion: completion, onNone: onNone);
}

/// <summary>
///     The status of a MapAsync pipeline, without the part that the input type
///     decides. It tells if an operation runs, and it is the only handle to
///     stop the pipeline. See <see cref="Dispose" />. A caller that does not
///     read <see cref="AsyncMapStatus{TInput}.ItemsCell" /> can hold this type and
///     does not have to name the input type. <see cref="AsyncMapStatus{TInput}" />
///     is the type that MapAsync returns.
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncMapStatus : IDisposable
{
    private readonly Action dispose;

    // Null until the first read of IsRunningCell. A calm cell does work at each update of the queue, also
    // when no code listens to it. Thus, a pipeline whose IsRunningCell no code reads has none.
    private Cell<bool>? isRunningCell;

    // private protected, and not internal: this base is for AsyncMapStatus<TInput> to extend, and
    // an instance of the base alone tracks no items and has no use. AsyncConcurrencyStrategyBase
    // below does the same with an internal constructor.
    private protected AsyncMapStatus(
        Cell<bool> isRunningCell,
        Action dispose)
    {
        this.EachIsRunningCell = isRunningCell;
        this.dispose = dispose;
    }

    /// <summary>
    ///     True while one item or more has Status == Running. An item with the Queued
    ///     status does not count. This cell updates only when its value changes. Thus,
    ///     each update tells that the pipeline starts to work or stops.
    /// </summary>
    public Cell<bool> IsRunningCell => Volatile.Read(ref this.isRunningCell) ?? this.MakeIsRunningCell();

    /// <summary>
    ///     The value of <see cref="IsRunningCell" />. This cell updates at each change
    ///     of the queue, also when its value stays the same.
    /// </summary>
    public Cell<bool> IsRunning => this.EachIsRunningCell;

    // The cell that updates at each change of the queue. This assembly reads it here, because IsRunning is
    // the old name.
    internal Cell<bool> EachIsRunningCell { get; }

    /// <summary>
    ///     Stops this pipeline. The pipeline admits no more values from the source
    ///     stream, and it does not queue them or start them. When the transaction of
    ///     the disposal ends, the pipeline removes its link from the source stream.
    ///     Thus, a send of the source after that does no work in the pipeline, and
    ///     IsRunningCell and ItemsCell get no new value from it. The cancelOnDispose
    ///     parameter of MapAsync, which is true by default, sets at the setup if a
    ///     disposal also cancels the tracked items. This method does not make that
    ///     selection. When cancelOnDispose is true, a disposal cancels
    ///     each tracked item, Queued or Running, as one send on a cancelAll stream
    ///     does. In an open transaction, the cancel occurs when that transaction ends.
    ///     In a listener callback, the cancel occurs after the transaction, and no
    ///     transaction on a different thread occurs between the two. The tokens of the
    ///     items change after the transaction ends. Thus, the code that their
    ///     callbacks run has no transaction open, and a throw from a callback goes to
    ///     handleException and not to the caller. The same limits apply. A Running
    ///     operation stops only if it monitors its CancellationToken, and the pipeline
    ///     removes a Queued item at the time of its promotion, which is not always at
    ///     the return of this call. This method also does not stop the output. Each
    ///     operation that runs continues to its end and then publishes its result or
    ///     its error. A second call is safe, because each call after the first does
    ///     nothing.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    public void Dispose()
    {
        this.dispose();

        // This type has no finalizer, but it is a base class, thus a subclass can add one. The
        // call makes a disposal here sufficient for such a subclass. CA1816 asks for it on each
        // IDisposable type that other types can extend.
        GC.SuppressFinalize(this);
    }

    // Two threads can make a cell at the same time. The exchange keeps the first one.
    private Cell<bool> MakeIsRunningCell()
    {
        Cell<bool> made = this.EachIsRunningCell.CalmImpl(static (x, y) => x == y);

        return Interlocked.CompareExchange(location1: ref this.isRunningCell, value: made, comparand: null) ?? made;
    }
}

// The answer of one Execute call. The pipeline holds this type and not a TaskCompletionSource,
// because the Task of a call can have a type that is not TResult. An overload for an optional
// input gives an optional result, and the change occurs here, in the transaction that publishes.
// A continuation on a Task<TResult> can do the same change, but it adds an asynchronous step
// between the result and the caller.
//
// The object is also the last action that records the admission of its value. See FailAdmission.
internal abstract class ExecuteCompletion<TResult> : ILastAction
{
    // The execution context of a call whose admission runs on the thread pool. After the commit of
    // the admission, this is the object itself, which is the mark of that commit. One field holds
    // the two, because each call of Execute makes this object.
    private object? contextOrCommitted;

    // True after the commit of the transaction that put the value in the queue. Only the thread of
    // that transaction writes it, and FailAdmission reads it on the same thread.
    public bool IsAdmitted => ReferenceEquals(objA: this.contextOrCommitted, objB: this);

    // The execution context of the call, before the commit of an admission on the thread pool. It is
    // null where the admission runs on the thread of the call, and the context is then the current
    // one. The listeners of a transaction run after its body, thus a context that the pool sets for
    // the body does not come to the admission.
    public ExecutionContext? Context => this.contextOrCommitted as ExecutionContext;

    public void KeepTheContext() => this.contextOrCommitted = ExecutionContext.Capture();

    // Makes the output now, and gives the action that answers the Task with it. Flush calls this in
    // the transaction that publishes, and runs the action only when that transaction commits.
    public abstract Action PrepareResult(TResult result);

    public abstract void TrySetException(Exception error);

    public abstract void TrySetCanceled();

    // The admission calls this before its transaction commits. Only a completion with a token uses
    // it. See CancelableExecuteCompletion.
    public virtual void Admit(ICancelableItem item)
    {
    }

    void ILastAction.Commit(TransactionInternal transaction) => this.contextOrCommitted = this;

    void ILastAction.Discard(TransactionInternal transaction)
    {
    }
}

internal class ExecuteCompletion<TResult, TOutput>(in Func<TResult, TOutput> toOutput)
    : ExecuteCompletion<TResult>
{
    // RunContinuationsAsynchronously, and it is necessary and not a preference. Flush answers this
    // source in a last action of the transaction that publishes. Without it, the continuation of
    // the caller that awaits the Task runs there, on that thread. A send from that continuation
    // throws.
    private readonly TaskCompletionSource<TOutput> source =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Func<TResult, TOutput> toOutput = toOutput;

    public Task<TOutput> Task => this.source.Task;

    // The completion of a call with a token. A token that no code can cancel needs no registration.
    internal static ExecuteCompletion<TResult, TOutput> Create(Func<TResult, TOutput> toOutput, CancellationToken token) =>
        token.CanBeCanceled
            ? new CancelableExecuteCompletion<TResult, TOutput>(toOutput: toOutput, token: token)
            : new ExecuteCompletion<TResult, TOutput>(toOutput);

    public override Action PrepareResult(TResult result)
    {
        TOutput output = this.toOutput(result);

        return () => this.source.TrySetResult(output);
    }

    public override void TrySetException(Exception error) => this.source.TrySetException(error);

    public override void TrySetCanceled() => this.source.TrySetCanceled();

    // Gives an answer that no result made. The overload for an optional input calls this when it
    // reads no input.
    public void TrySetOutput(TOutput output) => this.source.TrySetResult(output);

    private protected void TrySetCanceled(CancellationToken token) => this.source.TrySetCanceled(token);
}

// The completion of an Execute call with a token. The token cancels the item of the call. This is a
// type of its own, thus a call with no token does not pay for the fields.
file sealed class CancelableExecuteCompletion<TResult, TOutput>(
    in Func<TResult, TOutput> toOutput,
    in CancellationToken token) : ExecuteCompletion<TResult, TOutput>(in toOutput)
{
    private readonly CancellationToken token = token;

    // Guards the two fields below. The item can end on a different thread while Register runs.
    private readonly object registrationLock = new();

    private bool hasEnded;
    private CancellationTokenRegistration registration;

    private ICancelableItem? item;

    // The registration waits for the commit, thus a transaction that fails registers nothing. It is
    // before the start of the operation, because the admission calls this before it promotes the item.
    // A token that is canceled runs the callback in the call of Register, and the callback then waits
    // for the release of the lock.
    public override void Admit(ICancelableItem item)
    {
        this.item = item;

        TransactionInternal.CurrentTransaction().AfterLast(commit: this.Register, discard: static () => { });
    }

    public override Action PrepareResult(TResult result)
    {
        Action settle = base.PrepareResult(result);

        return () =>
        {
            this.EndTheRegistration();
            settle();
        };
    }

    public override void TrySetException(Exception error)
    {
        this.EndTheRegistration();
        base.TrySetException(error);
    }

    // The Task carries the token where the token is the cause, as the Task of each method of the
    // platform does.
    public override void TrySetCanceled()
    {
        this.EndTheRegistration();

        if (this.token.IsCancellationRequested)
        {
            this.TrySetCanceled(this.token);
        }
        else
        {
            base.TrySetCanceled();
        }
    }

    private static void Release(CancellationTokenRegistration registration)
    {
#if NET6_0_OR_GREATER
        registration.Unregister();
#else
        // Dispose waits for a callback that runs now. That callback can wait for the transaction lock,
        // which the caller of this holds. Thus, the wait goes to a thread with no lock.
        ThreadPool.QueueUserWorkItem(
            callBack: static state => ((CancellationTokenRegistration)state).Dispose(),
            state: registration);
#endif
    }

    private void Register()
    {
        CancellationTokenRegistration made =
            // ReSharper disable once PossiblyImpureMethodCallOnReadonlyVariable - Register changes nothing in the token.
            this.token.Register(
                callback: static state =>
                    (state as CancelableExecuteCompletion<TResult, TOutput>)?.item?.CancelForTheCaller(),
                state: this);

        lock (this.registrationLock)
        {
            if (!this.hasEnded)
            {
                this.registration = made;

                return;
            }
        }

        Release(made);
    }

    private void EndTheRegistration()
    {
        CancellationTokenRegistration made;

        lock (this.registrationLock)
        {
            this.hasEnded = true;
            made = this.registration;
            this.registration = default;
        }

        if (made != default)
        {
            Release(made);
        }
    }
}

// The item of an Execute call, without the input type of the strategy.
internal interface ICancelableItem
{
    void CancelForTheCaller();
}

// The Execute path for an input that can be missing. See ExecuteIfSome on
// AsyncMapStatus<TInput, TResult>. This is a named delegate and not an Action, because a call can
// then give each argument with its name.
internal delegate void ExecuteIfSomeAction<TInput, TResult>(
    Func<MaybeInternal<TInput>> read,
    ExecuteCompletion<TResult> completion,
    Action onNone);

// Makes the report of a MapAsync pipeline. Each language package gives one that makes its own
// sealed type. This is a named delegate and not a Func, for the same cause as ExecuteIfSomeAction.
internal delegate MapAsyncDeliveryExceptionBase MapAsyncDeliveryExceptionFactory(
    string message,
    Exception innerException,
    MaybeInternal<Exception> undeliveredError);

// Makes the exception of the Task of an Execute call when the pipeline cannot record the end of its
// item. The argument is the report that the errors get. Each language package gives one that makes
// its own sealed type.
internal delegate MapAsyncEndNotRecordedExceptionBase MapAsyncEndNotRecordedExceptionFactory(
    MapAsyncDeliveryExceptionBase report);

/// <summary>
///     The cancellation source of one tracked item, with a record of a cancel that
///     committed. The <see cref="AsyncQueuedItem{TInput}" /> of one
///     admitted value holds it.
/// </summary>
/// <remarks>
///     <para>
///         A cancel has two parts. First, the transaction that cancels writes the
///         record while it holds the transaction lock. The start, the end, and the
///         publish of an item read the record and not the token. Then, after that
///         transaction releases the lock, the pipeline cancels the source.
///     </para>
///     <para>
///         Cancel() of a source runs the callbacks of its token on the thread that
///         calls it. A callback can complete the await of an operation, and the
///         code after that await then runs on that thread also. Before, that code
///         ran with the lock, and in a listener callback for a disposal. A send
///         there threw, and a transaction on a different thread waited for the
///         code to end. The token now changes after the decision, but the decision
///         is in the record, and the record has the sequence of the transactions.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - This type adds a record and a rule for the disposal, and the
// documentation of the base does not describe them.
internal sealed class AsyncItemCancellationSource : CancellationTokenSource
{
    // The states of the source for CancelOnce and DisposeAtTheEnd. Cancel() runs out of the lock,
    // thus the end of the item can come on a different thread while Cancel() runs. A disposal
    // during Cancel() is not safe for this type.
    private const int Free = 0;
    private const int Canceling = 1;
    private const int DisposalWaits = 2;
    private const int Disposed = 3;

    // True after a cancel of this item committed. A transaction writes it while it holds the lock,
    // and a cancel with no transaction open writes it immediately. It never becomes false again.
    private volatile bool cancelCommitted;

    private int state;

    /// <summary>
    ///     Tells you if a cancel of this item committed. The token of the item can
    ///     show the cancel after this record shows it.
    /// </summary>
    internal bool IsCancelCommitted => this.cancelCommitted;

    /// <summary>
    ///     Tells you if the item ended. A transaction that ends the item sets this at
    ///     its commit, while it holds the lock.
    /// </summary>
    internal bool HasEnded => Volatile.Read(ref this.state) is DisposalWaits or Disposed;

    /// <summary>Records that a cancel of this item committed.</summary>
    internal void CommitCancel() => this.cancelCommitted = true;

    /// <summary>
    ///     Cancels the source, with no transaction lock. This does nothing after the
    ///     disposal, and nothing while a different thread cancels the source.
    /// </summary>
    /// <remarks>
    ///     A throw from a callback of the token goes to the caller. Where the end of
    ///     the item comes during the call, this method disposes the source after
    ///     Cancel().
    /// </remarks>
    internal void CancelOnce()
    {
        if (Interlocked.CompareExchange(location1: ref this.state, value: Canceling, comparand: Free) != Free)
        {
            return;
        }

        try
        {
            this.Cancel();
        }
        finally
        {
            if (Interlocked.CompareExchange(location1: ref this.state, value: Free, comparand: Canceling)
                == DisposalWaits)
            {
                Volatile.Write(location: ref this.state, value: Disposed);
                this.Dispose();
            }
        }
    }

    /// <summary>
    ///     Disposes the source at the end of the item. Where a different thread
    ///     cancels the source now, that thread disposes it after its Cancel().
    /// </summary>
    internal void DisposeAtTheEnd()
    {
        while (true)
        {
            int seen = Interlocked.CompareExchange(location1: ref this.state, value: Disposed, comparand: Free);

            if (seen == Free)
            {
                this.Dispose();

                return;
            }

            if (seen != Canceling)
            {
                return;
            }

            // The cancel can end before this second test. The loop then reads the state again.
            if (Interlocked.CompareExchange(location1: ref this.state, value: DisposalWaits, comparand: Canceling)
                == Canceling)
            {
                return;
            }
        }
    }
}

/// <summary>
///     The result at the end of an item, which the execution engine holds while it
///     decides what to publish. A strategy reads <see cref="AsyncCompletion" />
///     and never this type.
/// </summary>
internal sealed class AsyncOutcome<TResult>
{
    /// <summary>
    ///     The exception from the operation when <see cref="kind" /> is Failed, and
    ///     null at each other time.
    /// </summary>
    private readonly Exception? error;
    // There is no Value property, no Error property, and no Kind property. Match is the only
    // path to the data, thus a strategy cannot read a result and also ignore the condition
    // with no result. There is also no asynchronous Match. OnCompleted is synchronous and
    // answers with data, thus an awaitable Match causes work here that belongs to the
    // execution engine.

    /// <summary>Which of the three ends this item had.</summary>
    private readonly AsyncOutcomeKind kind;

    /// <summary>
    ///     The return value of the operation when <see cref="kind" /> is Succeeded,
    ///     and the default value at each other time.
    /// </summary>
    private readonly TResult? value;

    private AsyncOutcome(AsyncOutcomeKind kind, TResult? value, Exception? error)
    {
        this.kind = kind;
        this.value = value;
        this.error = error;
    }

    /// <summary>Runs the handler for the end of this item, and returns its value.</summary>
    /// <typeparam name="T">The type that each handler returns.</typeparam>
    /// <param name="onSucceeded">
    ///     Handles a run that succeeded, with the value that the
    ///     operation returned.
    /// </param>
    /// <param name="onFailed">
    ///     Handles a run with an error, with the exception from the
    ///     operation.
    /// </param>
    /// <param name="onCanceled">Handles a canceled run, which can have no start.</param>
    /// <returns>The value that the handler returned.</returns>
    public T Match<T>(
        [InstantHandle] Func<TResult, T> onSucceeded,
        [InstantHandle] Func<Exception, T> onFailed,
        [InstantHandle] Func<T> onCanceled) =>
        this.kind switch
        {
            // ReSharper disable once NullableWarningSuppressionIsUsed - This object can only be constructed with
            // kind being AsyncOutcomeKind.Succeeded when it sets this.value to a non-null value.
            AsyncOutcomeKind.Succeeded => onSucceeded(this.value!),
            // ReSharper disable once NullableWarningSuppressionIsUsed - This object can only be constructed with
            // kind being AsyncOutcomeKind.Failed when it sets this.error to a non-null value.
            AsyncOutcomeKind.Failed => onFailed(this.error!),
            AsyncOutcomeKind.Canceled => onCanceled(),
            _ => throw new InvalidOperationException("Unknown value for kind.")
        };

    /// <summary>Builds a Succeeded outcome with the return value of the operation.</summary>
    public static AsyncOutcome<TResult> Succeeded(TResult value) =>
        new(kind: AsyncOutcomeKind.Succeeded, value: value, error: null);

    /// <summary>Builds a Failed outcome with the exception from the operation.</summary>
    public static AsyncOutcome<TResult> Failed(Exception error) =>
        new(kind: AsyncOutcomeKind.Failed, value: default, error: error);

    /// <summary>Builds a Canceled outcome.</summary>
    public static AsyncOutcome<TResult> Canceled() =>
        new(kind: AsyncOutcomeKind.Canceled, value: default, error: null);

    /// <summary>The three ends of an item.</summary>
    private enum AsyncOutcomeKind
    {
        /// <summary>
        ///     The operation returned a value. See
        ///     <see cref="AsyncOutcome{TResult}.value" />.
        /// </summary>
        Succeeded,

        /// <summary>
        ///     The operation threw an exception. See
        ///     <see cref="AsyncOutcome{TResult}.error" />.
        /// </summary>
        Failed,

        /// <summary>
        ///     A cancellation stopped the operation, or the operation had no start because
        ///     a cancellation removed it with the Queued status. The pipeline never
        ///     publishes this outcome, at each return value of OnCompleted. See
        ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCompleted" />.
        /// </summary>
        Canceled
    }
}

/// <summary>
///     What the engine reads from one OnCompleted call. The state that the call
///     returned stays with the <see cref="IStateManager{TInput}" />.
/// </summary>
internal readonly struct AsyncCompletionDecision<TInput>(
    in bool publish,
    in IReadOnlyList<AsyncToStart<TInput>> next)
{
    internal bool Publish { get; } = publish;

    internal IReadOnlyList<AsyncToStart<TInput>> Next { get; } = next;
}

/// <summary>
///     Removes the type of the state of a strategy. Thus,
///     <see cref="AsyncMapExecutionManager{TInput,TResult,TStrategyInput}" /> can
///     hold a strategy with its state, and that class is not generic over the
///     state. That keeps TState out of each MapAsync signature. See
///     <see cref="StateManager{TInput,TState}" />, which is the only
///     implementation.
/// </summary>
internal interface IStateManager<TInput>
{
    /// <summary>
    ///     Makes the empty index of the queue for the strategy, or gives null where
    ///     the strategy makes none. See <see cref="AsyncTrackedIndex{TInput}" />.
    /// </summary>
    AsyncTrackedIndex<TInput>? CreateIndex();

    /// <summary>
    ///     Sends the call to
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> with the
    ///     current state, and keeps the state that the call returns.
    /// </summary>
    IReadOnlyList<AsyncToStart<TInput>> Admit(
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Sends the call to
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCompleted" /> with the
    ///     current state, and keeps the state that the call returns.
    /// </summary>
    AsyncCompletionDecision<TInput> OnCompleted(
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Sends the call to
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" /> with the
    ///     current state, and keeps the state that the call returns.
    /// </summary>
    IReadOnlyList<AsyncToStart<TInput>> OnCanceled(
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);
}

/// <summary>
///     Holds a strategy instance with the <typeparamref name="TState" /> of a
///     single MapAsync call. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.CreateStateManager" />.
///     Thus, the execution engine can call each method of a strategy, and does not
///     know <typeparamref name="TState" />.
/// </summary>
/// <remarks>
///     <para>
///         A strategy does not change its state. It returns the next state, and
///         this object keeps it for the next call. Each call runs in a
///         transaction, and a listener can make that transaction fail after the
///         call. Thus, this object registers with the transaction at the first
///         call in it. A commit keeps the new state, and a discard keeps the
///         state from before the transaction. The state then agrees with the
///         queue of the pipeline, which is a cell and does the same.
///     </para>
///     <para>
///         The state is not in a cell. A read of a cell gives the value from the
///         start of the transaction. Two calls can come in one transaction: a
///         result can fire the input stream, thus OnCompleted and Admit run one
///         after the other. The second call must get the state from the first.
///         The engine keeps its queue for that same cause. See
///         completedQueueAndOwner.
///     </para>
/// </remarks>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
file sealed class StateManager<TInput, TState>(
    in AsyncConcurrencyStrategy<TInput, TState> strategy,
    in TState state)
    : IStateManager<TInput>, ILastAction
{
    private readonly AsyncConcurrencyStrategy<TInput, TState> strategy = strategy;

    // The state from the last transaction that committed. It is equal to `state` where no open
    // transaction called the strategy.
    private TState committed = state;

    private bool isRegistered;

    private TState state = state;

    public AsyncTrackedIndex<TInput>? CreateIndex() => this.strategy.CreateIndex();

    public IReadOnlyList<AsyncToStart<TInput>> Admit(
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        AsyncStrategyStep<TInput, TState> step =
            this.strategy.Admit(state: this.state, incoming: incoming, tracked: tracked)
            ?? throw new InvalidOperationException("Admit returned null.");

        this.Keep(step.State);

        return step.Start;
    }

    public AsyncCompletionDecision<TInput> OnCompleted(
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        AsyncStrategyResult<TInput, TState> result =
            this.strategy.OnCompleted(
                state: this.state,
                item: item,
                completion: completion,
                tracked: tracked)
            ?? throw new InvalidOperationException("OnCompleted returned null.");

        this.Keep(result.State);

        return new AsyncCompletionDecision<TInput>(publish: result.Publish, next: result.Next);
    }

    public IReadOnlyList<AsyncToStart<TInput>> OnCanceled(
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
    {
        AsyncStrategyStep<TInput, TState> step =
            this.strategy.OnCanceled(state: this.state, canceled: canceled, tracked: tracked)
            ?? throw new InvalidOperationException("OnCanceled returned null.");

        this.Keep(step.State);

        return step.Start;
    }

    void ILastAction.Commit(TransactionInternal transaction)
    {
        this.committed = this.state;
        this.isRegistered = false;
    }

    void ILastAction.Discard(TransactionInternal transaction)
    {
        this.state = this.committed;
        this.isRegistered = false;
    }

    // The engine calls a strategy only in a transaction. See AsyncMapExecutionManager.
    private void Keep(TState next)
    {
        if (!this.isRegistered)
        {
            this.isRegistered = true;
            TransactionInternal.CurrentTransaction().Last(this);
        }

        this.state = next;
    }
}

/// <summary>
///     A value that a MapAsync pipeline tracks, from its admission until its
///     promotion, its end, or its cancellation. It is also the one object that
///     identifies the value in <see cref="AsyncToStart{TInput}" /> and in
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCompleted" />. It is
///     opaque. A strategy can keep one, usually in the state of its call, to
///     promote it after this or to identify it again at its end, and can read its
///     Value. A strategy cannot make one. Thus, in a pipeline, each instance comes
///     from an <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> call. A
///     test of a strategy makes one with
///     <see cref="Testing.AsyncStrategyTesting.CreateItem{TInput}" />. A
///     strategy always receives the same instance that it got before. Thus,
///     ReferenceEquals, or ==, is sufficient to identify an admitted value in its
///     state. An equal <see cref="Id" /> gives the same answer.
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The interface is internal, and no caller sees it.
public sealed class AsyncQueuedItem<TInput> : ICancelableItem
{
    // The two calls that this item makes to its pipeline. One object holds them for each item of the
    // pipeline, thus an item holds one reference and not two.
    private readonly AsyncItemPipeline<TInput> pipeline;

    // The execution context of the send that admitted this item, until the start of the operation.
    // Where the operation ends in a transaction of other code, this is also the context of that end,
    // until the flush after that transaction. It is null for an item that a test makes, and where the
    // sender suppressed the flow of its context.
    private ExecutionContext? context;

    // The id of the transaction that asked for a cancel of this item, and zero for none. That
    // cancel is a posted action of the transaction, thus the record of the source does not show
    // it before the commit. The pipeline reads this field in that transaction. A transaction
    // that fails keeps its id here, and no subsequent transaction has that id.
    private long cancelAskedIn;

    internal AsyncQueuedItem(
        Guid id,
        long sequence,
        object? indexKey,
        TInput value,
        AsyncItemCancellationSource cancellation,
        AsyncItemPipeline<TInput> pipeline,
        ExecutionContext? context)
    {
        this.Id = id;
        this.Sequence = sequence;
        this.IndexKey = indexKey;
        this.Value = value;
        this.Cancellation = cancellation;
        this.pipeline = pipeline;
        this.context = context;
    }

    // For an item that no pipeline admits. A test of a strategy makes one.
    internal AsyncQueuedItem(
        Guid id,
        long sequence,
        object? indexKey,
        TInput value,
        AsyncItemCancellationSource cancellation,
        Action<Exception> reportCancelFailure,
        Action<AsyncQueuedItem<TInput>> endIfQueued)
        : this(
            id: id,
            sequence: sequence,
            indexKey: indexKey,
            value: value,
            cancellation: cancellation,
            pipeline: new AsyncItemPipeline<TInput>(
                reportCancelFailure: reportCancelFailure,
                endIfQueued: endIfQueued),
            context: null)
    {
    }

    /// <summary>
    ///     The identity of this item. The pipeline assigns it at the admission, and no
    ///     other admitted value has it. An equal ID means the same tracked value.
    /// </summary>
    public Guid Id { get; }

    /// <summary>The value of this item at its admission.</summary>
    public TInput Value { get; }

    // The position of this item in the sequence of the admissions of its pipeline, and its key in
    // the queue of the pipeline. The pipeline gives each admission a higher number than the
    // admission before it. An item that a test makes has zero.
    internal long Sequence { get; }

    // The key that the index of the strategy calculated for this item at its admission, or null.
    // The pipeline calculates no key where the strategy makes no index, or where the queue is short.
    // See AsyncTrackedIndex.
    internal object? IndexKey { get; }

    /// <summary>
    ///     The source of the cancellation of this item, with the record of a cancel
    ///     that committed. <see cref="Cancel" /> cancels this source, and the
    ///     execution engine gives its token to the operation. A token from the
    ///     strategy is linked with it. It is
    ///     internal, because a strategy cancels through <see cref="Cancel" /> and
    ///     does not use this field.
    /// </summary>
    internal AsyncItemCancellationSource Cancellation { get; }

    /// <summary>
    ///     Cancels this tracked item. It is the mechanism of a cancelAll stream and of
    ///     a cancelMatching stream, and a strategy can use it for its own schedule.
    ///     For example, SwitchLatest replaces its previous run with it. It operates on
    ///     an item with the Queued status and on an item with the Running status. The
    ///     pipeline does not start a Queued item at its turn, and a Running operation
    ///     stops only if it monitors the CancellationToken that it got. In each
    ///     condition the item ends as Canceled, thus
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" /> runs for
    ///     it and can start the next operation.
    ///     A call on an item that ended, on an item that a previous call canceled, or
    ///     on an item at its end is safe. Those calls do nothing and are not errors,
    ///     thus a strategy with a stale reference does not monitor the time when an
    ///     item stops being cancellable.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A cancellation is an effect out of the graph. Thus, where a transaction
    ///         is open on this thread, the cancel waits for the commit of that
    ///         transaction. A strategy calls this from Admit, OnCompleted, or
    ///         OnCanceled, and each of those runs in a transaction. The pipeline
    ///         records the cancel after the commit, before a transaction on a
    ///         different thread can start. From that transaction, the item does not
    ///         start and does not publish. The token of the item changes after the
    ///         transaction ends. Thus, the code that the callbacks of the token run
    ///         has no transaction open.
    ///     </para>
    ///     <para>
    ///         A callback on the token can throw. After a commit, that throw has no
    ///         caller, and it goes to handleException. With no transaction open, the
    ///         cancel runs immediately, and the throw goes to the caller.
    ///     </para>
    ///     <para>
    ///         An item with the Queued status runs no operation, thus nothing
    ///         observes its token. The pipeline ends such an item after the
    ///         transaction of the cancel, in a transaction of its own. The items that
    ///         one transaction cancels go to one OnCanceled call. With no transaction
    ///         open, this call opens that transaction, and thus waits for a
    ///         transaction that a different thread holds open.
    ///     </para>
    /// </remarks>
    public void Cancel()
    {
        // A second cancel does nothing. The first one asked for the end of a Queued item.
        if (this.IsCancelRequested)
        {
            return;
        }

        TransactionInternal? current = TransactionInternal.GetCurrentTransaction();

        if (current is null)
        {
            // A callback of the token can throw. The item must end also then.
            try
            {
                this.CancelNow();
            }
            finally
            {
                this.pipeline.EndIfQueued(this);
            }

            return;
        }

        this.cancelAskedIn = current.Id;
        TransactionInternal.PostImpl(action: static item => item.CommitTheCancel(), state: this);
        this.pipeline.EndIfQueued(this);
    }

    /// <summary>
    ///     True when a cancellation holds this item: one that committed, or one that
    ///     the transaction on this thread asked for.
    /// </summary>
    /// <remarks>
    ///     A strategy that reads the items that the pipeline tracks uses this to
    ///     ignore an item that it canceled. An item with the Running status keeps
    ///     that status until its operation ends, and this is true for it from the
    ///     cancel. An item with the Queued status ends after the transaction that
    ///     canceled it. In that transaction, a subsequent read of the tracked items
    ///     finds it also, and this is true for it.
    /// </remarks>
    public bool IsCancelRequested
    {
        get
        {
            if (this.Cancellation.IsCancelCommitted)
            {
                return true;
            }

            if (this.cancelAskedIn == 0)
            {
                return false;
            }

            TransactionInternal? current = TransactionInternal.GetCurrentTransaction();

            return current != null && current.Id == this.cancelAskedIn;
        }
    }

    // The cancel for the token of an Execute call. The token stays canceled where a transaction on this
    // thread fails, thus this waits for the end of that transaction and not for its commit. A throw
    // from a callback of the token of the item goes to handleException, because the caller canceled a
    // token of its own and cannot know that callback.
    void ICancelableItem.CancelForTheCaller()
    {
        if (TransactionInternal.HasCurrentTransaction())
        {
            TransactionInternal.AfterReleaseImpl((this as ICancelableItem).CancelForTheCaller);

            return;
        }

        if (this.IsCancelRequested)
        {
            return;
        }

        this.Cancellation.CommitCancel();
        this.CancelAfterTheRelease();
        this.pipeline.EndIfQueued(this);
    }

    // The cancel with no transaction open. It does not get the lock, because the record and the
    // token must not wait for a transaction on a different thread. A flush on a different thread
    // reads the record before this write or after it. Thus, the item publishes, or it ends as
    // Canceled. The end of a Queued item comes after this, in Cancel, and that end does wait.
    //
    // The execution engine disposes the source of an item at its end, thus a stale reference
    // can come here after that disposal. CancelOnce does nothing then.
    private void CancelNow()
    {
        this.Cancellation.CommitCancel();
        this.Cancellation.CancelOnce();
    }

    // The posted action of Cancel. It runs after the commit, while the transaction holds the
    // lock, thus no transaction on a different thread comes between the commit and the record.
    // The source cancels after the release of the lock. See AsyncItemCancellationSource.
    private void CommitTheCancel()
    {
        this.Cancellation.CommitCancel();
        TransactionInternal.AfterReleaseImpl(this.CancelAfterTheRelease);
    }

    // The transaction that asked for the cancel is complete, thus a throw from a callback of the
    // token has no caller. The callbacks are the code of a user. See RunUserCode.
    //
    // At the depth limit of the core, a callback of the token cannot open a transaction on this
    // thread. Thus, the cancel then goes to the thread pool. See AsyncMapPool.
    private void CancelAfterTheRelease()
    {
        if (AsyncMapPool.RunsOnThePoolAtTheLimit(
                state: this,
                work: static item => item.CancelAfterTheRelease(),
                onFailure: static (item, failure) => item.pipeline.ReportCancelFailure(failure)))
        {
            return;
        }

        try
        {
            AsyncMapTrampoline.RunUserCode(
                code: static cancellation =>
                {
                    cancellation.CancelOnce();

                    return UnitInternal.Value;
                },
                state: this.Cancellation);
        }
        catch (Exception failure)
        {
            this.pipeline.ReportCancelFailure(failure);
        }
    }

    // Keeps the execution context of this thread for a flush after a transaction. See TakeContext.
    internal void KeepTheContext() => this.context = ExecutionContext.Capture();

    // Gives the execution context to the start of the operation, or to that flush, one time. After
    // that, this item does not keep the ambient data of the sender alive.
    internal ExecutionContext? TakeContext()
    {
        ExecutionContext? taken = this.context;

        this.context = null;

        return taken;
    }
}

// What an item asks of its pipeline. A pipeline makes one, and each of its items holds it.
internal sealed class AsyncItemPipeline<TInput>(
    in Action<Exception> reportCancelFailure,
    in Action<AsyncQueuedItem<TInput>> endIfQueued)
{
    internal Action<Exception> ReportCancelFailure { get; } = reportCancelFailure;

    // Asks for the end of an item, where the item has the Queued status. A Queued item runs no
    // operation, thus nothing observes its token, and no other code ends it.
    internal Action<AsyncQueuedItem<TInput>> EndIfQueued { get; } = endIfQueued;
}

/// <summary>A tracked item to start now, or to promote now from Queued to Running.</summary>
/// <remarks>
///     A list of these names each item one time at the most, and only an item
///     that the pipeline tracks with the Queued status. The engine throws
///     InvalidOperationException for a list that does not obey this rule. The
///     transaction of that call then fails, and no item of that list starts.
/// </remarks>
[PublicAPI]
public sealed class AsyncToStart<TInput>
{
    /// <summary>An empty list of items to start, for a decision that starts no items.</summary>
    public static readonly IReadOnlyList<AsyncToStart<TInput>> None = [];

    /// <exception cref="ArgumentNullException"><paramref name="item" /> is null.</exception>
    public AsyncToStart(AsyncQueuedItem<TInput> item, CancellationToken strategyToken = default)
    {
        this.Item = item ?? throw new ArgumentNullException(nameof(item));
        this.StrategyToken = strategyToken;
    }

    /// <summary>
    ///     The admitted item to start or to promote. It comes from a previous Admit
    ///     call.
    /// </summary>
    public AsyncQueuedItem<TInput> Item { get; }

    /// <summary>
    ///     An optional second cancellation source to link into this run, with the
    ///     source of the item. It is not necessary to cancel an item that the strategy
    ///     controls, because <see cref="AsyncQueuedItem{TInput}.Cancel" /> does that.
    ///     Use this to attach a run to an external source: a timeout for one
    ///     operation, an ambient operation token, or a shared token for a batch of
    ///     work. At each other time, keep the default.
    /// </summary>
    public CancellationToken StrategyToken { get; }
}

/// <summary>
///     One item that a MapAsync pipeline tracks now, with its status. A strategy
///     reads a list of these for the queue of the pipeline. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> and
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCompleted" />. A test of
///     a strategy makes one with
///     <see cref="Testing.AsyncStrategyTesting.Track{TInput}" />.
/// </summary>
/// <typeparam name="TInput">The input type of the strategy.</typeparam>
[PublicAPI]
public sealed class AsyncTrackedItem<TInput>
{
    internal AsyncTrackedItem(AsyncQueuedItem<TInput> item, AsyncItemStatus status)
    {
        this.Item = item;
        this.Status = status;
    }

    /// <summary>
    ///     The item, as the strategy received it at its admission. It is the same
    ///     instance, thus ReferenceEquals recognizes it, Id recognizes it, and Cancel
    ///     on it cancels this item.
    /// </summary>
    public AsyncQueuedItem<TInput> Item { get; }

    /// <summary>The status of this item now: Queued, or Running.</summary>
    public AsyncItemStatus Status { get; }

    internal AsyncTrackedItem<TInput> WithStatus(AsyncItemStatus status) => new(item: this.Item, status: status);
}

/// <summary>
///     How an item ended, which is what a strategy reads. It carries no result
///     value: the pipeline makes the result of a MapAsync operation after the
///     strategy decides, and only for an item that it publishes. See
///     <see cref="ResultFactory{TResult}.Construct" />.
///     <para>
///         Succeeded says that the operation returned. The pipeline publishes an
///         error for such an item when the function that makes the result throws.
///     </para>
///     <para>
///         A cancellation is not one of these ends. It goes to
///         <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" />,
///         which reads the items alone, because a canceled end carries nothing to
///         read.
///     </para>
/// </summary>
[PublicAPI]
public sealed class AsyncCompletion
{
    /// <summary>
    ///     The exception from the operation when <see cref="kind" /> is Failed, and
    ///     null at each other time.
    /// </summary>
    private readonly Exception? error;

    // Match is the only path to the data, as it is for AsyncOutcome below. Thus, a strategy
    // cannot read the error and also ignore the end that has none.
    private readonly AsyncCompletionKind kind;

    private AsyncCompletion(AsyncCompletionKind kind, Exception? error)
    {
        this.kind = kind;
        this.error = error;
    }

    /// <summary>Runs the handler for the end of this item, and returns its value.</summary>
    /// <typeparam name="T">The type that each handler returns.</typeparam>
    /// <param name="onSucceeded">Handles an operation that returned.</param>
    /// <param name="onFailed">
    ///     Handles a run with an error, with the exception from the
    ///     operation.
    /// </param>
    /// <returns>The value that the handler returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSucceeded" /> or <paramref name="onFailed" /> is null.
    /// </exception>
    public T Match<T>(
        [InstantHandle] Func<T> onSucceeded,
        [InstantHandle] Func<Exception, T> onFailed)
    {
        ThrowHelper.ThrowIfNull(argument: onSucceeded, paramName: nameof(onSucceeded));
        ThrowHelper.ThrowIfNull(argument: onFailed, paramName: nameof(onFailed));

        return this.kind switch
        {
            AsyncCompletionKind.Succeeded => onSucceeded(),
            // ReSharper disable once NullableWarningSuppressionIsUsed - This object can only be constructed with
            // kind being AsyncCompletionKind.Failed when it sets this.error to a non-null value.
            AsyncCompletionKind.Failed => onFailed(this.error!),
            _ => throw new InvalidOperationException("Unknown value for kind.")
        };
    }

    /// <summary>
    ///     Runs the handler for the end of this item. The two handlers are
    ///     necessary, as they are for <see cref="Match{T}" />. Thus, a strategy
    ///     cannot read one end and ignore the other.
    /// </summary>
    /// <param name="onSucceeded">Handles an operation that returned.</param>
    /// <param name="onFailed">
    ///     Handles a run with an error, with the exception from the operation.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSucceeded" /> or <paramref name="onFailed" /> is null.
    /// </exception>
    public void MatchVoid(
        [InstantHandle] Action onSucceeded,
        [InstantHandle] Action<Exception> onFailed)
    {
        ThrowHelper.ThrowIfNull(argument: onSucceeded, paramName: nameof(onSucceeded));
        ThrowHelper.ThrowIfNull(argument: onFailed, paramName: nameof(onFailed));

        switch (this.kind)
        {
            case AsyncCompletionKind.Succeeded:
                onSucceeded();
                break;
            case AsyncCompletionKind.Failed:
                // ReSharper disable once NullableWarningSuppressionIsUsed - This object can only be constructed with
                // kind being AsyncCompletionKind.Failed when it sets this.error to a non-null value.
                onFailed(this.error!);
                break;
            default:
                throw new InvalidOperationException("Unknown value for kind.");
        }
    }

    /// <summary>Builds a Succeeded end, for an operation that returned.</summary>
    public static AsyncCompletion Succeeded() => new(kind: AsyncCompletionKind.Succeeded, error: null);

    /// <summary>Builds a Failed end with the exception from the operation.</summary>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="error" /> is null.
    /// </exception>
    public static AsyncCompletion Failed(Exception error)
    {
        ThrowHelper.ThrowIfNull(argument: error, paramName: nameof(error));

        return new AsyncCompletion(kind: AsyncCompletionKind.Failed, error: error);
    }

    /// <summary>The two ends that a strategy can publish.</summary>
    private enum AsyncCompletionKind
    {
        /// <summary>The operation returned.</summary>
        Succeeded,

        /// <summary>
        ///     The operation threw an exception. See
        ///     <see cref="AsyncCompletion.error" />.
        /// </summary>
        Failed
    }
}

/// <summary>
///     The answer of a strategy for a new value, or for a cancellation. It holds
///     the state of the strategy after the call and the items to start. It has no
///     publish decision, because an admission and a cancellation publish nothing. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.Admit" /> and
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" />.
/// </summary>
[PublicAPI]
public sealed class AsyncStrategyStep<TInput, TState>
{
    /// <summary>Builds the answer of a strategy from its next state and the items to start.</summary>
    /// <param name="state">
    ///     The state of the strategy after this call. The pipeline gives it to the
    ///     next call. Give the state that this call got where nothing changes.
    /// </param>
    /// <param name="start">
    ///     Tracked items to start now, or to promote now. Give
    ///     <see cref="AsyncToStart{TInput}.None" /> for no items.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="start" /> is null.</exception>
    public AsyncStrategyStep(TState state, IReadOnlyList<AsyncToStart<TInput>> start)
    {
        // A custom strategy makes this object. A null here fails in the engine, and the
        // message there names nothing that the author of that strategy can act on.
        this.State = state;
        this.Start = start ?? throw new ArgumentNullException(nameof(start));
    }

    /// <summary>The state of the strategy after this call.</summary>
    public TState State { get; }

    /// <summary>
    ///     Tracked items to start now, or to promote now, because of this
    ///     decision.
    /// </summary>
    public IReadOnlyList<AsyncToStart<TInput>> Start { get; }
}

/// <summary>
///     The answer of a strategy for one end that can send. It holds the state of
///     the strategy after the call, the publish decision for that outcome, and the
///     items to start next. A cancellation has no such answer, because it
///     publishes nothing. See
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.OnCanceled" />, which
///     gives an <see cref="AsyncStrategyStep{TInput,TState}" />.
/// </summary>
[PublicAPI]
public sealed class AsyncStrategyResult<TInput, TState>
{
    /// <summary>Builds the answer of a strategy from its next state and its two decisions.</summary>
    /// <param name="state">
    ///     The state of the strategy after this call. The pipeline gives it to the
    ///     next call. Give the state that this call got where nothing changes.
    /// </param>
    /// <param name="publish">
    ///     True when the pipeline sends the outcome that ended now to the results or
    ///     to the errors. False is the same as a cancellation for a caller: the
    ///     pipeline sends nothing for that item.
    /// </param>
    /// <param name="next">
    ///     Tracked items to start now, or to promote now. Give
    ///     <see cref="AsyncToStart{TInput}.None" /> for no items.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="next" /> is null.</exception>
    public AsyncStrategyResult(TState state, bool publish, IReadOnlyList<AsyncToStart<TInput>> next)
    {
        // A custom strategy makes this object. A null here fails in the engine, and the
        // message there names nothing that the author of that strategy can act on.
        this.State = state;
        this.Publish = publish;
        this.Next = next ?? throw new ArgumentNullException(nameof(next));
    }

    /// <summary>The state of the strategy after this call.</summary>
    public TState State { get; }

    /// <summary>True when the pipeline sends the outcome that ended now.</summary>
    public bool Publish { get; }

    /// <summary>
    ///     Tracked items to start now, or to promote now, because of this
    ///     decision.
    /// </summary>
    public IReadOnlyList<AsyncToStart<TInput>> Next { get; }
}

/// <summary>
///     The one internal entry point for the public MapAsync surface of each
///     language wrapper. It connects an impure asynchronous operation to the FRP
///     graph. It listens on a Stream&lt;TInput&gt;, runs an async operation for
///     each send, puts the result into a StreamSink&lt;TResult&gt;, and gives the
///     Queued items and the Running items. It can also connect to streams that
///     cancel Queued work and Running work. There is only this one method, in its
///     most general shape. Each wrapper holds the short overloads that remove the
///     types, or that connect TInput and TResult to the types of a strategy. Those
///     are AsyncStreamExtensions in SodaFlow.Async and the mapAsync family in
///     SodaFlow.FSharp.Async. Each language has a different short shape, and each
///     wrapper has a different type for a value that the strategy does not use.
/// </summary>
internal static class AsyncStreamUtility
{
    /// <summary>
    ///     Runs <paramref name="operation" /> for each send of
    ///     <paramref name="source" />. It sends a value that succeeded to
    ///     <paramref name="results" /> and a value with an error to
    ///     <paramref name="errors" />. It needs no relation between
    ///     <typeparamref name="TInput" /> and <typeparamref name="TStrategyInput" />,
    ///     because the caller gives <paramref name="inputConverter" /> explicitly.
    ///     Thus, the narrower overloads of each wrapper give their own short shape
    ///     only with the arguments here: an identity converter where the types agree,
    ///     and a constant converter where the strategy does not use the value.
    /// </summary>
    /// <typeparam name="TInput">
    ///     The type in the source stream. It is the input for each call of
    ///     <paramref name="operation" />, the type in
    ///     <see cref="AsyncMapStatus{TInput}.ItemsCell" />, and the type that
    ///     <paramref name="cancelMatchingStream" /> compares.
    /// </typeparam>
    /// <typeparam name="TResult">
    ///     The type that <paramref name="operation" /> gives when it succeeds. The
    ///     pipeline sends it to <paramref name="results" />.
    /// </typeparam>
    /// <typeparam name="TStrategyInput">
    ///     The input type of <paramref name="strategy" />. The compiler infers it from
    ///     the type of <paramref name="strategy" />, and no caller gives it
    ///     explicitly. It needs no inheritance relation to
    ///     <typeparamref name="TInput" />, because <paramref name="inputConverter" />
    ///     makes it explicitly.
    /// </typeparam>
    /// <param name="source">
    ///     The stream of inputs. The pipeline gives each send to
    ///     <paramref name="strategy" />, and the strategy starts it immediately or
    ///     makes it wait. After a disposal of the status, the pipeline ignores each
    ///     subsequent send.
    /// </param>
    /// <param name="results">
    ///     This is necessary. The pipeline sends the return value of each operation
    ///     that succeeded here, in the sequence of their ends and not in the sequence
    ///     of the inputs.
    ///     The pipeline does not send a result from a run that a different run
    ///     replaced, or from a run that a cancellation stopped. See
    ///     <paramref name="strategy" />.
    /// </param>
    /// <param name="errors">
    ///     This is necessary. The pipeline sends each operation with an error here.
    ///     There is no call of this method with no destination for the errors.
    /// </param>
    /// <param name="handleException">
    ///     This is necessary. The pipeline gives it each exception that has no caller
    ///     and that the errors cannot receive. A listener can stop a send, and the
    ///     pipeline can then fail to end the item or to report that failure. The
    ///     pipeline tries such an end again after each subsequent transaction, and
    ///     gives this action three failures of one end at the most. A defect in the
    ///     pipeline also comes here. The pipeline continues after each call.
    ///     A throw from this action ends the process, as a throw from the handler of a
    ///     timer system does.
    /// </param>
    /// <param name="createDeliveryException">
    ///     This is necessary. It makes the exception that the pipeline sends when a
    ///     listener stops the send of an outcome. Its arguments are the message, the
    ///     exception of the listener, and the error that the pipeline did not send.
    ///     Each language package gives the function that makes its own sealed type.
    ///     See <see cref="MapAsyncDeliveryExceptionBase" />.
    /// </param>
    /// <param name="createEndNotRecordedException">
    ///     This is necessary. It makes the exception that the Task of an Execute call
    ///     gets when the pipeline cannot record the end of the item. Its argument is
    ///     the report that the errors get. Each language package gives the function
    ///     that makes its own sealed type. See
    ///     <see cref="MapAsyncEndNotRecordedExceptionBase" />.
    /// </param>
    /// <param name="operation">
    ///     The asynchronous work for each input. The pipeline calls it inline, thus it
    ///     does not go to a thread pool before its own await. It receives a
    ///     CancellationToken that combines the cancellation of this item with each
    ///     token from the strategy. An operation that obeys that token lets
    ///     <paramref name="cancelAllStream" />, <paramref name="cancelMatchingStream" />, and
    ///     <paramref name="cancelOnDispose" /> stop work that started. An operation
    ///     that ignores the token continues to its end, and the cancellation then only
    ///     stops the publication of its result. There is no overload with no token.
    ///     An item that starts at its admission starts on the thread that sent its
    ///     input. An item that waits starts on the thread that ended an earlier item,
    ///     usually a thread of the pool. Thus, the operation must not depend on a
    ///     synchronization context that it captured, and must move work to a different
    ///     thread itself.
    /// </param>
    /// <param name="strategy">
    ///     The control of requests that overlap. A strategy instance holds no state of
    ///     its own, and more than one MapAsync call can use the same instance safely,
    ///     at the same time.
    ///     Each call gets its own new state manager, thus two pipelines never share a
    ///     scheduling state.
    /// </param>
    /// <param name="inputConverter">
    ///     Changes each <typeparamref name="TInput" /> value to the
    ///     <typeparamref name="TStrategyInput" /> of <paramref name="strategy" />,
    ///     before the admission.
    /// </param>
    /// <param name="cancelAllStream">
    ///     This is optional. Each send cancels each tracked operation, Queued or
    ///     Running. The pipeline does not start a canceled Queued item at its turn. A
    ///     cancellation stops a Running operation only if that operation monitors its
    ///     CancellationToken.
    /// </param>
    /// <param name="cancelMatchingStream">
    ///     This is optional. Each send cancels the tracked operations, Queued or
    ///     Running, whose input value is in the collection of that send, as
    ///     <paramref name="cancelMatchingComparer" /> compares them. The limits of
    ///     <paramref name="cancelAllStream" /> also apply here.
    /// </param>
    /// <param name="cancelOnDispose">
    ///     True when a disposal of the <see cref="AsyncMapStatus{TInput}" /> also
    ///     cancels each item that the pipeline tracks at that time, Queued or Running.
    ///     The default is true. At each value, a disposal always stops the admission
    ///     of more values. This code sets the value here, at the setup, and not as a
    ///     parameter of Dispose, because IDisposable.Dispose() is the only path to a
    ///     disposal.
    ///     A disposal does not stop the output. Each operation that runs continues to
    ///     its end and publishes to <paramref name="results" /> or to
    ///     <paramref name="errors" /> after the call returns. With true that output is
    ///     usually not important, because the pipeline never publishes a canceled
    ///     outcome and an operation that obeys its token makes none. An operation that
    ///     ignores its token makes one, and with false that output is the purpose.
    /// </param>
    /// <param name="cancelMatchingComparer">
    ///     This is optional. It compares a value of
    ///     <paramref name="cancelMatchingStream" /> with the input of each tracked
    ///     operation. The default is <see cref="EqualityComparer{TInput}.Default" />.
    ///     It is code of the caller, and it runs in the transaction of the send. A
    ///     throw from it fails that transaction and cancels nothing.
    /// </param>
    /// <returns>
    ///     An <see cref="AsyncMapStatus{TInput}" />. IsRunningCell is a
    ///     Cell&lt;bool&gt; that is true while one call or more has the Running
    ///     status, and a Queued item does not make it true. It updates with no glitch,
    ///     in the transaction of the event that changes it. ItemsCell gives each
    ///     tracked value with its status. A disposal of the status stops the pipeline.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="source" />, <paramref name="results" />,
    ///     <paramref name="errors" />, <paramref name="handleException" />,
    ///     <paramref name="createDeliveryException" />,
    ///     <paramref name="createEndNotRecordedException" />, <paramref name="operation" />,
    ///     or <paramref name="strategy" /> is null.
    /// </exception>
    internal static AsyncMapStatus<TInput, TResult> MapAsyncImpl<TInput, TResult, TStrategyInput>(
        this Stream<TInput> source,
        StreamSink<TResult> results,
        StreamSink<Exception> errors,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        MapAsyncOperation<TInput, TResult> operation,
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        Stream<UnitInternal>? cancelAllStream = null,
        Stream<IReadOnlyCollection<TInput>>? cancelMatchingStream = null,
        bool cancelOnDispose = true,
        IEqualityComparer<TInput>? cancelMatchingComparer = null)
    {
        ThrowHelper.ThrowIfNull(argument: source, paramName: nameof(source));
        ThrowHelper.ThrowIfNull(argument: results, paramName: nameof(results));
        ThrowHelper.ThrowIfNull(argument: errors, paramName: nameof(errors));
        ThrowHelper.ThrowIfNull(argument: handleException, paramName: nameof(handleException));
        ThrowHelper.ThrowIfNull(argument: createDeliveryException, paramName: nameof(createDeliveryException));

        ThrowHelper.ThrowIfNull(
            argument: createEndNotRecordedException,
            paramName: nameof(createEndNotRecordedException));

        ThrowHelper.ThrowIfNull(argument: operation, paramName: nameof(operation));
        ThrowHelper.ThrowIfNull(argument: strategy, paramName: nameof(strategy));

        return new AsyncMapSinkExecutionManager<TInput, TResult, TStrategyInput>(
            strategy: strategy,
            inputConverter: inputConverter,
            resultsStreamSink: results,
            errorsStreamSink: errors,
            handleException: handleException,
            createDeliveryException: createDeliveryException,
            createEndNotRecordedException: createEndNotRecordedException,
            operation: operation,
            cancelAllStream: cancelAllStream,
            cancelMatchingStream: cancelMatchingStream,
            cancelOnDispose: cancelOnDispose,
            cancelMatchingComparer: cancelMatchingComparer ?? EqualityComparer<TInput>.Default).Attach(source);
    }
}

/// <summary>
///     The face of a strategy that is not generic over <c>TState</c>. It is the
///     type that a MapAsync call accepts. Code out of this library cannot subclass
///     it directly. To write a custom strategy, subclass
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}" />.
/// </summary>
[PublicAPI]
// This type keeps the TState of a strategy out of each MapAsync signature. A caller and the
// execution engine see only this type, and never AsyncConcurrencyStrategy<TInput, TState>. The
// internal constructor prevents an external subclass.
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncConcurrencyStrategyBase<TInput>
{
    internal AsyncConcurrencyStrategyBase()
    {
    }

    /// <summary>
    ///     Makes the <see cref="IStateManager{TInput}" /> for one
    ///     MapAsync call. See
    ///     <see cref="AsyncConcurrencyStrategy{TInput,TState}.CreateState" />.
    /// </summary>
    internal abstract IStateManager<TInput> CreateStateManager();
}

/// <summary>
///     The base class of a MapAsync scheduling strategy, which is the admission
///     and the sequence of a stream of async requests. A strategy answers two
///     questions, and each answer is data.
///     <see cref="Admit" /> answers "which items start now for this new tracked
///     value?" and <see cref="OnCompleted" /> answers "which items start next for
///     this outcome, and does the pipeline publish it?". A strategy answers only
///     from a <typeparamref name="TState" /> that it gets with each call, and each
///     answer gives the state for the next call. A strategy does not change the
///     state that it gets, and a strategy instance holds no state of its own.
///     <see cref="CreateState" /> makes the first state for each MapAsync call.
///     Thus, more than one MapAsync call can use the same strategy instance
///     safely, at the same time. The execution engine of a MapAsync call holds
///     the <typeparamref name="TState" /> of each call. It is the only code that
///     gives that state back to the strategy. <see cref="Admit" /> and
///     <see cref="OnCompleted" /> cannot use the result sink, the error sink, or a
///     Task, and cannot start a Task. The two methods give a description of the
///     necessary operations, and the execution engine does them. The one
///     imperative operation is
///     <see cref="AsyncQueuedItem{TInput}.Cancel" />, which cancels
///     an item that the strategy controls. It publishes nothing and starts
///     nothing. It goes to the cancellation path of an external cancelAll stream,
///     thus the item ends through <see cref="OnCanceled" /> as each other
///     canceled item does. The identity of an item at its end is the item that
///     the strategy got in <see cref="Admit" />. There is no second handle. Keep
///     the item in <typeparamref name="TState" /> to identify it again after this.
///     <para>
///         The state follows the transactions of the pipeline. Each method runs in
///         a transaction, and a listener can make that transaction fail after the
///         call. The pipeline then discards the state that the call returned, with
///         its edit of the queue. The next call gets the state from before that
///         transaction. This holds for a state that is a value. A strategy
///         that changes an object in its state, and returns that same object,
///         keeps the change after a failure.
///     </para>
/// </summary>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class AsyncConcurrencyStrategy<TInput, TState>
    : AsyncConcurrencyStrategyBase<TInput>
{
    internal override IStateManager<TInput> CreateStateManager() =>
        new StateManager<TInput, TState>(strategy: this, state: this.CreateState());

    // The first state, for AsyncStrategyTesting. CreateState is protected, thus that class cannot
    // call it.
    internal TState CreateFirstState() => this.CreateState();

    // The index of the queue that a strategy of the library keeps, for each MapAsync call. A
    // custom strategy cannot override this, thus it gets null. See AsyncTrackedIndex.
    internal virtual AsyncTrackedIndex<TInput>? CreateIndex() => null;

    /// <summary>
    ///     Makes the first scheduling state of one MapAsync call. The engine calls this
    ///     one time for each call. Thus, two pipelines with the same strategy instance never read the state of
    ///     the other, also when the two run at the same time.
    /// </summary>
    protected abstract TState CreateState();

    /// <summary>
    ///     Gives the items to start now for a new admitted value, and the state of
    ///     the strategy after that admission. The pipeline tracks that value with the
    ///     Queued status. See
    ///     <see cref="AsyncQueuedItem{TInput}" />. The engine always
    ///     calls this in a SodaFlow transaction, thus one call at a time reads the
    ///     state. Return an
    ///     <see cref="AsyncToStart{TInput}" /> with
    ///     <paramref name="incoming" /> to start it immediately. Without that, the
    ///     item keeps the Queued status. To start a Queued item after this, keep
    ///     <paramref name="incoming" /> in the state that this call returns, and not
    ///     only its Value. That keeps its identity and its cancellation during the
    ///     wait, and it is the value that <see cref="OnCompleted" /> gives back.
    ///     <paramref name="tracked" /> gives the same items, thus a strategy that
    ///     reads only the queue of the pipeline can keep no queue of its own.
    ///     <para>
    ///         A cancel from this call waits for the commit of its transaction. See
    ///         <see cref="AsyncQueuedItem{TInput}.Cancel" />.
    ///     </para>
    /// </summary>
    /// <param name="state">
    ///     The scheduling state of this MapAsync call, as the last call returned it.
    ///     Do not change it. Return the next state.
    /// </param>
    /// <param name="incoming">The value that the pipeline admits now.</param>
    /// <param name="tracked">
    ///     Each item that the pipeline tracks, Queued or Running, in the sequence of
    ///     their admissions. It does not hold <paramref name="incoming" />, which the
    ///     pipeline adds after this call. It holds each other item that the pipeline
    ///     tracks at this moment, with the status that item has now. An earlier edit
    ///     of this same transaction is in it. For example, an item that ended in this
    ///     transaction is gone, and an item that <see cref="OnCompleted" /> started in
    ///     this transaction is Running. This list does not change while this method
    ///     runs.
    /// </param>
    /// <returns>The state for the next call, and the tracked items to start now.</returns>
    protected internal abstract AsyncStrategyStep<TInput, TState> Admit(
        TState state,
        AsyncQueuedItem<TInput> incoming,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Gives three answers for one item whose operation returned or threw. The
    ///     answers are the state of the strategy after that end, the publish decision
    ///     for that outcome, and the tracked items to start. For
    ///     example, the next Queued item can start because of that end. The engine
    ///     always calls this in a SodaFlow transaction, as it calls
    ///     <see cref="Admit" />. Each <see cref="AsyncToStart{TInput}" />
    ///     from this method must contain an
    ///     <see cref="AsyncQueuedItem{TInput}" /> from a previous
    ///     <see cref="Admit" /> call. There is no path for a value with no admission.
    ///     <para>
    ///         One item, and never two. A stream carries one value for each
    ///         transaction, thus a transaction holds one such end at the most. A
    ///         cancellation is the one end that comes in a group, and it goes to
    ///         <see cref="OnCanceled" />.
    ///     </para>
    ///     <para>
    ///         The engine can call this method more than one time for one item. A
    ///         listener that throws in the transaction of the first call makes that
    ///         transaction fail. The engine then ends the item again in a new
    ///         transaction, and publishes nothing from that second call. The decision
    ///         and the state of the first call go with that transaction. Thus, the
    ///         second call gets the state that the first call got, and a strategy that
    ///         reads only its arguments gives the same answer.
    ///     </para>
    ///     <para>
    ///         Where the second transaction fails also, the engine ends the item again
    ///         after each subsequent transaction of the pipeline, until one commits.
    ///         Each of these calls publishes nothing, and gets the state that the last
    ///         call in a committed transaction returned. After a disposal, the engine
    ///         tries one more time.
    ///     </para>
    /// </summary>
    /// <param name="state">
    ///     The scheduling state of this MapAsync call, as the last call returned it.
    ///     Do not change it. Return the next state.
    /// </param>
    /// <param name="item">
    ///     The item that ended. It is the instance that this strategy got for that
    ///     value in <see cref="Admit" />. It is the same instance, thus
    ///     ReferenceEquals against an item in <paramref name="state" /> tells you if
    ///     that item is the current run.
    /// </param>
    /// <param name="completion">
    ///     How the operation ended: it returned, or it threw. A cancellation is not
    ///     one of these ends. See <see cref="OnCanceled" />.
    /// </param>
    /// <param name="tracked">
    ///     Each item that the pipeline tracks, Queued or Running, in the sequence of
    ///     their admissions. It holds no <paramref name="item" />: the pipeline
    ///     removes that item before this call. Thus, a strategy can select the first
    ///     Queued item with no test against it. It holds each other item that the
    ///     pipeline tracks at this moment, with the status that item has now, and an
    ///     earlier edit of this same transaction is in it. An item that this decision
    ///     starts is Queued in it, and not Running. This list does not change while
    ///     this method runs.
    /// </param>
    protected internal abstract AsyncStrategyResult<TInput, TState> OnCompleted(
        TState state,
        AsyncQueuedItem<TInput> item,
        AsyncCompletion completion,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);

    /// <summary>
    ///     Gives the tracked items to start because a cancellation ended one item or
    ///     more, and the state of the strategy after it. There is no publish decision
    ///     here: a canceled item sends nothing to
    ///     the results and nothing to the errors. A cancellation is always an expected
    ///     end with no message. Its source is external code, a strategy that replaces
    ///     its own previous run, or a Queued item that a cancellation removes before
    ///     its turn.
    ///     <para>
    ///         The engine calls this one time for the cancellations of one
    ///         transaction. One send of a cancellation stream can end each Queued item
    ///         and each Running item whose operation observes its token, all at one
    ///         instant. One call gives one decision over the queue that holds no item
    ///         of those ends. Thus, a strategy does not start an item that is about to
    ///         end.
    ///     </para>
    ///     <para>
    ///         A strategy that holds its current run in its state returns a state
    ///         with no such item here. Otherwise, the last value stays in memory
    ///         after the pipeline becomes empty.
    ///     </para>
    ///     <para>
    ///         The engine can call this method more than one time for the same items,
    ///         for the causes that <see cref="OnCompleted" /> gives.
    ///     </para>
    /// </summary>
    /// <param name="state">
    ///     The scheduling state of this MapAsync call, as the last call returned it.
    ///     Do not change it. Return the next state.
    /// </param>
    /// <param name="canceled">
    ///     Each item that a cancellation ended now, in the sequence of their
    ///     admissions. Each one is the instance that this strategy got in
    ///     <see cref="Admit" />.
    /// </param>
    /// <param name="tracked">
    ///     The queue of this pipeline, in the sequence of the admissions. It holds no
    ///     item of <paramref name="canceled" />: the pipeline removes each of those
    ///     before this call. The other rules of the <see cref="OnCompleted" /> list
    ///     hold here also.
    /// </param>
    /// <returns>
    ///     The state for the next call, and the tracked items to start now, or to
    ///     promote now. Give <see cref="AsyncToStart{TInput}.None" />
    ///     for no items.
    /// </returns>
    protected internal abstract AsyncStrategyStep<TInput, TState> OnCanceled(
        TState state,
        IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
        IReadOnlyList<AsyncTrackedItem<TInput>> tracked);
}

/// <summary>
///     The container of the strategies in the library: Parallel, Queue,
///     QueuePerGroup, SwitchLatest, ParallelWithLimit, DropWhileRunning, and
///     QueueLatest. Each one uses only the schedule, and not
///     the <c>TInput</c> or the <c>TResult</c> of the call. Thus, each one is
///     generic over a <c>TUnit</c> from the caller. QueuePerGroup is generic over
///     the input type also, because it calculates a group key from the input. No
///     strategy has one fixed type for a value that it does not use. Thus, one
///     shared implementation of the schedule serves each language wrapper, and
///     each wrapper gives the type that is natural for it as <c>TUnit</c>. The C#
///     wrapper gives <c>SodaFlow.Functional.Unit</c>, and the F# wrapper gives its
///     own <c>unit</c>. The alternatives are a public type in Core, which is not
///     possible because Core has no dependency on SodaFlow.Functional, or the same
///     logic in each wrapper.
///     This class is internal and not public. Each method here is generic, thus
///     the class does not be. An internal class lets each language wrapper build
///     its own public interface with its own types above it, and does not show
///     this generic surface. The wrappers are SodaFlow.Async and
///     SodaFlow.FSharp.Async, and the two are friend assemblies through IVT.
///     The name is different from
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}" />, and this class is
///     not a subclass of that class. F# does not always resolve a bare type name
///     across two generic arities of the same name, also with a full
///     qualification. The short hierarchy in the C# wrapper has the same name and
///     is correct, because a type in the consuming assembly has priority above a
///     type of the same name from a reference. The F# wrapper has no type of its
///     own for that priority. Thus, this class keeps a name that is not ambiguous,
///     and does not overload "AsyncConcurrencyStrategy" by arity. The nested
///     strategies below never have that ambiguity, because they always name
///     <see cref="AsyncConcurrencyStrategy{TInput,TState}" /> with its three type
///     arguments, and that gives the arity at each other use of the name.
/// </summary>
internal static partial class AsyncConcurrencyStrategyFactory
{
    /// <summary>
    ///     Each send starts its own operation immediately. The results come in the
    ///     sequence of their ends.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. It replaces the input type and the result type. The C# wrapper gives
    ///     <c>SodaFlow.Functional.Unit</c>, and the F# wrapper gives its own
    ///     <c>unit</c>. This strategy never reads a value of it.
    /// </typeparam>
    /// <param name="unitValue">
    ///     The one value of <typeparamref name="TUnit" />. It is the state of this
    ///     strategy for each call, and no code reads it.
    /// </param>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> Parallel<TUnit>(TUnit unitValue) =>
        new ParallelStrategy<TUnit>(unitValue);

    /// <summary>
    ///     One operation or no operation runs at a time. A subsequent send goes to the
    ///     queue, and the queue runs in sequence.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> Queue<TUnit>() => QueueStrategy<TUnit>.Instance;

    /// <summary>
    ///     Builds a strategy with one queue for each group.
    ///     <paramref name="getGroup" /> puts each input in a group. In one group, a
    ///     subsequent send goes behind the sends before it, as <see cref="Queue" />
    ///     does. Two different groups do not wait for each other.
    /// </summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. It replaces the result type only, because this strategy uses its input
    ///     to calculate a group key. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <typeparam name="TInput">The input type of <paramref name="getGroup" />.</typeparam>
    /// <typeparam name="TGroup">The type of the group key.</typeparam>
    /// <param name="getGroup">
    ///     Calculates the group key of an input value. It must give the same key
    ///     each time for the same input value. The strategy can call it more than
    ///     once for a value, or use the key from an earlier call.
    /// </param>
    /// <param name="groupComparer">
    ///     An optional equality comparer for the group keys. The default is
    ///     <see cref="EqualityComparer{TGroup}.Default" />.
    /// </param>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TInput> QueuePerGroup<TUnit, TInput, TGroup>(
        Func<TInput, TGroup> getGroup,
        IEqualityComparer<TGroup>? groupComparer = null)
        where TGroup : notnull =>
        new QueuePerGroupStrategy<TUnit, TInput, TGroup>(getGroup: getGroup, groupComparer: groupComparer);

    /// <summary>A new send cancels the operation that runs and replaces it.</summary>
    /// <typeparam name="TUnit">
    ///     The type of the calling wrapper for a value that this strategy does not
    ///     use. See <see cref="Parallel{TUnit}" />.
    /// </typeparam>
    /// <returns>A strategy instance with no state, for use by more than one call.</returns>
    internal static AsyncConcurrencyStrategyBase<TUnit> SwitchLatest<TUnit>() => SwitchLatestStrategy<TUnit>.Instance;

    private sealed class ParallelStrategy<TUnit>(in TUnit unitValue)
        : AsyncConcurrencyStrategy<TUnit, TUnit>
    {
        private readonly TUnit unitValue = unitValue;

        protected override TUnit CreateState() => this.unitValue;

        protected internal override AsyncStrategyStep<TUnit, TUnit> Admit(
            TUnit state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: [new AsyncToStart<TUnit>(incoming)]);

        protected internal override AsyncStrategyResult<TUnit, TUnit> OnCompleted(
            TUnit state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: AsyncToStart<TUnit>.None);

        // Each item starts at its admission, thus a cancellation frees nothing to start.
        protected internal override AsyncStrategyStep<TUnit, TUnit> OnCanceled(
            TUnit state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: AsyncToStart<TUnit>.None);
    }

    private sealed class QueueStrategy<TUnit>
        : AsyncConcurrencyStrategy<TUnit, object?>
    {
        internal static readonly QueueStrategy<TUnit> Instance = new();

        private QueueStrategy()
        {
        }

        // This strategy holds no state of its own. The queue that it reads is the queue of the
        // pipeline, which keeps each item that no code started in the sequence of the admissions.
        protected override object? CreateState() => null;

        protected internal override AsyncStrategyStep<TUnit, object?> Admit(
            object? state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(
                state: state,
                start: IsBusy(tracked)

                    // The item keeps the Queued status, and a cancellation can remove it during
                    // the wait. The pipeline holds it, thus this strategy does not.
                    ? AsyncToStart<TUnit>.None
                    : [new AsyncToStart<TUnit>(incoming)]);

        protected internal override AsyncStrategyResult<TUnit, object?> OnCompleted(
            object? state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, publish: true, next: StartOne(tracked));

        protected internal override AsyncStrategyStep<TUnit, object?> OnCanceled(
            object? state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked) =>
            new(state: state, start: StartOne(tracked));

        // One item starts, whatever the count of the ends. A cancellation can end the item that
        // runs and some items that wait, and one item runs at a time.
        //
        // `tracked` holds no item that ended, thus the test for the next item takes the first
        // Queued item. The sequence of `tracked` is the sequence of the admissions.
        private static IReadOnlyList<AsyncToStart<TUnit>> StartOne(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            AsyncTrackedItem<TUnit>? next = IsBusy(tracked) ? null : FirstQueued(tracked);

            return next is null
                ? AsyncToStart<TUnit>.None
                : [new AsyncToStart<TUnit>(next.Item)];
        }

        private static bool IsBusy(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // The queue of the pipeline counts its Running items. A list from a test has no count,
            // thus the loop below reads it.
            if (tracked is IAsyncTrackedQueue<TUnit> queue)
            {
                return queue.HasRunning;
            }

            // An indexed loop, and not Any: the Running item is the oldest item of the pipeline, thus
            // it is at the start of the list.
            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Running)
                {
                    return true;
                }
            }

            return false;
        }

        private static AsyncTrackedItem<TUnit>? FirstQueued(IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            if (tracked is IAsyncTrackedQueue<TUnit> queue)
            {
                return queue.FirstQueued;
            }

            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Queued)
                {
                    return tracked[i];
                }
            }

            return null;
        }
    }

    /// <summary>
    ///     One queue for each group, in the style of
    ///     <see cref="QueueStrategy{TUnit}" />. Each queue operates independently. A
    ///     group selector puts each input in a group.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class QueuePerGroupStrategy<TUnit, TInput, TGroup>(
        in Func<TInput, TGroup> getGroup,
        in IEqualityComparer<TGroup>? groupComparer)
        : AsyncConcurrencyStrategy<TInput, QueuePerGroupStrategy<TUnit, TInput, TGroup>.State>
        where TGroup : notnull
    {
        private readonly Func<TInput, TGroup> getGroup = getGroup;
        private readonly IEqualityComparer<TGroup>? groupComparer = groupComparer;

        protected override State CreateState() => new(this.groupComparer);

        // The pipeline keeps this index with its queue. Thus, a decision reads the Running count
        // and the first Queued item of one group, and does not walk the queue. A list from a test
        // has no index, and the walks below read it.
        internal override AsyncTrackedIndex<TInput> CreateIndex() =>
            new GroupIndex(owner: this, comparer: this.groupComparer ?? EqualityComparer<TGroup>.Default);

        protected internal override AsyncStrategyStep<TInput, State> Admit(
            State state,
            AsyncQueuedItem<TInput> incoming,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
        {
            GroupIndex? index = this.IndexOf(tracked);
            TGroup group = this.GroupOf(incoming);

            return new AsyncStrategyStep<TInput, State>(
                state: state,
                start: index?.IsBusy(group) ?? this.IsBusy(tracked: tracked, state: state, group: group)

                    // The item keeps the Queued status, and a cancellation can remove it during
                    // the wait. The pipeline holds it, thus this strategy does not.
                    ? AsyncToStart<TInput>.None
                    : [new AsyncToStart<TInput>(incoming)]);
        }

        protected internal override AsyncStrategyResult<TInput, State> OnCompleted(
            State state,
            AsyncQueuedItem<TInput> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
        {
            GroupIndex? index = this.IndexOf(tracked);
            TGroup group = this.GroupOf(item);

            if (index?.IsBusy(group) ?? this.IsBusy(tracked: tracked, state: state, group: group))
            {
                return new AsyncStrategyResult<TInput, State>(
                    state: state,
                    publish: true,
                    next: AsyncToStart<TInput>.None);
            }

            // `tracked` holds no item that ended, thus this takes the first Queued item of the
            // group. The sequence of `tracked` is the sequence of the admissions, and a different
            // group between two items of this group does not change that sequence.
            AsyncQueuedItem<TInput>? first =
                index != null
                    ? index.FirstQueued(group)
                    : this.FirstQueued(tracked: tracked, state: state, group: group)?.Item;

            return new AsyncStrategyResult<TInput, State>(
                state: state,
                publish: true,
                next: first is null
                    ? AsyncToStart<TInput>.None
                    : [new AsyncToStart<TInput>(first)]);
        }

        protected internal override AsyncStrategyStep<TInput, State> OnCanceled(
            State state,
            IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked)
        {
            // One item starts for each group of the canceled items that becomes free. With no
            // tracked item, no item can start.
            if (tracked.Count == 0)
            {
                return new AsyncStrategyStep<TInput, State>(state: state, start: AsyncToStart<TInput>.None);
            }

            if (this.IndexOf(tracked) is { } groupIndex)
            {
                return new AsyncStrategyStep<TInput, State>(
                    state: state,
                    start: this.StartTheFreeGroups(
                        canceled: canceled,
                        index: groupIndex,
                        comparer: state.GroupComparer));
            }

            // Each group of the canceled items, one time each, in the sequence of the canceled
            // items. The starts keep that sequence.
            GroupScans scans = new(capacity: canceled.Count, comparer: state.GroupComparer);

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < canceled.Count; i++)
            {
                scans.Add(this.GroupOf(canceled[i]));
            }

            // One walk of the queue finds, for each of these groups, a running item and the first
            // item that waits. Before, each canceled item walked the queue two times. Each running
            // item gives its group, because a running item makes its group busy. An item that
            // waits gives its group only while a group has no answer. A busy group is a final
            // answer, thus the walk stops when each group is busy.
            int open = scans.Count;
            int free = scans.Count;

            for (int i = 0; i < tracked.Count && free > 0; i++)
            {
                AsyncTrackedItem<TInput> item = tracked[i];
                bool running = item.Status == AsyncItemStatus.Running;

                if (!running && (open == 0 || item.Status != AsyncItemStatus.Queued))
                {
                    continue;
                }

                int index = scans.IndexOf(this.GroupOf(item.Item));

                if (index < 0)
                {
                    continue;
                }

                ref GroupScan scan = ref scans[index];
                bool answered = scan.Busy || scan.First is not null;

                if (running)
                {
                    if (!scan.Busy)
                    {
                        scan.Busy = true;
                        free--;
                    }
                }
                else if (scan.First is null)
                {
                    scan.First = item;
                }

                if (!answered)
                {
                    open--;
                }
            }

            List<AsyncToStart<TInput>>? next = null;

            for (int i = 0; i < scans.Count; i++)
            {
                if (scans[i] is { Busy: false, First: { } first })
                {
                    (next ??= []).Add(new AsyncToStart<TInput>(first.Item));
                }
            }

            return new AsyncStrategyStep<TInput, State>(state: state, start: next ?? AsyncToStart<TInput>.None);
        }

        // The index of the pipeline, where `tracked` is the queue of a pipeline of this strategy.
        private GroupIndex? IndexOf(IEnumerable<AsyncTrackedItem<TInput>> tracked) =>
            tracked is IAsyncTrackedQueue<TInput> { Index: GroupIndex index }
            && ReferenceEquals(objA: index.Owner, objB: this)
                ? index
                : null;

        // The group of an item. An item that a long queue admitted has its group as its key, thus
        // this does not call getGroup again. Other items have no key.
        private TGroup GroupOf(AsyncQueuedItem<TInput> item) =>
            item.IndexKey is TGroup key ? key : this.getGroup(item.Value);

        // Each group of the canceled items, one time each, in the sequence of the canceled items.
        // A group with no Running item starts its first Queued item. The starts keep that sequence.
        private IReadOnlyList<AsyncToStart<TInput>> StartTheFreeGroups(
            IReadOnlyList<AsyncQueuedItem<TInput>> canceled,
            GroupIndex index,
            IEqualityComparer<TGroup> comparer)
        {
            GroupScans seen = new(capacity: canceled.Count, comparer: comparer);
            List<AsyncToStart<TInput>>? next = null;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < canceled.Count; i++)
            {
                TGroup group = this.GroupOf(canceled[i]);

                if (seen.IndexOf(group) >= 0)
                {
                    continue;
                }

                seen.Add(group);

                if (!index.IsBusy(group) && index.FirstQueued(group) is { } first)
                {
                    (next ??= []).Add(new AsyncToStart<TInput>(first));
                }
            }

            return next ?? AsyncToStart<TInput>.None;
        }

        private bool IsBusy(IReadOnlyList<AsyncTrackedItem<TInput>> tracked, State state, TGroup group)
        {
            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Running
                    && state.GroupComparer.Equals(x: this.GroupOf(tracked[i].Item), y: group))
                {
                    return true;
                }
            }

            return false;
        }

        private AsyncTrackedItem<TInput>? FirstQueued(
            IReadOnlyList<AsyncTrackedItem<TInput>> tracked,
            State state,
            TGroup group)
        {
            // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Status == AsyncItemStatus.Queued
                    && state.GroupComparer.Equals(x: this.GroupOf(tracked[i].Item), y: group))
                {
                    return tracked[i];
                }
            }

            return null;
        }

        // What the walk of the queue in OnCanceled found for one group: a running item, and the
        // first item that waits.
        private struct GroupScan(in TGroup group)
        {
            public readonly TGroup Group = group;
            public bool Busy;
            public AsyncTrackedItem<TInput>? First;
        }

        // The groups of the canceled items of one OnCanceled call, one time each, in the sequence
        // of their addition. A linear search of a large set of groups costs the square of the
        // number of groups. Thus, above a small number, a dictionary with the comparer of the
        // groups finds them.
        private sealed class GroupScans(in int capacity, in IEqualityComparer<TGroup> comparer)
        {
            private const int LinearSearchLimit = 8;

            private readonly IEqualityComparer<TGroup> comparer = comparer;
            private readonly GroupScan[] scans = new GroupScan[capacity];
            private Dictionary<TGroup, int>? indexes;

            public int Count { get; private set; }

            public ref GroupScan this[int index] => ref this.scans[index];

            public void Add(TGroup group)
            {
                if (this.IndexOf(group) >= 0)
                {
                    return;
                }

                if (this.indexes is null && this.Count == LinearSearchLimit)
                {
                    this.indexes = new Dictionary<TGroup, int>(capacity: this.scans.Length, comparer: this.comparer);

                    for (int i = 0; i < this.Count; i++)
                    {
                        this.indexes.Add(key: this.scans[i].Group, value: i);
                    }
                }

                this.indexes?.Add(key: group, value: this.Count);
                this.scans[this.Count] = new GroupScan(group);
                this.Count++;
            }

            public int IndexOf(TGroup group)
            {
                if (this.indexes is not null)
                {
                    // ReSharper disable once CanSimplifyDictionaryTryGetValueWithGetValueOrDefault - GetValueOrDefault
                    // does not exist on net472 and netstandard2.0, and this compiles for them as well.
                    return this.indexes.TryGetValue(key: group, value: out int index) ? index : -1;
                }

                for (int i = 0; i < this.Count; i++)
                {
                    if (this.comparer.Equals(x: this.scans[i].Group, y: group))
                    {
                        return i;
                    }
                }

                return -1;
            }
        }

        // The Running count and the Queued items of each group of the queue of a pipeline. The
        // groups are in a tree with the hash code of the group as the key. Groups with the same
        // hash code share one array. A group with no item leaves the tree, thus the tree holds only
        // the groups that the queue holds.
        private sealed class GroupIndex : AsyncTrackedIndex<TInput>
        {
            private readonly IEqualityComparer<TGroup> comparer;
            private readonly SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>> groups;

            public GroupIndex(QueuePerGroupStrategy<TUnit, TInput, TGroup> owner, IEqualityComparer<TGroup> comparer)
                : this(owner: owner, comparer: comparer, groups: default)
            {
            }

            private GroupIndex(
                QueuePerGroupStrategy<TUnit, TInput, TGroup> owner,
                IEqualityComparer<TGroup> comparer,
                SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>> groups)
            {
                this.Owner = owner;
                this.comparer = comparer;
                this.groups = groups;
            }

            // The strategy that made this index. Its getGroup and its comparer made the keys.
            public QueuePerGroupStrategy<TUnit, TInput, TGroup> Owner { get; }

            public bool IsBusy(TGroup group) => this.Find(group) is { Running: > 0 };

            public AsyncQueuedItem<TInput>? FirstQueued(TGroup group) =>
                this.Find(group)?.Queued.FindFirst()?.Value;

            internal override object KeyOf(TInput value) => this.Owner.getGroup(value);

            internal override AsyncTrackedIndex<TInput> Add(AsyncQueuedItem<TInput> item)
            {
                TGroup group = this.Owner.GroupOf(item);
                GroupRecord? record = this.Find(group);

                return this.With(
                    group: group,
                    running: record?.Running ?? 0,
                    queued: (record?.Queued ?? default).Add(key: item.Sequence, value: item));
            }

            internal override AsyncTrackedIndex<TInput> Promote(AsyncQueuedItem<TInput> item)
            {
                TGroup group = this.Owner.GroupOf(item);

                return this.Find(group) is { } record
                    ? this.With(group: group, running: record.Running + 1, queued: record.Queued.Remove(item.Sequence))
                    : this;
            }

            internal override AsyncTrackedIndex<TInput> Remove(AsyncQueuedItem<TInput> item, AsyncItemStatus status)
            {
                TGroup group = this.Owner.GroupOf(item);

                if (this.Find(group) is not { } record)
                {
                    return this;
                }

                return status == AsyncItemStatus.Running
                    ? this.With(group: group, running: record.Running - 1, queued: record.Queued)
                    : this.With(group: group, running: record.Running, queued: record.Queued.Remove(item.Sequence));
            }

            // Makes each tree from a sorted run. Thus, the cost is linear in the count of the items, and
            // a sort of the groups adds to it. A sequence of calls of Add copies one path for each item.
            internal override AsyncTrackedIndex<TInput> Rebuild(IReadOnlyCollection<AsyncTrackedItem<TInput>> items)
            {
                // The first walk counts the items of each group. The second walk puts the Queued
                // items of each group in an array of the correct length.
                Dictionary<TGroup, GroupBuild> found = new(comparer: this.comparer);
                List<GroupBuild> builds = [];

                foreach (AsyncTrackedItem<TInput> tracked in items)
                {
                    TGroup group = this.Owner.GroupOf(tracked.Item);

                    if (!found.TryGetValue(key: group, value: out GroupBuild? build))
                    {
                        build = new GroupBuild(group);
                        found.Add(key: group, value: build);
                        builds.Add(build);
                    }

                    if (tracked.Status == AsyncItemStatus.Running)
                    {
                        build.Running++;
                    }
                    else
                    {
                        build.QueuedCount++;
                    }
                }

                foreach (GroupBuild build in builds)
                {
                    build.Queued = new AsyncQueuedItem<TInput>[build.QueuedCount];
                }

                foreach (AsyncTrackedItem<TInput> tracked in items)
                {
                    if (tracked.Status != AsyncItemStatus.Running)
                    {
                        GroupBuild build = found[this.Owner.GroupOf(tracked.Item)];
                        build.Queued[build.Filled++] = tracked.Item;
                    }
                }

                // The high half of a sort key is the hash code, and the low half is the position of
                // the group. Thus, the groups of one hash code keep the sequence of their first items.
                long[] sortKeys = new long[builds.Count];
                GroupRecord[] records = new GroupRecord[builds.Count];

                for (int i = 0; i < builds.Count; i++)
                {
                    GroupBuild build = builds[i];

                    records[i] = new GroupRecord(
                        group: build.Group,
                        running: build.Running,
                        queued: SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>>
                            .FromSorted(values: build.Queued, keyOf: static item => item.Sequence));

                    sortKeys[i] = ((long)this.comparer.GetHashCode(build.Group) << 32) | (uint)i;
                }

                Array.Sort(keys: sortKeys, items: records);

                // A bucket holds the groups of one hash code. Thus, the count of buckets is not
                // more than the count of groups, and usually is the same.
                GroupRecord[][] bucketArray = new GroupRecord[records.Length][];
                int buckets = 0;

                for (int start = 0; start < sortKeys.Length;)
                {
                    int end = start + 1;

                    while (end < sortKeys.Length && sortKeys[end] >> 32 == sortKeys[start] >> 32)
                    {
                        end++;
                    }

                    GroupRecord[] bucket = new GroupRecord[end - start];

                    Array.Copy(
                        sourceArray: records,
                        sourceIndex: start,
                        destinationArray: bucket,
                        destinationIndex: 0,
                        length: end - start);

                    bucketArray[buckets++] = bucket;
                    start = end;
                }

                Array.Resize(array: ref bucketArray, newSize: buckets);

                return new GroupIndex(
                    owner: this.Owner,
                    comparer: this.comparer,
                    groups: SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>>.FromSorted(
                        values: bucketArray,
                        keyOf: bucket => this.comparer.GetHashCode(bucket[0].Group)));
            }

            // Each group, with its Running count and the sequence numbers of its Queued items. The
            // groups are in the sequence of their hash codes, and in the sequence of their text for
            // one hash code. The sequence in a bucket comes from the edits of the index, thus a test
            // that compares two indexes uses this text.
            public override string ToString()
            {
                List<string> texts = [];

                foreach (GroupRecord[] bucket in this.groups)
                {
                    List<string> inBucket = [];

                    foreach (GroupRecord record in bucket)
                    {
                        StringBuilder text =
                            new StringBuilder()
                                .Append(Convert.ToString(value: record.Group, provider: CultureInfo.InvariantCulture))
                                .Append(" (")
                                .Append(record.Running.ToString(CultureInfo.InvariantCulture))
                                .Append(" Running, Queued:");

                        foreach (AsyncQueuedItem<TInput> item in record.Queued)
                        {
                            text.Append(' ').Append(item.Sequence.ToString(CultureInfo.InvariantCulture));
                        }

                        inBucket.Add(text.Append(')').ToString());
                    }

                    inBucket.Sort(StringComparer.Ordinal);
                    texts.AddRange(inBucket);
                }

                return string.Join(separator: ", ", values: texts);
            }

            private GroupRecord? Find(TGroup group)
            {
                if (this.groups.Find(this.comparer.GetHashCode(group)) is not { Value: var bucket })
                {
                    return null;
                }

                // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
                foreach (GroupRecord record in bucket)
                {
                    if (this.comparer.Equals(x: record.Group, y: group))
                    {
                        return record;
                    }
                }

                return null;
            }

            // Gives the index with this record for `group`. A record with no item leaves the index.
            private GroupIndex With(
                TGroup group,
                int running,
                SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>> queued)
            {
                long hash = this.comparer.GetHashCode(group);
                bool empty = running == 0 && queued.Count == 0;
                // The index removes a bucket with no record, thus an empty bucket is one that the
                // index does not hold.
                GroupRecord[] bucket = this.groups.Find(hash)?.Value ?? [];
                int position = -1;

                for (int i = 0; i < bucket.Length; i++)
                {
                    if (this.comparer.Equals(x: bucket[i].Group, y: group))
                    {
                        position = i;

                        break;
                    }
                }

                GroupRecord record = new(group: group, running: running, queued: queued);
                GroupRecord[] next;

                if (position < 0)
                {
                    if (empty)
                    {
                        return this;
                    }

                    next = [.. bucket, record];
                }
                else if (empty)
                {
                    next = [.. bucket.Take(position), .. bucket.Skip(position + 1)];
                }
                else
                {
                    next = [.. bucket];
                    next[position] = record;
                }

                SequenceTree<GroupRecord[], NoSequenceMark<GroupRecord[]>> groupsAfter =
                    next.Length == 0
                        ? this.groups.Remove(hash)
                        : bucket.Length > 0
                            ? this.groups.SetValue(key: hash, value: next)
                            : this.groups.Add(key: hash, value: next);

                return new GroupIndex(owner: this.Owner, comparer: this.comparer, groups: groupsAfter);
            }
        }

        // One group of the index: the count of its Running items, and its Queued items in the
        // sequence of the admissions.
        private sealed class GroupRecord(
            in TGroup group,
            in int running,
            in SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>> queued)
        {
            public TGroup Group { get; } = group;

            public int Running { get; } = running;

            public SequenceTree<AsyncQueuedItem<TInput>, NoSequenceMark<AsyncQueuedItem<TInput>>> Queued { get; } =
                queued;
        }

        // One group while GroupIndex.Rebuild makes the index: the counts of its items, and its
        // Queued items in the sequence of the admissions.
        private sealed class GroupBuild(in TGroup group)
        {
            public TGroup Group { get; } = group;

            public int Running { get; set; }

            public int QueuedCount { get; set; }

            public AsyncQueuedItem<TInput>[] Queued { get; set; } = [];

            public int Filled { get; set; }
        }

        /// <summary>
        ///     The comparer for the group keys. This strategy holds no queue: the queue of
        ///     the pipeline holds each item, and a group is a test on that queue. Thus,
        ///     each call returns the state that it got.
        /// </summary>
        public sealed class State(in IEqualityComparer<TGroup>? groupComparer)
        {
            internal readonly IEqualityComparer<TGroup> GroupComparer =
                groupComparer ?? EqualityComparer<TGroup>.Default;
        }
    }

    // The state is the run in flight, where there is one. Each new send replaces it. The state is a
    // value, and each method returns the next one, thus the pipeline puts it back where a
    // transaction fails. Before, the state was an object that this strategy changed, and the
    // strategy registered with the transaction to put its own change back.
    private sealed class SwitchLatestStrategy<TUnit>
        : AsyncConcurrencyStrategy<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>
    {
        internal static readonly SwitchLatestStrategy<TUnit> Instance = new();

        private static readonly MaybeInternal<AsyncQueuedItem<TUnit>> NoRun =
            MaybeInternal<AsyncQueuedItem<TUnit>>.None;

        private SwitchLatestStrategy()
        {
        }

        protected override MaybeInternal<AsyncQueuedItem<TUnit>> CreateState() => NoRun;

        protected internal override AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>> Admit(
            MaybeInternal<AsyncQueuedItem<TUnit>> state,
            AsyncQueuedItem<TUnit> incoming,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // This cancels the item that the new item replaces, through the cancellation of that
            // item. This code makes no second CancellationTokenSource, and holds and disposes
            // none. The call is safe when that item ended before now. The cancel waits for the
            // commit. See AsyncQueuedItem.Cancel.
            if (state.TryGetValue(out AsyncQueuedItem<TUnit> replaced))
            {
                replaced.Cancel();
            }

            return new AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>(
                state: MaybeInternal.Some(incoming),
                start: [new AsyncToStart<TUnit>(incoming)]);
        }

        protected internal override AsyncStrategyResult<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>> OnCompleted(
            MaybeInternal<AsyncQueuedItem<TUnit>> state,
            AsyncQueuedItem<TUnit> item,
            AsyncCompletion completion,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // Publish only the run that no newer run replaced. An older run that a new send
            // replaced ends here also, and no code wants its result.
            bool active = IsTheRun(state: state, item: item);

            // Nothing starts at an end. The Admit above promotes each item that it admits, thus
            // no item waits with the Queued status, and the queue holds nothing to start. The test
            // SwitchLatest_LeavesNoItemQueued reads each value of the cell and holds that rule.
            return new AsyncStrategyResult<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>(
                state: active ? NoRun : state,
                publish: active,
                next: AsyncToStart<TUnit>.None);
        }

        protected internal override AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>> OnCanceled(
            MaybeInternal<AsyncQueuedItem<TUnit>> state,
            IReadOnlyList<AsyncQueuedItem<TUnit>> canceled,
            IReadOnlyList<AsyncTrackedItem<TUnit>> tracked)
        {
            // The state after the end of the current run holds no item. Thus, the last
            // QueuedItem, and its value, do not stay in memory after the pipeline becomes empty.
            // A cancellation of more than one item can hold the current run and the runs that it
            // replaced.
            MaybeInternal<AsyncQueuedItem<TUnit>> next = state;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < canceled.Count; i++)
            {
                if (IsTheRun(state: state, item: canceled[i]))
                {
                    next = NoRun;
                }
            }

            // A cancellation starts nothing, for the cause that OnCompleted above gives: this
            // strategy keeps no queue, because Admit promotes each item.
            return new AsyncStrategyStep<TUnit, MaybeInternal<AsyncQueuedItem<TUnit>>>(
                state: next,
                start: AsyncToStart<TUnit>.None);
        }

        // An equal Id, and not an equal reference. See the remarks of AsyncQueuedItem.
        private static bool IsTheRun(MaybeInternal<AsyncQueuedItem<TUnit>> state, AsyncQueuedItem<TUnit> item) =>
            state.TryGetValue(out AsyncQueuedItem<TUnit> run) && run.Id == item.Id;
    }
}

/// <summary>
///     Runs the steps of the MapAsync pipelines on one thread in a loop, and not
///     as calls in calls. A step is the start of an operation or the flush of an
///     end.
///     <para>
///         An operation that completes synchronously ends in its start. The flush
///         of that end starts the next item of a Queue strategy, and that start
///         ends the next item again. Before, each item of a long queue added
///         approximately ten frames to the stack. A queue of 1,000 items then
///         stopped the process with a stack overflow. Now, the first step on a
///         thread runs each step that comes from it, one at a time.
///     </para>
///     <para>
///         The sequence does not change. The steps that one step adds run after
///         that step and before each step that waited before it. That is the
///         sequence that calls in calls make. Thus, each operation starts on the
///         same thread, and in the same sequence, as before.
///     </para>
///     <para>
///         The fields are thread-static, in a class that is not generic. Pipelines
///         of different types can send values to each other on one thread, and a
///         generic class has a different field for each type argument. This is not
///         state that a caller must get from an argument. No caller gives it or
///         reads it, it is only for the thread that runs the steps, and it is empty
///         after the last step.
///     </para>
/// </summary>
internal static class AsyncMapTrampoline
{
    // True while this thread runs a step from Run, and false while it runs the code of a user. See
    // RunUserCode.
    [ThreadStatic] private static bool running;

    // The steps that wait on this thread, with the newest step at the end. It is null until Run
    // adds a step, and Run clears it before it returns.
    [ThreadStatic] private static List<Waiting>? waiting;

    /// <summary>
    ///     Runs the step now, or after the step that this thread runs now.
    /// </summary>
    /// <remarks>
    ///     A throw from a step that runs now goes to the caller, after each step
    ///     that waited for it. A throw from a step that waited goes to
    ///     <paramref name="report" />, because its caller returned before it ran.
    /// </remarks>
    /// <param name="step">The step to run with no transaction open.</param>
    /// <param name="state">The state of the step.</param>
    /// <param name="report">Gets a throw from the step when the step waited.</param>
    /// <param name="keepsTheContext">
    ///     True for a step that must run in the execution context of this call also
    ///     when it waits. A step that waits runs below a different step, and has the
    ///     context of that step without this. A step that runs now is in the context
    ///     of the call already, thus this costs nothing there.
    /// </param>
    internal static void Run<TState>(
        Action<TState> step,
        TState state,
        Action<TState, Exception> report,
        bool keepsTheContext)
    {
        if (running)
        {
            (waiting ??= []).Add(
                keepsTheContext
                    ? new WaitingInItsContext<TState>(step: step, state: state, report: report)
                    : new Waiting<TState>(step: step, state: state, report: report));

            return;
        }

        running = true;

        ExceptionDispatchInfo? failure = null;
        List<Exception>? reportFailures = null;

        try
        {
            try
            {
                step(state);
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }

            Drain(ref reportFailures);
        }
        finally
        {
            // This also runs when Drain cannot continue. Then, the next step on this thread runs
            // now, and it does not wait for a step that never runs.
            running = false;
            waiting = null;
        }

        if (reportFailures is null)
        {
            failure?.Throw();

            return;
        }

        if (failure != null)
        {
            reportFailures.Insert(index: 0, item: failure.SourceException);
        }

        ExceptionDispatchInfo
            .Capture(reportFailures.Count == 1 ? reportFailures[0] : new AggregateException(reportFailures))
            .Throw();
    }

    /// <summary>
    ///     Gives an exception with no caller to <paramref name="handleException" />.
    /// </summary>
    /// <remarks>
    ///     A throw from <paramref name="handleException" /> is a defect of the
    ///     caller. It goes to the thread pool, where it ends the process, as a throw
    ///     from the handler of a timer system does. It must not come back into the
    ///     pipeline, where a Task holds it and no code observes it. The handler is
    ///     the code of a user. See <see cref="RunUserCode{TState,TResult}" />.
    /// </remarks>
    internal static void Report(Action<Exception> handleException, Exception error)
    {
        try
        {
            RunUserCode(
                code: static state =>
                {
                    state.Handle(state.Error);

                    return UnitInternal.Value;
                },
                state: (Handle: handleException, Error: error));
        }
        catch (Exception handlerFailure)
        {
            ExceptionDispatchInfo failure = ExceptionDispatchInfo.Capture(handlerFailure);

            ThreadPool.QueueUserWorkItem(callBack: static state => (state as ExceptionDispatchInfo)?.Throw(), state: failure);
        }
    }

    /// <summary>
    ///     Runs the code of a user, such as an operation, as if no step runs on this
    ///     thread.
    /// </summary>
    /// <remarks>
    ///     The code can start a step of a pipeline and then wait for it. For example,
    ///     an operation can call Execute and read the result of its Task. That step
    ///     must not wait for the step below the code on the stack, because that step
    ///     cannot continue before the code returns. Thus, a call of Run in the code
    ///     runs its step immediately, as before.
    /// </remarks>
    internal static TResult RunUserCode<TState, TResult>(Func<TState, TResult> code, TState state)
    {
        bool wasRunning = running;
        List<Waiting>? wasWaiting = waiting;

        running = false;
        waiting = null;

        try
        {
            return code(state);
        }
        finally
        {
            running = wasRunning;
            waiting = wasWaiting;
        }
    }

    // Runs the steps that wait. The newest step is at the end of the list. After each step, this
    // code puts the part of the list that the step added in the opposite sequence. Thus, the first
    // step that it added is at the end, and that step runs next.
    private static void Drain(ref List<Exception>? reportFailures)
    {
        List<Waiting>? list = waiting;

        if (list is null)
        {
            return;
        }

        list.Reverse();

        while (list.Count > 0)
        {
            int last = list.Count - 1;
            Waiting next = list[last];

            list.RemoveAt(last);

            // Each step gives its throw to its report. A throw from a report is a defect. It must
            // not stop the steps after it, because each of them is the end of a different item.
            try
            {
                next.Run();
            }
            catch (Exception e)
            {
                (reportFailures ??= []).Add(e);
            }

            list.Reverse(index: last, count: list.Count - last);
        }
    }

    private abstract class Waiting
    {
        public abstract void Run();
    }

    private sealed class Waiting<TState>(
        in Action<TState> step,
        in TState state,
        in Action<TState, Exception> report) : Waiting
    {
        private readonly Action<TState, Exception> report = report;
        private readonly TState state = state;
        private readonly Action<TState> step = step;

        public override void Run()
        {
            try
            {
                this.step(this.state);
            }
            catch (Exception e)
            {
                this.report(arg1: this.state, arg2: e);
            }
        }
    }

    private sealed class WaitingInItsContext<TState>(
        in Action<TState> step,
        in TState state,
        in Action<TState, Exception> report) : Waiting
    {
        private readonly ExecutionContext? context = ExecutionContext.Capture();
        private readonly Action<TState, Exception> report = report;
        private readonly TState state = state;
        private readonly Action<TState> step = step;

        public override void Run()
        {
            try
            {
                AsyncMapContext.Run(context: this.context, code: this.step, state: this.state);
            }
            catch (Exception e)
            {
                this.report(arg1: this.state, arg2: e);
            }
        }
    }
}

/// <summary>
///     Runs one MapAsync pipeline. It starts the operations, catches the
///     exceptions, sends the results and the errors, tracks the Queued items and
///     the Running items, connects the external cancellation, and controls the
///     transaction limits. The external cancellation includes a cancellation
///     before a start. A <see cref="AsyncConcurrencyStrategy{TInput,TState}" />
///     does none of this. A strategy answers Admit and OnCompleted with data only,
///     and this class does the operations in that answer. This code makes one
///     instance for each MapAsync call (see
///     <see
///         cref="AsyncStreamUtility.MapAsyncImpl{TInput,TResult,TStrategyInput}(Stream{TInput},StreamSink{TResult},StreamSink{Exception},Action{Exception},MapAsyncDeliveryExceptionFactory,MapAsyncEndNotRecordedExceptionFactory,MapAsyncOperation{TInput,TResult},AsyncConcurrencyStrategyBase{TStrategyInput},Func{TInput,TStrategyInput},Stream{UnitInternal},Stream{IReadOnlyCollection{TInput}},bool,IEqualityComparer{TInput})" />
///     ), and that instance holds the one state of the call. This code makes that
///     state at the start and never shares it between two calls. Thus, more than
///     one call can use the same strategy instance safely, at the same time. This
///     class and <see cref="AsyncConcurrencyStrategy{TInput,TState}" /> use the
///     same internal types of this namespace, such as
///     <see cref="IStateManager{TInput}" />. This class is not a subtype of the
///     strategy, and the two have no other relation.
///     In this class, each value that the strategy reads has the type
///     <typeparamref name="TStrategyInput" /> and not
///     <typeparamref name="TInput" />. Those values are the tracked items and
///     ToStart. Only a <typeparamref name="TInput" /> value comes in, from
///     <c>source</c>, and only a <typeparamref name="TResult" /> value goes out,
///     to <c>results</c>. The conversion at the input edge is the work of this
///     class and not of the strategy: <see cref="inputConverter" />. That
///     converter usually has no inverse, thus this code never calculates the
///     initial <typeparamref name="TInput" /> value again from the converted
///     value. It keeps the two values together. See <see cref="Entry" /> and the
///     <c>value</c> parameter that goes through <see cref="PromoteAndLaunch" />
///     into <see cref="StartOperation" />.
///     The strategy reads no result at all. It reads
///     <see cref="AsyncCompletion" />, which says how the operation
///     ended, and <see cref="Flush" /> asks it before this class makes the result.
///     See <see cref="Publish" />.
/// </summary>
/// <remarks>
///     The two forms of MapAsync are the two subclasses.
///     <see cref="AsyncMapSinkExecutionManager{TInput,TResult,TStrategyInput}" />
///     sends to the sinks of the caller, and
///     <see cref="AsyncPipelineExecutionManager{TInput,TResult,TStrategyInput}" />
///     gives streams. A form decides what an error carries, which cancellation
///     streams it listens to, and what a disposal does with those listeners.
///     The two forms share each other rule.
/// </remarks>
// The forms are subclasses and not functions that the constructor gets. A field for each function
// makes each pipeline larger, and a pipeline calls the abstract methods only at an error, at the
// attach, and at a disposal.
// ReSharper disable once InheritdocConsiderUsage
internal abstract class AsyncMapExecutionManager<TInput, TResult, TStrategyInput>
{
    // The number of items up to which ReadTheStartList searches its array for an item that the list
    // names two times, and makes no set.
    private const int LinearSearchLimit = 8;

    // The number of failures of one kept end that go to handleException. These are the failure of
    // its two transactions and the first two failures of its retries. See Keep. Each retry after
    // these fails with no report. Thus, an end that fails at each retry does not fill the handler.
    private const int ReportsForAFailedEnd = 3;

    // The value of disposeState after the body of the disposal ran. See disposeState.
    private const int DisposeStateBodyRan = 2;

    private readonly Stream<UnitInternal>? cancelAllStream;

    // The disposal sends a stream that never fires into this sink. The admissions read the source
    // through a switch on the cell of this sink. Thus, after the disposal, the core removes the link
    // from the source to this pipeline, and a send of the source does no work here. See Attach and
    // SendTheDisposal.
    private readonly StreamSink<Stream<TInput>>
        sourceSwitchStreamSink = StreamInternal.CreateSinkImpl<Stream<TInput>>();

    // Gets each exception that has no caller and that the errors cannot receive. Report is the one
    // caller. See the handleException parameter of MapAsyncImpl.
    private readonly Action<Exception> handleException;

    // Makes the report of Recover. See the createDeliveryException parameter of MapAsyncImpl.
    private readonly MapAsyncDeliveryExceptionFactory createDeliveryException;

    // Makes the exception of the Task of each kept end. See Keep, and the
    // createEndNotRecordedException parameter of MapAsyncImpl.
    private readonly MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException;

    // Each value that Execute puts into this pipeline, with the ExecuteCompletion that the
    // Task of that call answers. This sink is private to this manager, thus Execute is the one
    // sender. SendAdmission always sends in a transaction of its own: it opens one where none is
    // open, and it defers where one is. This sink and `source` thus never fire in one transaction.
    // One OrElse of the two is sufficient, and the pipeline keeps the value of each side.
    private readonly StreamSink<Admission> executeRequestsStreamSink = StreamInternal.CreateSinkImpl<Admission>();

    // The ends whose two transactions failed. The pipeline tries each one again after its next
    // transaction. See Keep. A thread with no transaction adds to this list and takes from it, thus
    // a lock guards it.
    private readonly List<FailedEnd> failedEnds = [];

    private readonly Func<TInput, TStrategyInput> inputConverter;

    // This carries the queue of tracked items after the edits that Flush makes. One sequence of
    // edits makes the value a strategy reads. It makes the value of the cell also. Thus, the two
    // cannot disagree.
    //
    // Flush sends one value for each transaction, because one transaction holds one call of Flush.
    // See the OrElse in Attach. The coalesce keeps the last value, which is correct for each count
    // of sends. Each edit applies to the queue that the edit before it made.
    //
    // Flush is not in a SodaFlow callback. A continuation on a background thread opens its own
    // transaction, and the deferred path opens one for each action. Thus Send is legal.
    private readonly StreamSink<TrackedQueue> queueUpdatesStreamSink =
        StreamInternal.CreateSinkImpl<TrackedQueue>(static (_, last) => last);

    // Report, as one delegate for the life of this manager. Each item holds it for a cancel that
    // waits for a commit. See AsyncQueuedItem.Cancel. FireAndForget gives it to its continuation.
    private readonly Action<Exception> reportCancelFailure;

    private readonly StreamSink<TResult> resultsStreamSink;

    // This code makes this at the start, as the class remarks give, and never replaces it. No
    // lock protects it, and no lock is necessary. Only code in a SodaFlow transaction uses it:
    // the Map in Attach, and the Apply in Flush. SodaFlow puts each transaction
    // in the process in sequence behind one global lock, thus one transaction or no transaction
    // runs at a time, on each thread. This code uses that guarantee of one transaction
    // at a time. A SodaFlow implementation with no such guarantee makes a lock necessary for this
    // state.
    private readonly IStateManager<TStrategyInput> stateManager;

    // These fields hold the strong reference that each Listen subscription needs to stay
    // attached. Listen keeps only a weak reference on the side of the source stream, and Attach
    // gives the cause. While code can get to this execution manager, these fields keep the
    // subscriptions. When no code references the manager, these fields go with it and the
    // subscriptions stop. A disposal of the manager also disposes them, to disconnect them
    // deterministically, and does not wait for the GC. See RemoveListeners. A subclass holds the
    // listeners of its own streams in the same manner.
    private IListener? cancelAllListener;

    // The queue after the edits of Flush, with the transaction those edits belong to. A
    // Sample of the cell in a transaction gives the value from the start of that transaction. The
    // cell takes a new value at the end of one. Thus, an Admit that runs after Flush, in the same
    // transaction, cannot read the cell. It reads this field.
    //
    // Flush is the one writer and CurrentQueue is the one reader. Flush keeps its own two edits as
    // local values, thus OnCompleted needs no field. EndItem gives Flush a transaction of its own.
    // Thus, one transaction holds one call of Flush, and that call is the first work in it. A
    // firing of `source` cannot come before it. Thus, the queue after Flush is the only value that
    // a read after it, in the same transaction, can want.
    //
    // Owner is the transaction that the value belongs to. A transaction that ends, and a
    // transaction that throws, keep a value against an owner that no code uses again. The next
    // transaction finds a different owner and reads the cell. Thus, no action must run to clear
    // this field. That is necessary, because Transaction discards its queue of last actions when
    // it throws.
    //
    // EndItem gives Flush a transaction of its own in each condition. Where no transaction is
    // open, EndItem calls Flush, and the Apply in Flush opens one. Where one is open, EndItem
    // defers Flush until that transaction releases the lock, and the Apply in Flush then opens a
    // new one. Thus, Owner is always the transaction of Flush. The read that must find this field is an Admit in that same
    // transaction. The publish of Flush sends a result, and the graph can send that result back to
    // `source`. An Admit in a different transaction finds a different owner, and the cell holds the
    // value by then.
    private (TrackedQueue Queue, TransactionInternal Owner)? completedQueueAndOwner;

    // The sequence number of the last admission. Only an admission reads it and writes it, in its
    // transaction. Thus, it uses the guarantee of one transaction at a time, as stateManager does.
    // A transaction that fails keeps its increment, and no item gets the number that it gave.
    // The keys of the queue must increase. It is not necessary that they increase by one. A wrap
    // gives a key that is smaller than each key before it, thus the increment checks for an overflow. See
    // AsyncQueuedItem.Sequence.
    private long lastSequence;

    private IListener? disposeCancelListener;

    // The cell that holds the queue, from the attach. The listeners of the cancellations read it
    // here, thus their handlers capture only this manager.
    private Cell<TrackedQueue>? trackedCell;

    // 0 is active, 1 is a disposal in progress, and 2 is a disposal whose body ran. This makes a
    // second call of Dispose safe. The IsDisposed property is different, because each thread can
    // call Dispose with no transaction open. Thus, this field needs its own thread-safe test with
    // Interlocked, and does not use the sequence that SodaFlow gives. A disposal that does not
    // start sets it back to 0. See AllowAnotherDisposal. Keep and TryFailedEndsAgain test for 2,
    // because a kept end must stay while the disposal can still fail before its body.
    private int disposeState;

    // The canceled ends that this transaction made, and the transaction they belong to. A
    // cancellation can end more than one item at one instant, and no canceled end sends anything.
    // Thus, one Flush reads them all, and the strategy makes one decision over them. An end that
    // can send does not come here: see EndItem. The Flush clears this field when it takes the
    // list, and the next transaction makes a list of its own.
    private PendingCancellations? pendingCancellations;

    // The transactions of ends of this pipeline that wait in the line of AsyncMapPool. A thread adds
    // one before it puts a transaction in the line. The transaction removes itself when it has the
    // transaction lock. See CanWaitForTheLock.
    private int turnsInTheLine;

    private protected AsyncMapExecutionManager(
        AsyncConcurrencyStrategyBase<TStrategyInput> strategy,
        Func<TInput, TStrategyInput> inputConverter,
        StreamSink<TResult> resultsStreamSink,
        Action<Exception> handleException,
        MapAsyncDeliveryExceptionFactory createDeliveryException,
        MapAsyncEndNotRecordedExceptionFactory createEndNotRecordedException,
        Stream<UnitInternal>? cancelAllStream,
        bool cancelOnDispose)
    {
        this.inputConverter = inputConverter;
        this.stateManager = strategy.CreateStateManager();
        this.resultsStreamSink = resultsStreamSink;
        this.handleException = handleException;
        this.createDeliveryException = createDeliveryException;
        this.createEndNotRecordedException = createEndNotRecordedException;
        this.cancelAllStream = cancelAllStream;
        this.CancelsOnDispose = cancelOnDispose;
        this.reportCancelFailure = this.Report;
    }

    // A disposal with cancelOnDispose true sends this in a transaction. It uses the
    // Snapshot(tracked) and Cancel() pattern of a cancelAll stream from the caller. Attach connects
    // it only where cancelOnDispose is true, and a cancelAll stream from the caller does not change
    // that. It is internal because a test reads its listeners.
    internal StreamSink<UnitInternal> DisposeCancelTrigger { get; } = StreamInternal.CreateSinkImpl<UnitInternal>();

    // Calls the operation of the caller for one item. `cancellation` has the record of a cancel, and it
    // shows the end of the item also.
    private protected abstract Task<MapAsyncResult<TResult>> CallOperation(
        AsyncItemCancellationSource cancellation,
        TInput input,
        CancellationToken token);

    // Sends the error of an item. A flush calls it in its transaction.
    private protected abstract void SendError(TInput input, Exception error);

    // Sends the report of an end that the pipeline could not deliver, in a transaction of its own.
    // `input` is the input of the item, or of the first item where one cancellation ended more than
    // one. It is None only where each transaction of the end failed before it read the queue.
    // Sends the report to the errors of this form, in a transaction of its own. That transaction passes
    // the turn when it has the transaction lock. See PassTheTurn.
    private protected abstract void SendReport(
        MaybeInternal<TInput> input,
        MapAsyncDeliveryExceptionBase report,
        object turn);

    // Listens to each cancellation stream that only this form has.
    private protected abstract void ListenToTheCancellations();

    // Gets the stream of the queue after each admission, in the attach. It fires for each value that
    // the pipeline admits, and for no value after a disposal.
    private protected virtual void KeepTheAdmissions(Stream<TrackedQueue> admissionsStream)
    {
    }

    // Ends the listeners of the cancellation streams for a disposal with cancelOnDispose false. It
    // runs in the transaction of the disposal.
    private protected abstract void EndTheListenersOfADisposalThatDoesNotCancel();

    // The attach is one transaction. Before, the link to the source and each listener of a cancellation
    // had a transaction of their own. Between them, a second thread sent a value, which started, and then
    // sent a cancellation that no listener got. That item then ran to its end. In one transaction, no
    // other transaction can come between the link to the source and the listeners. The Attach of each
    // subclass opens it.
    private protected Cell<TrackedQueue> AttachInTransaction(
        TransactionInternal transaction,
        Stream<TInput> sourceStream)
    {
        Cell<TrackedQueue> trackedCell = this.BuildTrackedCell(transaction: transaction, sourceStream: sourceStream);

        this.trackedCell = trackedCell;

        // Snapshot puts each send on a cancellation stream with the value of `tracked` from
        // the start of that transaction. Thus, a cancellation and an admission in one transaction
        // cannot race each other. This applies to a Queued item and to a Running item in the same
        // manner, because each tracked entry has its own CancellationTokenSource from its
        // admission, at each status.
        //
        // The listener selects the entries, and CancelAfterCommit cancels them after the
        // transaction commits. A cancellation is an effect out of the graph, and nothing can
        // remove that effect. Before, the listener called Cancel() in its callback. A subsequent
        // throw in that transaction did not stop the cancel, although no cancellation committed.
        //
        // A field of this execution manager keeps each of these listeners, and the source stream
        // does not. The caller gives cancelAll and cancelMatching, and those streams can continue
        // after one MapAsync call. For example, one "Cancel" stream can serve a full view. A
        // listener that the source stream keeps holds this pipeline in memory permanently. That
        // pipeline is this execution manager, the result sink, the error sink, and each object
        // that `tracked` reaches. It stays in memory at each state of the references from the
        // caller to IsRunningCell and ItemsCell, and Dispose becomes the only path to release it. With the
        // listener in a field, the subscription continues only while other code keeps this
        // execution manager reachable. That code is usually the caller. The caller holds IsRunningCell
        // and ItemsCell. When no code keeps it, the GC can collect the full graph and this callback
        // stops. This is a protection against a Dispose that a caller forgets, and not a
        // replacement for that call. The time of a GC is not deterministic, and a GC does nothing
        // for a Task that runs. Such a Task continues to its end, at each state of the listeners
        // for a cancellation.
        if (this.cancelAllStream != null)
        {
            this.cancelAllListener =
                this.cancelAllStream
                    .SnapshotImpl(behavior: trackedCell, f: static (_, queue) => queue)
                    .ListenImpl(queue =>
                        this.CancelAfterCommit(queue.ToEntryArray()));
        }

        this.ListenToTheCancellations();

        // Only a Dispose() with cancelOnDispose true sends into the trigger. Thus, this code
        // connects it only for that value, and a cancelAll stream from the caller does not change
        // that. With false, the listener never runs, and the pipeline keeps no node for it.
        // DisposeCancelTrigger is a property of this class, thus this pair is always in the
        // reference graph of this execution manager. The .NET GC collects a cycle that no code can
        // get to.
        //
        // This listener removes the listeners, itself also. Dispose cannot remove them after its
        // send. In an open transaction, the send waits for the close, and a listener that is gone
        // then cancels nothing. The callbacks of the tokens run after the release of the lock, and
        // not in this callback. See RecordTheCancel.
        if (this.CancelsOnDispose)
        {
            this.disposeCancelListener =
                this.DisposeCancelTrigger
                    .SnapshotImpl(behavior: trackedCell, f: static (_, queue) => queue)
                    .ListenImpl(queue =>
                    {
                        this.RemoveListeners();
                        this.RecordTheCancel(entries: queue.ToEntryArray(), trackedCell: this.TrackedCell);
                    });
        }

        return trackedCell;
    }

    private protected static Cell<bool> IsRunningCellOf(Cell<TrackedQueue> trackedCell) =>
        trackedCell.MapImpl(static queue => queue.HasRunning);

    // A view of the queue, and not a copy. Each update of the queue made a new array of AsyncItem
    // here, also when no code read ItemsCell. See ItemsView.
    private protected static Cell<AsyncItemsSnapshot<TInput>> ItemsCellOf(Cell<TrackedQueue> trackedCell) =>
        trackedCell.MapImpl<AsyncItemsSnapshot<TInput>>(static queue => new ItemsView(queue));

    // The cell that holds the queue, built in the transaction that attaches the source.
    //
    // CurrentQueue reads this cell at the first edit of each transaction. The loop is necessary
    // because the transform below is upstream of the cell and reads it. The block gets the source
    // as its state and captures only this.
    private Cell<TrackedQueue> BuildTrackedCell(TransactionInternal transaction, Stream<TInput> sourceStream) =>
        LoopedCell<TrackedQueue>.WithoutCapturesImpl(
            transaction: transaction,
            state: sourceStream,
            f: (trackedCellLoop, sourceStream) =>
            {
                // One object for the life of this manager, made here because EndIfQueued needs this
                // cell. Each item holds it. See AsyncQueuedItem.Cancel.
                AsyncItemPipeline<TStrategyInput> itemPipeline =
                    new(
                        reportCancelFailure: this.reportCancelFailure,
                        endIfQueued: item => this.EndIfQueued(item: item, trackedCell: trackedCellLoop));

                // Map runs as usual transaction code and is not a registered listener callback.
                // Thus, it runs in the transaction of the source. It must not Send. The
                // transaction counts it as a callback while a send drives it. Thus, it returns the
                // new queue into the graph, and Flush sends the edits that it makes.
                //
                // The pipeline tracks each admitted value from this moment. It adds the value with
                // the Queued status, and then promotes it to Running for each ToStart that Admit
                // returns. For the strategies in the library, that is usually the value itself.
                //
                // After a disposal, this code calls no Admit, and gives no queue. Thus, no value
                // goes to the queue or starts, and ItemsCell and IsRunningCell get no new value. The switch
                // removes the source at the commit of the disposal. The test of IsDisposed below
                // stops each admission that comes before that commit, and each Execute call after
                // the disposal.
                Stream<TInput> admittedSourceStream =
                    this.sourceSwitchStreamSink.HoldImpl(sourceStream).SwitchSImpl<TInput, Stream<TInput>>();

                Stream<TrackedQueue> startsStream =
                    admittedSourceStream.MapImpl(static o => new Admission(value: o, completion: null))
                        .OrElseImpl(this.executeRequestsStreamSink)
                        .ChooseInternal(admission =>
                        {
                            TransactionInternal transaction = TransactionInternal.CurrentTransaction();

                            // An admission is a transaction of this pipeline. See Keep.
                            this.TryFailedEndsAfterThisTransaction();

                            TInput o = admission.Value;

                            if (this.IsDisposed)
                            {
                                // Execute answers in each condition, thus a value that arrives after a
                                // disposal is a cancellation and not a value that disappears. The
                                // answer waits for the commit. See CancelAtTheCommit.
                                if (admission.Completion != null)
                                {
                                    CancelAtTheCommit(transaction: transaction, completion: admission.Completion);
                                }

                                return MaybeInternal<TrackedQueue>.None;
                            }

                            AsyncItemCancellationSource cancellation = new();

                            Guid newEntryId = Guid.NewGuid();

                            // The queue that the strategy reads holds each item that this pipeline
                            // tracks now. That is the value after each edit of this transaction. It
                            // does not hold `incoming`, because the edit below is what adds that one.
                            TrackedQueue tracked =
                                this.CurrentQueue(transaction: transaction, trackedBehavior: trackedCellLoop);

                            // Here inputConverter changes TInput into TStrategyInput. This is the input
                            // edge, and the class remarks give more. The newEntry below keeps the
                            // initial TInput, because the result of inputConverter usually has no
                            // inverse.
                            TStrategyInput converted = this.inputConverter(o);

                            // The index calculates its key here, before Admit, thus a throw from it
                            // fails this admission as a throw from Admit does.
                            AsyncQueuedItem<TStrategyInput> incoming =
                                new(
                                    value: converted,
                                    id: newEntryId,
                                    sequence: checked(++this.lastSequence),
                                    indexKey: tracked.KeyOf(converted),
                                    cancellation: cancellation,
                                    pipeline: itemPipeline,
                                    context: admission.Completion?.Context ?? ExecutionContext.Capture());

                            Entry newEntry =
                                new(
                                    tracked: new AsyncTrackedItem<TStrategyInput>(
                                        item: incoming,
                                        status: AsyncItemStatus.Queued),
                                    value: o,
                                    completion: admission.Completion);

                            admission.Completion?.Admit(incoming);

                            IReadOnlyList<AsyncToStart<TStrategyInput>> toStart =
                                this.stateManager.Admit(incoming: incoming, tracked: tracked);

                            // The start list applies to the queue with `incoming` in it, thus the tests
                            // of the list read that queue.
                            TrackedQueue admitted = tracked.Add(newEntry);

                            Entry[] promote = ReadTheStartList(toStart: toStart, queue: admitted);

                            // A strategy refuses a value where it cancels `incoming` and does not
                            // promote it. That cancel asks for the end of the entry, which comes after
                            // this transaction, and the usual end path answers the Task of Execute.
                            // See EndIfQueued.

                            for (int i = 0; i < toStart.Count; i++)
                            {
                                this.PromoteAndLaunch(
                                    transaction: transaction,
                                    toStart: toStart[i],
                                    value: promote[i].Value,
                                    trackedCell: trackedCellLoop,
                                    batch: null);
                            }

                            // The completion records the commit, because a throw after the commit
                            // must not cancel the Task of an admitted value. See FailAdmission.
                            if (admission.Completion != null)
                            {
                                transaction.Last(admission.Completion);
                            }

                            // One edit: the add of `incoming`, and the promotion of each item that
                            // starts. The promotion applies to `admitted`, thus the promotion of
                            // `incoming` finds the entry that the add put there.
                            return MaybeInternal.Some(admitted.Promote(promote));
                        });

                this.KeepTheAdmissions(startsStream);

                // Hold and not Accum. This class makes the queue itself, with Apply, and
                // the cell carries the value that it made. One sequence of edits makes the value
                // that a strategy reads and the value that the cell takes. Thus, the two cannot
                // disagree about the queue, or about the sequence of the edits.
                //
                // OrElse, and the sequence of the two is what makes it correct. One transaction
                // gives at most one value here from each side. `source` is a stream, thus it fires
                // one time for each transaction. One transaction holds one call of Flush,
                // because a continuation opens its own transaction and the deferred path opens one
                // for each action.
                //
                // Where the two fire together, the graph of the caller makes `source` from the
                // results. The value of `starts` then comes after the value of Flush. Flush
                // sends in its own body. The publish operation that admits the next value goes to
                // `source` when this transaction sends the values it holds, which is after that
                // body. OrElse takes the value on the left, thus `starts` is on the left.
                Cell<TrackedQueue> trackedCell =
                    startsStream.OrElseImpl(this.queueUpdatesStreamSink)
                        .HoldImpl(TrackedQueue.Empty(this.stateManager.CreateIndex()));

                return trackedCell;
            });

    // Cancels the Task of an Execute call when the transaction of its admission commits. A Task
    // gets each other answer at a commit also. See Settle. Before, the admission step canceled the
    // Task in the transaction, thus a listener of that transaction found a complete Task before
    // the commit. A transaction that fails runs no last action. The release of the admission
    // cancels the Task then. See SendAdmission.
    private static void CancelAtTheCommit(TransactionInternal transaction, ExecuteCompletion<TResult> completion) =>
        transaction.Last(completion.TrySetCanceled);

    // This is the one limit in this class where the code starts a Task and does not wait for it.
    // StartOperation catches each exception and gives it to Report, which never throws. Thus, its
    // Task cannot fault. This continuation is a guard against a change that breaks that rule. It
    // reads the exception, which marks the Task as observed, and it gives the exception to report.
    //
    // A Task that ran to completion cannot fault, thus it gets no continuation. That is the usual
    // condition when the operation ends before its first await. A Task that faulted before this
    // call gets the continuation, which then runs at once. A test calls this method directly with
    // each kind of Task, because StartOperation never faults.
    //
    // Before, this code threw a fault again in the continuation. That made an unobserved task
    // exception, which ends the process on .NET Framework where ThrowUnobservedTaskExceptions is
    // on.
    internal static void FireAndForget(Task task, Action<Exception> report)
    {
        if (task.Status == TaskStatus.RanToCompletion)
        {
            return;
        }

        task.ContinueWith(
            // ReSharper disable once NullableWarningSuppressionIsUsed - This continuation has
            // TaskContinuationOptions.OnlyOnFaulted set, so the task's Exception property will be non-null.
            continuationAction: static (t, state) => (state as Action<Exception>)?.Invoke(t.Exception!.GetBaseException()),
            state: report,
            cancellationToken: CancellationToken.None,
            continuationOptions: TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            scheduler: TaskScheduler.Default);
    }

    // Gives an exception with no caller to handleException. See AsyncMapTrampoline.Report.
    private protected void Report(Exception error) => AsyncMapTrampoline.Report(handleException: this.handleException, error: error);

    // The queue that a strategy reads. A call of Flush in this transaction leaves the queue it made
    // in completedQueueAndOwner, and this gives that value. Where no call of Flush in this
    // transaction left one, the cell gives the queue from the start of the transaction, which is
    // the correct answer.
    //
    // Each caller gives the transaction that it runs in.
    private TrackedQueue CurrentQueue(TransactionInternal transaction, Behavior<TrackedQueue> trackedBehavior)
    {
        if (this.completedQueueAndOwner != null)
        {
            if (ReferenceEquals(objA: transaction, objB: this.completedQueueAndOwner.Value.Owner))
            {
                return this.completedQueueAndOwner.Value.Queue;
            }
        }

        return trackedBehavior.SampleImpl();
    }

    // Gives the id and the value of each item that a strategy names to start, from the queue that
    // the start applies to. Each test of the list is here, before the first promotion and the first
    // start. Thus, a list that this refuses starts no item. Its throw fails the transaction of the
    // call, and that transaction discards the state that the strategy returned. Before, an item
    // that a list named two times, or a Running item, started again. An item that a cancellation
    // holds with the Queued status is correct to name, because its start ends it. An item that ended
    // is not in the queue.
    private static Entry[] ReadTheStartList(
        IReadOnlyList<AsyncToStart<TStrategyInput>> toStart,
        TrackedQueue queue)
    {
        if (toStart.Count == 0)
        {
            return [];
        }

        Entry[] promote = new Entry[toStart.Count];
        HashSet<Guid>? named = toStart.Count > LinearSearchLimit ? [] : null;

        for (int i = 0; i < toStart.Count; i++)
        {
            // A custom strategy makes the list, and the type of the list does not stop a null entry.
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (toStart[i] is not { } start)
            {
                throw new InvalidOperationException("Could not start item, because the start list holds null.");
            }

            if (queue.Find(start.Item) is not { } entry)
            {
                throw new InvalidOperationException("Could not find item to start.");
            }

            // A HashSet.Add gives false for an id that is in the set.
            if (!named?.Add(entry.Id) ?? IsNamedBefore(promote: promote, count: i, id: entry.Id))
            {
                throw new InvalidOperationException(
                    "Could not start item, because the start list names it more than one time.");
            }

            if (entry.Status == AsyncItemStatus.Running)
            {
                throw new InvalidOperationException("Could not start item, because it is already running.");
            }

            promote[i] = entry;
        }

        return promote;
    }

    // True when one of the first `count` entries of `promote` has this id.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    private static bool IsNamedBefore(Entry[] promote, int count, Guid id)
    {
        for (int i = 0; i < count; i++)
        {
            if (promote[i].Id == id)
            {
                return true;
            }
        }

        return false;
    }

    // The three Execute methods of AsyncMapStatus<TInput, TResult> call these three. The remarks of
    // those methods give the contract, and SendAdmission below gives the mechanism.
    private protected Task<TResult> Execute(TInput value, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return Task.FromCanceled<TResult>(token);
        }

        ExecuteCompletion<TResult, TResult> completion = NewExecuteCompletion(token);

        this.SendAdmission(
            send: () => this.SendExecuteRequest(value: value, completion: completion),
            completion: completion);

        return completion.Task;
    }

    // The read of the cell is in the function that this gives to SendAdmission. Thus, that read
    // is in the transaction of the send and not in this method.
    private protected Task<TResult> ExecuteFromCell(Cell<TInput> value, CancellationToken token)
    {
        ThrowHelper.ThrowIfNull(argument: value, paramName: nameof(value));

        if (token.IsCancellationRequested)
        {
            return Task.FromCanceled<TResult>(token);
        }

        ExecuteCompletion<TResult, TResult> completion = NewExecuteCompletion(token);

        this.SendAdmission(
            send: () => this.SendExecuteRequest(value: value.SampleImpl(), completion: completion),
            completion: completion);

        return completion.Task;
    }

    // The caller makes `completion`, because the type of its Task is the type of the caller. The
    // read and the test of the value are in the transaction of the send, for the same cause as in
    // ExecuteFromCell. Where `read` gives no value at that instant, the call admits nothing. It
    // does not wait for a value.
    private protected void ExecuteIfSome(
        Func<MaybeInternal<TInput>> read,
        ExecuteCompletion<TResult> completion,
        Action onNone) =>
        this.SendAdmission(
            send: () =>
            {
                if (read().TryGetValue(out TInput value))
                {
                    this.SendExecuteRequest(value: value, completion: completion);
                }
                else
                {
                    onNone();
                }
            },
            completion: completion);

    // Sends one admission of an Execute call, and never in a transaction that other code opened.
    //
    // Execute is for a call from the operation of a pipeline. An operation starts after the
    // transaction lock is free, thus such a call has no transaction open. A caller can also have a
    // transaction of its own open. Execute then defers and does not throw, as EndItem does, and
    // the admission gets a transaction of its own.
    //
    // `send` makes the value in the transaction of the send and not before it. Thus, an overload
    // that takes a cell reads that cell in the transaction that admits its value. PostImpl gives
    // that transaction: it opens one where none is open, and it defers to one where a transaction
    // is open.
    //
    // A transaction that fails discards the actions that PostImpl holds. The value then never
    // enters the pipeline, and no end comes for the Task. Thus, this gives PostImpl the release
    // that cancels `completion`, which PostImpl runs where the send does not. A child transaction
    // that committed does not run the release.
    //
    // Where no transaction is open, the release covers only a throw from `send`. A throw while the
    // transaction propagates goes to the caller, and the release does not run. Thus,
    // PostAdmission catches each throw, gives it to handleException, and then cancels
    // `completion`. Execute then gives a canceled Task, as when a transaction of the caller
    // fails, and does not throw. A throw after the commit does not cancel. See FailAdmission.
    //
    // At the depth limit of the core, a new transaction throws. No operation starts there, because
    // Launch gives that start to the thread pool. Other code can call Execute at the limit, such as
    // the release of a post. Thus, there, the admission goes to the thread pool, and the caller gets
    // its Task as at each other depth. The pool sends the value in a transaction of its own, in the
    // sequence of the calls. It gives a failure of that transaction to FailAdmission. See
    // AsyncMapPool.
    private void SendAdmission(Action send, ExecuteCompletion<TResult> completion)
    {
        if (!TransactionInternal.HasCurrentTransaction() && TransactionInternal.IsAtTheAfterReleaseDepthLimit())
        {
            completion.KeepTheContext();

            AsyncMapPool.Shared.Run(
                work: send,
                onFailure: failure => this.FailAdmission(completion: completion, failure: failure));

            return;
        }

        this.PostAdmission(send: send, completion: completion);
    }

    private void PostAdmission(Action send, ExecuteCompletion<TResult> completion)
    {
        try
        {
            TransactionInternal.PostImpl(
                action: send,
                onFailure: _ => completion.TrySetCanceled());
        }
        catch (Exception failure)
        {
            this.FailAdmission(completion: completion, failure: failure);
        }
    }

    // The report comes before the end of the Task. The Task runs its continuations on a different
    // thread. Thus, where the Task ends first, a caller can continue before handleException gets
    // the failure. Report does not throw, thus the Task always ends.
    //
    // The throw can also come after the commit of the transaction, for example from a posted action.
    // The value is then in the queue, and the end of its item answers the Task. Thus, this method
    // cancels the Task only where the transaction did not admit the value.
    private void FailAdmission(ExecuteCompletion<TResult> completion, Exception failure)
    {
        this.Report(failure);

        if (!completion.IsAdmitted)
        {
            completion.TrySetCanceled();
        }
    }

    // Runs an end on a thread of the pool, where no action after a release is on the stack. Thus,
    // the end can open a transaction there. A throw from the end has no caller, thus it goes to
    // handleException. An end goes before an admission or a disposal that waits. See AsyncMapPool.
    private void RunEndOnThePool(Action work) => AsyncMapPool.Shared.RunEnd(work: work, onFailure: this.Report);

    private void SendExecuteRequest(TInput value, ExecuteCompletion<TResult> completion) =>
        this.executeRequestsStreamSink.SendImpl(new Admission(value: value, completion: completion));

    private static ExecuteCompletion<TResult, TResult> NewExecuteCompletion(CancellationToken token) =>
        ExecuteCompletion<TResult, TResult>.Create(toOutput: static result => result, token: token);

    /// <summary>
    ///     Stops this pipeline. See <see cref="AsyncMapStatus.Dispose" /> for the full
    ///     contract. The cancelOnDispose value at Attach sets the cancellation of the
    ///     tracked items, and this method has no parameter for it, because
    ///     IDisposable.Dispose() is the only public path to a disposal.
    ///     <see cref="disposeState" /> makes this method run one time, because each
    ///     thread can call it with no SodaFlow transaction open. A call whose
    ///     transaction fails before its body runs lets the next call run.
    /// </summary>
    private protected void Dispose()
    {
        if (Interlocked.CompareExchange(location1: ref this.disposeState, value: 1, comparand: 0) != 0)
        {
            return;
        }

        // At the depth limit of the core, the transaction of the disposal cannot open on this thread,
        // and a second call does nothing. Thus, the disposal goes to the thread pool. See
        // SendAdmission.
        if (!TransactionInternal.HasCurrentTransaction() && TransactionInternal.IsAtTheAfterReleaseDepthLimit())
        {
            AsyncMapPool.Shared.Run(work: this.DisposeInATransaction, onFailure: this.FailDisposal);

            return;
        }

        try
        {
            this.DisposeInATransaction();
        }
        catch
        {
            this.AllowAnotherDisposal();

            throw;
        }
    }

    private void FailDisposal(Exception failure)
    {
        this.AllowAnotherDisposal();
        this.Report(failure);
    }

    // The transaction of a disposal can fail before its body runs, for example where a start hook
    // throws. The pipeline is then live, thus the next call of Dispose must run. Where the body ran,
    // the pipeline stays disposed. See DisposeInATransaction. Only the disposal that runs writes
    // IsDisposed, and the thread of that disposal reads it here.
    private void AllowAnotherDisposal()
    {
        if (!this.IsDisposed)
        {
            Volatile.Write(location: ref this.disposeState, value: 0);
        }
    }

    private void DisposeInATransaction() =>
        TransactionInternal.Apply(
            code: static (transaction, _, self) =>
            {
                self.IsDisposed = true;

                // From here, the pipeline stays disposed. Thus, Keep drops an end, and the next retry
                // is the last one.
                Volatile.Write(location: ref self.disposeState, value: DisposeStateBodyRan);

                // The last retry of each kept end. See Keep.
                self.TryFailedEndsAfterThisTransaction();

                if (!self.CancelsOnDispose)
                {
                    self.EndTheListenersOfADisposalThatDoesNotCancel();
                }

                // A send throws in a callback. Thus, the sends go in a posted action. The post runs
                // after the commit, while the transaction holds the lock. Thus, no transaction on a
                // different thread can end a Running item before the cancel and promote a Queued item.
                // A transaction that fails drops the post and calls its failure action. That action
                // sends after the release of the lock, because after a failure the transaction
                // cannot receive a send.
                if (transaction.InCallback > 0)
                {
                    TransactionInternal.PostImpl(
                        action: self.SendTheDisposal,
                        onFailure: _ => self.SendTheDisposalAfterTheTransaction());

                    return UnitInternal.Value;
                }

                // A transaction that fails discards the sends below, but the pipeline stays
                // disposed. Thus, the discard sends them again after that transaction. Where the
                // listener of the trigger ran before the failure, it is gone, and no code gets that
                // send.
                transaction.Last(
                    commit: static () =>
                    {
                    },
                    discard: self.SendTheDisposalAfterTheTransaction);

                self.SendTheDisposal();

                return UnitInternal.Value;
            },
            state: this);

    // After the release, no transaction is open. Thus, the sends open a transaction of their own,
    // and ApplyInNewTransaction throws where one is open.
    private void SendTheDisposalAfterTheTransaction() =>
        TransactionInternal.AfterReleaseImpl(this.SendTheDisposalInNewTransaction);

    // The switch removes the link from the source at the commit. The trigger cancels the tracked
    // items, and goes only where cancelOnDispose is true.
    private void SendTheDisposal()
    {
        this.sourceSwitchStreamSink.SendImpl(StreamInternal.NeverImpl<TInput>());

        if (this.CancelsOnDispose)
        {
            this.DisposeCancelTrigger.SendImpl(UnitInternal.Value);
        }
    }

    // At the depth limit of the core, the transaction cannot open on this thread. Thus, the sends
    // then go to the thread pool. A throw there has no caller, thus it goes to handleException.
    private void SendTheDisposalInNewTransaction()
    {
        if (AsyncMapPool.RunsOnThePoolAtTheLimit(
                state: this,
                work: static self => self.SendTheDisposalInNewTransaction(),
                onFailure: static (self, failure) => self.Report(failure)))
        {
            return;
        }

        TransactionInternal.ApplyInNewTransaction(
            code: static (_, self) =>
            {
                self.SendTheDisposal();

                return UnitInternal.Value;
            },
            state: this);
    }

    // The constructor sets this. See the cancelOnDispose parameter of MapAsync. No code changes it, thus
    // it needs no transaction and no Interlocked operation.
    private protected bool CancelsOnDispose { get; }

    private protected bool HasCancelAllStream => this.cancelAllStream != null;

    private protected Cell<TrackedQueue> TrackedCell =>
        this.trackedCell ?? throw new InvalidOperationException("The pipeline is not attached.");

    // This stops a new admission after a disposal. Only code in a SodaFlow transaction reads it
    // and writes it. Thus, it uses the guarantee of one transaction at a time, as each other field in
    // this class does, and a volatile field is not necessary. The one other read is in
    // AllowAnotherDisposal, on the thread of the disposal that failed.
    private protected bool IsDisposed { get; private set; }

    // Removes each listener of a cancellation. A subclass also removes its own.
    private protected virtual void RemoveListeners()
    {
        this.cancelAllListener?.Dispose();
        this.disposeCancelListener?.Dispose();
    }

    private void PromoteAndLaunch(
        TransactionInternal transaction,
        AsyncToStart<TStrategyInput> toStart,
        TInput value,
        Cell<TrackedQueue> trackedCell,
        AsyncMapEndBatch? batch)
    {
        if (toStart.Item.Cancellation.IsCancelCommitted)
        {
            // A cancellation removed this item with the Queued status. This code ends it and does
            // not call the operation. It uses the usual end path, thus a strategy such as Queue in
            // the library starts the next item. EndItem defers itself where a transaction is open,
            // thus this call needs no deferral of its own. It puts this end with each other end of
            // the transaction, and one Flush after the transaction gives them to the strategy
            // together.
            this.EndItem(
                item: toStart.Item,
                pending: AsyncOutcome<MapAsyncResult<TResult>>.Canceled(),
                trackedCell: trackedCell,
                tokenToCheck: null,
                onlyIfQueued: false);

            return;
        }

        // This code defers only the call of the operation. The transaction that promoted the
        // entry gave it the Running status synchronously. An after-last action prevents the start of
        // asynchronous work, which is a side effect, in the transaction that processes the event. It
        // runs only when the transaction commits, and a transaction that fails runs its discard,
        // which does nothing here. The code of an operation before its first await must not run with
        // the lock. Code there that blocks stops each thread from opening a transaction, and code that
        // waits for a transaction on a different thread never ends. Thus, the after-last action gives
        // the call to AfterReleaseImpl, which holds it until the transaction lock is free.
        // AfterReleaseImpl runs the call on this thread, thus the operation starts inline, as before,
        // and not on the thread pool. The trampoline keeps the sequence of the starts and the flushes
        // on this thread. See AsyncMapTrampoline. StartOperation is a usual async Task method.
        // FireAndForget is the one position where this code does not await its Task, and that is
        // explicit and not a discard in an async void method.
        //
        // Before, a posted action did this. A post runs in a child transaction of its own, after the
        // after-last actions, and that transaction cost objects for each item. The start now goes to
        // AfterReleaseImpl before the posts of this transaction run. A posted disposal records the
        // cancel of each item in its post, which is before the release. StartOperation reads that
        // record again before it calls the operation. Thus, an item that this transaction admits
        // does not start after a disposal that this transaction posts. See
        // AnItemThatTheTransactionOfAPostedDisposalAdmitsDoesNotStart.
        //
        // An end from the line gives the start to its batch, which obeys the same rule.
        if (batch != null)
        {
            this.AddStart(transaction: transaction, toStart: toStart, value: value, trackedCell: trackedCell, batch: batch);

            return;
        }

        transaction.AfterLast(
            commit: () =>
                TransactionInternal.AfterReleaseImpl(() =>
                    this.Launch(toStart: toStart, value: value, trackedCell: trackedCell)),
            discard: static () => { });
    }

    // A method of its own, thus the closure of the usual path does not hold the batch.
    private void AddStart(
        TransactionInternal transaction,
        AsyncToStart<TStrategyInput> toStart,
        TInput value,
        Cell<TrackedQueue> trackedCell,
        AsyncMapEndBatch batch) =>
        transaction.AfterLast(
            commit: () => batch.AddStart(() => this.Launch(toStart: toStart, value: value, trackedCell: trackedCell)),
            discard: static () => { });

    // At the depth limit of the core, the code of the operation before its first await cannot open
    // a transaction on this thread. Near the limit, that code can send, but the work that follows
    // from the send cannot. Thus, the operation starts on the thread pool some levels before the
    // limit. Each exception of StartOperation goes to Report, thus no Task faults there. See
    // AsyncMapPool.
    //
    // An item that waited starts at the end of an earlier item, and that end runs in the execution
    // context of the earlier item. Thus, the operation starts in the context of its own admission.
    // The step sets that context and not the caller of Run, because a step can wait and then run
    // below a different step.
    private void Launch(AsyncToStart<TStrategyInput> toStart, TInput value, Cell<TrackedQueue> trackedCell)
    {
        if (AsyncMapPool.RunsOnThePoolNearTheLimit(
                state: (Self: this, ToStart: toStart, Value: value, TrackedCell: trackedCell),
                work: static state =>
                    state.Self.Launch(toStart: state.ToStart, value: state.Value, trackedCell: state.TrackedCell),
                onFailure: static (state, failure) => state.Self.Report(failure)))
        {
            return;
        }

        AsyncMapTrampoline.Run(
            step: static state =>
                AsyncMapContext.Run(
                    context: state.ToStart.Item.TakeContext(),
                    code: static start =>
                        FireAndForget(
                            task: start.Self.StartOperation(
                                toStart: start.ToStart,
                                value: start.Value,
                                trackedCell: start.TrackedCell),
                            report: start.Self.reportCancelFailure),
                    state: state),
            state: (Self: this, ToStart: toStart, Value: value, TrackedCell: trackedCell),
            report: static (state, failure) => state.Self.Report(failure),
            keepsTheContext: false);
    }

    private async Task StartOperation(
        AsyncToStart<TStrategyInput> toStart,
        TInput value,
        Cell<TrackedQueue> trackedCell)
    {
        // Each exception goes to Report, thus the Task of this method cannot fault. See
        // FireAndForget.
        try
        {
            // A cancel that the transaction of the promotion asked for has its record at the commit,
            // which is before this code. PromoteAndLaunch read the record before that. Thus, the item
            // ends here as it ends there, and this code does not call the operation. The record is
            // necessary, because the source cancels after the release of the lock, and this code
            // can run before that.
            if (toStart.Item.Cancellation.IsCancelCommitted)
            {
                this.EndItem(
                    item: toStart.Item,
                    pending: AsyncOutcome<MapAsyncResult<TResult>>.Canceled(),
                    trackedCell: trackedCell,
                    tokenToCheck: null,
                    onlyIfQueued: false);

                return;
            }

            // The operation monitors the token of the strategy, when there is one, such as an
            // external timeout, and also the cancellation of this item. Where the strategy gives a
            // token that can cancel, a linked source joins the two. Otherwise, the token of the
            // item is sufficient, and this code makes no linked source. The library strategies
            // give no token.
            CancellationTokenSource? linked =
                toStart.StrategyToken.CanBeCanceled
                    ? CancellationTokenSource.CreateLinkedTokenSource(
                        token1: toStart.StrategyToken,
                        token2: toStart.Item.Cancellation.Token)
                    : null;

            CancellationToken token = linked?.Token ?? toStart.Item.Cancellation.Token;

            AsyncOutcome<MapAsyncResult<TResult>> pending;
            CancellationToken? tokenToCheck;

            // The try holds the operation and not the end of the item. A throw from the end is a
            // failure of a listener, and not a failure of the operation. Before, the catch below got it
            // and ended the item a second time, as if the operation threw.
            try
            {
                // This code calls the operation inline, on this thread, and awaits it. The
                // operation moves to a different thread only when it must, such as at its own first
                // await. This code never sends it to the thread pool only to start it. When the
                // operation ends before this await, the await continues synchronously and there is
                // no continuation on a different thread. `value` is the initial TInput at the
                // admission of this item. PromoteAndLaunch gives it to this method, as the class
                // remarks give, and no code calculates it again from TStrategyInput. The operation is
                // the code of a user, and it can wait for a different pipeline. See RunUserCode.
                MapAsyncResult<TResult> operationResult =
                    await AsyncMapTrampoline.RunUserCode(
                            code: static state =>
                                state.Self.CallOperation(
                                    cancellation: state.Cancellation,
                                    input: state.Value,
                                    token: state.Token),
                            state: (Self: this, toStart.Item.Cancellation, Value: value, Token: token))
                        .ConfigureAwait(false);

                pending = AsyncOutcome<MapAsyncResult<TResult>>.Succeeded(operationResult);
                tokenToCheck = token;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                pending = AsyncOutcome<MapAsyncResult<TResult>>.Canceled();
                tokenToCheck = null;
            }
            catch (Exception ex)
            {
                pending = AsyncOutcome<MapAsyncResult<TResult>>.Failed(ex);
                tokenToCheck = token;
            }

            try
            {
                this.EndItem(
                    item: toStart.Item,
                    pending: pending,
                    trackedCell: trackedCell,
                    tokenToCheck: tokenToCheck,
                    onlyIfQueued: false);
            }
            finally
            {
                linked?.Dispose();
            }
        }
        catch (Exception e)
        {
            this.Report(e);
        }
    }

    // Gives the cancel of the entries to the transaction of the listener as a posted action. That
    // action runs after the transaction commits, and a transaction that fails discards it. It
    // runs in a transaction of its own. Thus, EndItem collects the ends of the Queued entries for
    // one Flush, as before.
    private protected void CancelAfterCommit(Entry[] entries)
    {
        if (entries.Length == 0)
        {
            return;
        }

        TransactionInternal.PostImpl(
            action: static state => state.Self.RecordTheCancel(entries: state.Entries, trackedCell: state.TrackedCell),
            state: (Self: this, Entries: entries, this.TrackedCell));
    }

    // Records the cancel of each entry, ends the Queued ones, and cancels the sources after the
    // release of the lock. Two paths come here. A cancellation stream comes here in a posted
    // action, after its transaction committed. A disposal comes here in the listener of its
    // trigger. A disposal does not wait for a commit, because the pipeline stays disposed after a
    // transaction that fails. Where that transaction fails before this code runs, Dispose sends
    // the trigger again after it.
    //
    // The record is the decision, and this code writes it while its transaction holds the lock.
    // Thus, from the next transaction, an item of these entries does not start and does not
    // publish. Before, the decision was the token. The end of an item read the token, and then its
    // flush waited for the lock. A cancel that committed between the two did not stop the publish.
    // See AsyncItemCancellationSource.
    //
    // The entries are from the start of the transaction that asked for the cancel. An item of
    // them can end in that same transaction, for example where the cancellation stream comes from
    // the results. The Flush of that end disposes the source of the item at the commit, which is
    // before this code. CancelOnce does nothing for a disposed source. Cancel() of the item is not
    // correct here: a transaction is open, and Cancel() waits for a second commit.
    //
    // A Running item observes its token and its operation ends, thus EndItem runs for it on the
    // usual path. A Queued item runs no operation, thus nothing observes its token. Before this,
    // the end of such an item at a disposal waited for a promotion. A promotion comes from the end
    // of a different item. Where no other item ended, the item stayed in the queue with the Queued
    // status, and no stream said that it ended.
    //
    // EndItem defers each end, because a transaction is open here. A disposal runs this code in a
    // registered listener callback, where a send is not legal. A canceled end sends nothing. Thus,
    // a cancellation of more than one Queued item gives the strategy one call, and not one call for
    // each item. That call reads the queue that holds no item of those ends.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which every caller gives.
    private void RecordTheCancel(Entry[] entries, Cell<TrackedQueue> trackedCell)
    {
        if (entries.Length == 0)
        {
            return;
        }

        // A cancel is a transaction of this pipeline. The retry comes after the record of the
        // cancel, thus a kept end of a canceled item goes to OnCanceled. See Keep.
        this.TryFailedEndsAfterThisTransaction();

        foreach (Entry e in entries)
        {
            e.Cancellation.CommitCancel();

            if (e.Status != AsyncItemStatus.Queued)
            {
                continue;
            }

            this.EndItem(
                item: e.Tracked.Item,
                pending: AsyncOutcome<MapAsyncResult<TResult>>.Canceled(),
                trackedCell: trackedCell,
                tokenToCheck: null,
                onlyIfQueued: false);
        }

        TransactionInternal.AfterReleaseImpl(() => this.CancelSources(entries));
    }

    // Cancels the source of each entry, with no transaction lock. Thus, the code after an await
    // that a callback of a token completes runs with no transaction open, and it can send. Before,
    // that code ran with the lock, and at a disposal it also ran in a listener callback.
    //
    // Cancel() of a source runs the callbacks on its token and throws what they throw. That throw
    // must not stop the cancel of the entries after it, because the cancel committed for each of
    // them. It has no caller: the transaction that asked for the cancel is complete, and a
    // disposal must not throw for it. Thus, each throw goes to handleException after the last
    // entry. Before, at a disposal, a throw stopped the loop and made the transaction of Dispose
    // fail, and the subsequent items had no cancel. The callbacks are the code of a user. See
    // RunUserCode.
    //
    // At the depth limit of the core, a callback cannot open a transaction on this thread. Thus,
    // the cancels then go to the thread pool. See AsyncMapPool.
    // ReSharper disable once SuggestBaseTypeForParameter - CA1859 asks for the array, which the one caller gives.
    private void CancelSources(Entry[] entries)
    {
        if (AsyncMapPool.RunsOnThePoolAtTheLimit(
                state: (Self: this, Entries: entries),
                work: static state => state.Self.CancelSources(state.Entries),
                onFailure: static (state, failure) => state.Self.Report(failure)))
        {
            return;
        }

        List<Exception>? failures = null;

        foreach (Entry e in entries)
        {
            try
            {
                AsyncMapTrampoline.RunUserCode(
                    code: static cancellation =>
                    {
                        cancellation.CancelOnce();

                        return UnitInternal.Value;
                    },
                    state: e.Cancellation);
            }
            catch (Exception failure)
            {
                (failures ??= []).Add(failure);
            }
        }

        if (failures != null)
        {
            this.Report(failures.Count == 1 ? failures[0] : new AggregateException(failures));
        }
    }

    // The end of an item that a strategy canceled with AsyncQueuedItem.Cancel. A Queued item runs
    // no operation, thus no other code ends it. Without this end, it stays in the queue, and
    // OnCanceled does not run for it. The Task of its Execute call does not end. The strategy calls
    // Cancel in one of its methods, in the transaction of that call. The status of the item and the
    // commit of its cancel are not known there. Thus, the flush reads them, in its own transaction
    // after that one. See PendingEnd.OnlyIfQueued. EndItem collects the ends of one transaction,
    // thus the items that one call of the strategy cancels go to one OnCanceled call.
    private void EndIfQueued(AsyncQueuedItem<TStrategyInput> item, Cell<TrackedQueue> trackedCell) =>
        this.EndItem(
            item: item,
            pending: AsyncOutcome<MapAsyncResult<TResult>>.Canceled(),
            trackedCell: trackedCell,
            tokenToCheck: null,
            onlyIfQueued: true);

    // Ends an item, and never from a SodaFlow callback.
    //
    // The operation of a Running item ends on the thread that cancels its token: Cancel() runs the
    // registrations of the token, one of those completes the Task of the operation, and the
    // continuation of that Task runs there. That thread is in the callback of the listener for a
    // cancellation stream, thus a send from Flush throws, and the throw goes into the
    // machinery of Cancel() where no code reports it. The item then had an OnCompleted and stayed
    // in the queue. The strategy and the pipeline disagreed from that moment.
    //
    // A test for a transaction covers each path to here. A continuation on a thread from the pool
    // has none, and an operation that completes synchronously in its start has none. There, this
    // code flushes through the trampoline. The pipeline cancels a source after the release of the
    // lock, thus a continuation on the thread of that cancel also has none. A token that other code
    // cancels in a transaction, such as the token of a strategy, gives one. There, AfterReleaseImpl
    // gives the end its own transaction after that one releases the lock.
    private void EndItem(
        AsyncQueuedItem<TStrategyInput> item,
        AsyncOutcome<MapAsyncResult<TResult>> pending,
        Cell<TrackedQueue> trackedCell,
        CancellationToken? tokenToCheck,
        bool onlyIfQueued)
    {
        // A cancellation that arrived while the operation ran makes the item Canceled, also when
        // the operation gave a result or threw. The record of the item shows a cancel that
        // committed, also before its source cancels. The token also shows a cancel of the token of
        // the strategy. A cancel that commits after this test and before the flush is possible
        // also, and FlushInTransaction reads the record again for it.
        AsyncOutcome<MapAsyncResult<TResult>> outcome =
            item.Cancellation.IsCancelCommitted || tokenToCheck is { IsCancellationRequested: true }
                ? AsyncOutcome<MapAsyncResult<TResult>>.Canceled()
                : pending;

        PendingEnd end = new(item: item, outcome: outcome, tokenToCheck: tokenToCheck, onlyIfQueued: onlyIfQueued);

        // A canceled end sends nothing, and it goes to OnCanceled. Each other end can send a
        // result or an error, and it goes to OnCompleted. One transaction carries one value of a
        // stream, thus one such end is the most that a transaction can hold. The edit of the queue
        // for such an end also belongs in the transaction that sends its result. Where it is not, a
        // graph that reads the queue and the result together sees two instants where the pipeline
        // made one. Thus, this code collects only canceled ends in one list.
        bool sends =
            outcome.Match(
                onSucceeded: static _ => true,
                onFailed: static _ => true,
                onCanceled: static () => false);

        TransactionInternal? current = TransactionInternal.GetCurrentTransaction();

        if (current is null)
        {
            // This end is the only one of its transaction, and Flush opens that transaction.
            List<PendingEnd> alone = [end];
            this.FlushOnTheTrampoline(ends: alone, sends: sends, trackedCell: trackedCell);

            return;
        }

        // A transaction is open, thus this code can be in a callback, where a send is not legal.
        // AfterReleaseImpl runs the Flush after this transaction releases the lock, and the Apply in
        // Flush opens a transaction of its own. There, a send is legal and the cell holds the value
        // that this transaction gave it. PostImpl is not sufficient. A posted action runs in a child
        // transaction, and a failure of that child goes to the code that ran this transaction. Flush
        // must see its own failure, because it ends the items again after a failure.
        if (sends)
        {
            item.KeepTheContext();
            this.FlushAloneAfterTheRelease(end: end, trackedCell: trackedCell);

            return;
        }

        // The canceled ends of this transaction go in one list, and one Flush after the transaction
        // reads them.
        if (this.pendingCancellations is not { } cancellations
            || !ReferenceEquals(objA: cancellations.Owner, objB: current))
        {
            cancellations = new PendingCancellations(manager: this, owner: current, trackedCell: trackedCell);
            this.pendingCancellations = cancellations;

            TransactionInternal.AfterReleaseImpl(cancellations.Flush);
        }

        cancellations.Add(end);
    }

    // A method of its own, thus only this path makes the closure. A lambda in EndItem captures the
    // parameter of EndItem, and each call of EndItem then makes the closure.
    private void FlushAloneAfterTheRelease(PendingEnd end, Cell<TrackedQueue> trackedCell)
    {
        List<PendingEnd> alone = [end];

        // The transaction can be one of other code, in a different execution context.
        TransactionInternal.AfterReleaseImpl(() =>
            AsyncMapContext.Run(
                context: alone[0].Item.TakeContext(),
                code: static state =>
                    state.Self.FlushOnTheTrampoline(ends: state.Ends, sends: true, trackedCell: state.TrackedCell),
                state: (Self: this, Ends: alone, TrackedCell: trackedCell)));
    }

    // Flushes now, or after the step that this thread runs now. A throw goes to the caller when the
    // flush runs now, as before. When the flush waits, its caller returned, and the throw goes to
    // Report. See AsyncMapTrampoline.
    //
    // An operation that ends before its first await ends below the step that started it, which can be
    // the end of a different item. Its flush then waits for that step. A flush that sends keeps the
    // execution context of its item, thus the listeners of the result see the ambient data of the
    // send of that item.
    private void FlushOnTheTrampoline(IReadOnlyList<PendingEnd> ends, bool sends, Cell<TrackedQueue> trackedCell)
    {
        // One call for each value of sends. A state that holds sends takes the bytes of the context.
        if (sends)
        {
            AsyncMapTrampoline.Run(
                step: static state => state.Self.Flush(ends: state.Ends, sends: true, trackedCell: state.TrackedCell),
                state: (Self: this, Ends: ends, TrackedCell: trackedCell),
                report: static (state, failure) => state.Self.Report(failure),
                keepsTheContext: true);
        }
        else
        {
            AsyncMapTrampoline.Run(
                step: static state => state.Self.Flush(ends: state.Ends, sends: false, trackedCell: state.TrackedCell),
                state: (Self: this, Ends: ends, TrackedCell: trackedCell),
                report: static (state, failure) => state.Self.Report(failure),
                keepsTheContext: false);
        }
    }

    /// <summary>
    ///     The one method that makes the effects of each item at its end. An item with
    ///     no start, which a cancellation removed with the Queued status, also comes
    ///     here. This method asks the strategy for one decision over the items that
    ///     end together. Then, in one atomic SodaFlow transaction, it publishes each
    ///     outcome that the strategy asks for, removes the entry of each item,
    ///     promotes each item that the strategy selects, and disposes the
    ///     CancellationTokenSource of each one.
    ///     <para>
    ///         <paramref name="sends" /> says which method answers. A cancellation can
    ///         end more than one item at one instant, and no canceled end sends
    ///         anything. Thus, EndItem gives all of those ends to one call, and
    ///         OnCanceled makes one decision for them. One edit of the queue then
    ///         answers one instant, and no observer of the queue sees a state between
    ///         the ends.
    ///     </para>
    ///     <para>
    ///         An end that sends a result or an error is alone in its call, and
    ///         OnCompleted reads it. One transaction carries one value of a stream,
    ///         thus one such end is the most that a transaction can hold. The edit of
    ///         the queue for that end is in this same transaction as its send. Where
    ///         it is not, a graph that reads the queue and the result together sees
    ///         two instants where the pipeline made one. A caller that wants results
    ///         for a batch of inputs asks for that in the types. One MapAsync goes
    ///         from TInput to a list of inputs, and a second goes from that list to a
    ///         list of results.
    ///     </para>
    ///     <para>
    ///         The removal of an entry and the disposal of its CancellationTokenSource
    ///         are in the same transaction, thus the Snapshot of a cancellation stream
    ///         never reads a stale entry. That Snapshot sees the entry from before
    ///         this transaction, and a cancellation can then remove it, or it does not
    ///         see the entry at all, from after this transaction.
    ///     </para>
    ///     <para>
    ///         EndItem gives this method each end, never from a callback, and always
    ///         through <see cref="AsyncMapTrampoline" />. A cancellation on each item
    ///         of a long queue thus does not make a depth of calls. The loop of the
    ///         trampoline runs the flush and the start of each item. Thus, operations
    ///         that complete synchronously also do not make a depth of calls. Before,
    ///         each item started the next in a call, and a queue of 1,000 such items
    ///         stopped the process with a stack overflow.
    ///     </para>
    /// </summary>
    /// <param name="ends">
    ///     The ends to make the effects of. One of them can send only where
    ///     <paramref name="sends" /> is true.
    /// </param>
    /// <param name="sends">
    ///     True for the one end that can send a result or an error, which OnCompleted
    ///     reads. False for the canceled ends of one transaction, which OnCanceled
    ///     reads. A true end goes to OnCanceled also, where a cancel of its item
    ///     committed before this transaction.
    /// </param>
    /// <param name="trackedCell">The cell that holds the queue of this pipeline.</param>
    /// <remarks>
    ///     <para>
    ///         A listener can throw in the transaction of this method. That listener
    ///         can be on the results, on the errors, or on the queue. The transaction
    ///         then fails, and the edit of the queue and each send go with it. The Task
    ///         of Execute and the CancellationTokenSource of each item change only when
    ///         the transaction commits. Thus, after a failure, each item stays live in
    ///         the queue.
    ///     </para>
    ///     <para>
    ///         This method then ends the items again, in a new transaction that sends
    ///         nothing. That end cancels the Task of each item, as for a result that
    ///         the strategy does not publish, and the next item can start. Then this
    ///         method sends the failure to the errors in a
    ///         <see cref="MapAsyncDeliveryExceptionBase" />. That send has a transaction of
    ///         its own. Thus, a listener on the errors that throws cannot stop the
    ///         pipeline. A throw from that second end or from that send goes to
    ///         handleException in an AggregateException after the first failure.
    ///         Thus, this method does not throw.
    ///     </para>
    ///     <para>
    ///         Where the second end fails also, each item stays in the queue. This
    ///         method then fails the Task of each item with a
    ///         <see cref="MapAsyncEndNotRecordedExceptionBase" />, and keeps the ends.
    ///         The pipeline tries them again after its next transaction. See Keep.
    ///     </para>
    ///     <para>
    ///         Where a different end waits for the transaction lock, this end can go
    ///         into a line and not run in this call. This method then returns
    ///         immediately. See CanWaitForTheLock.
    ///     </para>
    ///     <para>
    ///         This method runs only where no transaction is open. Thus, each
    ///         ApplyInNewTransaction here opens a transaction, and a failure of that
    ///         transaction comes back here. Where a transaction is open, it throws.
    ///         See <see cref="EndItem" />.
    ///     </para>
    /// </remarks>
    private void Flush(IReadOnlyList<PendingEnd> ends, bool sends, Cell<TrackedQueue> trackedCell)
    {
        // At the depth limit of the core, the transaction of the end cannot open on this thread.
        // Thus, the end goes to the thread pool, and the item does not stay Running. See
        // SendAdmission.
        if (TransactionInternal.IsAtTheAfterReleaseDepthLimit())
        {
            this.FlushOnThePool(ends: ends, sends: sends, trackedCell: trackedCell);

            return;
        }

        // An earlier end goes first. See Keep.
        this.TryFailedEndsAgain();

        if (this.CanWaitForTheLock(ends))
        {
            this.FlushInItsTurn(ends: ends, sends: sends, trackedCell: trackedCell, turn: ends);
        }
        else
        {
            this.FlushFromTheLine(ends: ends, sends: sends, trackedCell: trackedCell);
        }
    }

    // A method of its own, thus only an end at the limit makes the closure.
    private void FlushOnThePool(IReadOnlyList<PendingEnd> ends, bool sends, Cell<TrackedQueue> trackedCell) =>
        this.RunEndOnThePool(() => this.FlushOnTheTrampoline(ends: ends, sends: sends, trackedCell: trackedCell));

    private void FlushInItsTurn(IReadOnlyList<PendingEnd> ends, bool sends, Cell<TrackedQueue> trackedCell, object turn)
    {
        try
        {
            this.FlushOnce(ends: ends, sends: sends, trackedCell: trackedCell, report: null, turn: turn);
        }
        catch (Exception failure)
        {
            this.Recover(ends: ends, sends: sends, trackedCell: trackedCell, failure: failure);
        }
    }

    private void FlushFromTheLine(IReadOnlyList<PendingEnd> ends, bool sends, Cell<TrackedQueue> trackedCell)
    {
        Interlocked.Increment(ref this.turnsInTheLine);

        AsyncMapPool.Shared.WaitForTheTurn(
            new FlushInTheLine(manager: this, ends: ends, sends: sends, trackedCell: trackedCell));
    }

    // True where this thread can open a transaction of an end now, and wait for the transaction lock
    // there. Otherwise, the end goes into the line of AsyncMapPool, and this thread is free. One long
    // transaction then holds one thread for the ends of all pipelines, and not one thread for each end.
    //
    // An end that follows from a transaction of this thread does not take the turn. An example is the
    // end of an operation with no await, in the send of its value. That thread waited for the lock a
    // moment before, for the transaction itself. Thus, the end waits as that transaction did, and the
    // send returns after the result, as before. Where an earlier end of this pipeline is in the line,
    // the end goes behind it. The results of one pipeline then keep their sequence.
    private bool CanWaitForTheLock(object turn) =>
        TransactionInternal.IsInAnAfterReleaseRun()
            ? Volatile.Read(ref this.turnsInTheLine) == 0
            : AsyncMapPool.Shared.TryTakeTheTurn(turn);

    // Runs one transaction of an end that failed: now, or from the line. Each transaction has a turn
    // of its own, because the transaction before it passed its turn.
    private void RunInATurn(Action<object> work)
    {
        object turn = new();

        if (this.CanWaitForTheLock(turn))
        {
            work(turn);
        }
        else
        {
            this.WaitInTheLine(work);
        }
    }

    // The work runs as a step of the trampoline, thus an operation that it starts runs after it, as
    // for an end that does not wait.
    private void WaitInTheLine(Action<object> work)
    {
        TurnInTheLine turn = new();

        Interlocked.Increment(ref this.turnsInTheLine);

        AsyncMapPool.Shared.WaitForTheTurn(
            turn: turn,
            work: () =>
                AsyncMapTrampoline.Run(
                    step: static state => state.Work(state.Turn),
                    state: (Self: this, Work: work, Turn: turn),
                    report: static (state, failure) => state.Self.Report(failure),
                    keepsTheContext: false),
            onFailure: this.Report);
    }

    // The body of each transaction of an end calls this first, thus the turn goes to the next end
    // while this thread holds the lock. The caller of the transaction calls it again, because a start
    // hook that throws stops the transaction before its body. The second call does nothing where the
    // first one ran.
    private protected void PassTheTurn(object turn)
    {
        AsyncMapPool.Shared.PassTheTurn(turn);

        if (turn is TurnInTheLine { HasTheLock: false } inTheLine)
        {
            inTheLine.HasTheLock = true;
            Interlocked.Decrement(ref this.turnsInTheLine);
        }
    }

    // The strategy reads the second end also. Its decision from the first end went with the first
    // transaction, and its state keeps each change of that call. See the remarks of
    // AsyncConcurrencyStrategy.OnCompleted.
    private void Recover(IReadOnlyList<PendingEnd> ends, bool sends, Cell<TrackedQueue> trackedCell, Exception failure)
    {
        // The error that the first transaction sent, where it sent one. A listener after the throw
        // did not get it. It stays only in the report and in the Task of Execute.
        MapAsyncDeliveryExceptionBase report =
            this.createDeliveryException(
                message: AnyStrategyFailed(ends)
                    ? MapAsyncDeliveryExceptionBase.StrategyFailedMessage
                    : MapAsyncDeliveryExceptionBase.DefaultMessage,
                innerException: failure,
                undeliveredError: sends ? UndeliveredError(ends[0]) : MaybeInternal<Exception>.None);

        this.RunInATurn(turn =>
        {
            try
            {
                this.FlushOnce(ends: ends, sends: sends, trackedCell: trackedCell, report: report, turn: turn);
            }
            catch (Exception endFailure)
            {
                this.Report(new AggregateException(failure, endFailure));
                this.Keep(ends: ends, sends: sends, trackedCell: trackedCell, report: report);
            }

            // The errors get the report also where the second end failed. The send has a transaction
            // of its own, thus the failure of the end does not stop it.
            MaybeInternal<TInput> input = FirstInput(ends);

            this.RunInATurn(reportTurn => this.SendTheReport(input: input, report: report, turn: reportTurn));
        });
    }

    private void SendTheReport(MaybeInternal<TInput> input, MapAsyncDeliveryExceptionBase report, object turn)
    {
        try
        {
            this.SendReport(input: input, report: report, turn: turn);
        }
        catch (Exception reportFailure)
        {
            this.Report(new AggregateException(report, reportFailure));
        }
        finally
        {
            this.PassTheTurn(turn);
        }
    }

    // The error that the first transaction sent, where it sent one. A strategy that failed in
    // OnCompleted, or after it, stops the end before the send. The exception of a failed operation
    // then goes nowhere else, thus the report holds it. A strategy that did not fail and did not
    // publish dropped that exception, thus the report does not hold it.
    private static MaybeInternal<Exception> UndeliveredError(PendingEnd end)
    {
        if (end.SentError.TryGetValue(out _) || !end.StrategyFailed)
        {
            return end.SentError;
        }

        return end.Outcome.Match(
            onSucceeded: static _ => MaybeInternal<Exception>.None,
            onFailed: MaybeInternal<Exception>.Some,
            onCanceled: static () => MaybeInternal<Exception>.None);
    }

    private static MaybeInternal<TInput> FirstInput(IReadOnlyList<PendingEnd> ends)
    {
        // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
        // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
        for (int i = 0; i < ends.Count; i++)
        {
            if (ends[i].Entry is { } entry)
            {
                return MaybeInternal.Some(entry.Value);
            }
        }

        return MaybeInternal<TInput>.None;
    }

    private static bool AnyStrategyFailed(IReadOnlyList<PendingEnd> ends)
    {
        // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
        // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
        for (int i = 0; i < ends.Count; i++)
        {
            if (ends[i].StrategyFailed)
            {
                return true;
            }
        }

        return false;
    }

    // Answers the Task of each end whose two transactions failed, and keeps the ends for a retry.
    // Such an end is a kept end. Each Task fails with the exception that createEndNotRecordedException
    // makes. This is also true for an end that the first transaction did not publish. Thus, the
    // caller can see that the item stays in ItemsCell, and a cancel or the plain report does not hide
    // it. The retry runs after the next transaction of this pipeline: an admission, a cancel, a
    // disposal, or the end of a different item. When the failure stops, a retry removes the item
    // from the queue.
    //
    // After a disposal, a retry is the last one, and the pipeline then drops the end. A disposal
    // tries the end one time. See TryFailedEndsAgain.
    private void Keep(
        IReadOnlyList<PendingEnd> ends,
        bool sends,
        Cell<TrackedQueue> trackedCell,
        MapAsyncDeliveryExceptionBase report)
    {
        MapAsyncEndNotRecordedExceptionBase? notRecorded = null;

        foreach (PendingEnd end in ends)
        {
            if (end.Completion is { } completion)
            {
                completion.TrySetException(notRecorded ??= this.createEndNotRecordedException(report));
            }
        }

        // The test is in the lock. The body of the disposal sets 2 before it reads the list in the
        // lock. Thus, either the disposal tries this end one time, or this end does not go in.
        lock (this.failedEnds)
        {
            if (Volatile.Read(ref this.disposeState) == DisposeStateBodyRan)
            {
                return;
            }

            this.failedEnds.Add(new FailedEnd(ends: ends, sends: sends, trackedCell: trackedCell, report: report));
        }
    }

    // Asks for a retry of the kept ends after the transaction that this thread runs. Where no
    // transaction is open, the retry runs now. A transaction that fails also gets its retry.
    private void TryFailedEndsAfterThisTransaction()
    {
        lock (this.failedEnds)
        {
            if (this.failedEnds.Count == 0)
            {
                return;
            }
        }

        TransactionInternal.AfterReleaseImpl(() =>
            AsyncMapTrampoline.Run(
                step: static self => self.TryFailedEndsAgain(),
                state: this,
                report: static (self, failure) => self.Report(failure),
                keepsTheContext: false));
    }

    // Tries each kept end again, in a transaction of its own, with the report of its first
    // failure. Thus, that transaction sends nothing, as the second end sends nothing. An end that
    // fails again goes back to the list, and its failure goes to handleException. After a
    // disposal, the end does not go back.
    //
    // This runs only where no transaction is open. Flush and the trampoline give that.
    private void TryFailedEndsAgain()
    {
        // At the depth limit of the core, the transaction cannot open on this thread. See Flush. A
        // retry is an end, thus it goes before the admissions that wait on the pool.
        if (TransactionInternal.IsAtTheAfterReleaseDepthLimit())
        {
            this.RunEndOnThePool(() =>
                AsyncMapTrampoline.Run(
                    step: static self => self.TryFailedEndsAgain(),
                    state: this,
                    report: static (self, failure) => self.Report(failure),
                    keepsTheContext: false));

            return;
        }

        FailedEnd[] failed;

        lock (this.failedEnds)
        {
            if (this.failedEnds.Count == 0)
            {
                return;
            }

            failed = [.. this.failedEnds];
            this.failedEnds.Clear();
        }

        foreach (FailedEnd end in failed)
        {
            this.RunInATurn(turn => this.TryFailedEndAgain(end: end, turn: turn));
        }
    }

    // The read of the disposal is here and not before the wait in the line, because a disposal can
    // come in that wait.
    private void TryFailedEndAgain(FailedEnd end, object turn)
    {
        bool last = Volatile.Read(ref this.disposeState) == DisposeStateBodyRan;

        try
        {
            this.FlushOnce(
                ends: end.Ends,
                sends: end.Sends,
                trackedCell: end.TrackedCell,
                report: end.Report,
                turn: turn);
        }
        catch (Exception retryFailure)
        {
            if (end.Reports < ReportsForAFailedEnd)
            {
                end.Reports++;
                this.Report(new AggregateException(end.Report, retryFailure));
            }

            if (!last)
            {
                lock (this.failedEnds)
                {
                    this.failedEnds.Add(end);
                }
            }
        }
    }

    private static void MarkTheStrategyFailure(List<PendingEnd> live)
    {
        foreach (PendingEnd end in live)
        {
            end.StrategyFailed = true;
        }
    }

    // With no report, this sends each outcome. With a report, this ends the items again and sends
    // nothing. The Task of each end that the first transaction published then fails with that
    // report.
    private void FlushOnce(
        IReadOnlyList<PendingEnd> ends,
        bool sends,
        Cell<TrackedQueue> trackedCell,
        MapAsyncDeliveryExceptionBase? report,
        object turn)
    {
        try
        {
            TransactionInternal.ApplyInNewTransaction(
                code: static (transaction, state) =>
                {
                    state.Self.PassTheTurn(state.Turn);

                    state.Self.FlushInTransaction(
                        transaction: transaction,
                        ends: state.Ends,
                        sends: state.Sends,
                        trackedCell: state.TrackedCell,
                        report: state.Report,
                        batch: null);

                    return UnitInternal.Value;
                },
                state: (Self: this, Ends: ends, Sends: sends, TrackedCell: trackedCell, Report: report, Turn: turn));
        }
        finally
        {
            this.PassTheTurn(turn);
        }
    }

    // Settles the items that one flush ended, when its transaction commits. This answers the Task of
    // each Execute call first, and then disposes each CancellationTokenSource.
    private static void Settle(List<PendingEnd> live, Action?[]? settlements)
    {
        if (settlements != null)
        {
            foreach (Action? settlement in settlements)
            {
                settlement?.Invoke();
            }
        }

        foreach (PendingEnd end in live)
        {
            end.Item.Cancellation.DisposeAtTheEnd();
        }
    }

    private void FlushInTransaction(
        TransactionInternal transaction,
        IReadOnlyList<PendingEnd> ends,
        bool sends,
        Cell<TrackedQueue> trackedCell,
        MapAsyncDeliveryExceptionBase? report,
        AsyncMapEndBatch? batch)
    {
        TrackedQueue queue = this.CurrentQueue(transaction: transaction, trackedBehavior: trackedCell);

        // An item ends one time. A cancellation ends a Queued item, and a promotion of that
        // same item ends it also, thus two paths can come to one item. An end for an item that
        // the queue no longer holds is the second path, and it stops here. Without this test,
        // the strategy gets a second end for an item that ended, and starts an item for it.
        List<PendingEnd> live = [];
        List<Entry> removals = [];

        // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
        for (int i = 0; i < ends.Count; i++)
        {
            if (queue.Find(ends[i].Item) is not { } entry)
            {
                continue;
            }

            // The end that a cancel by a strategy asks for. A Running item ends when its operation
            // ends, and a promotion in the transaction of the cancel makes the item Running. A
            // transaction that failed committed no cancel, and its item stays in the queue.
            if (ends[i].OnlyIfQueued
                && (entry.Status != AsyncItemStatus.Queued || !ends[i].Item.Cancellation.IsCancelCommitted))
            {
                continue;
            }

            // EndItem gets an item and not an entry, thus this reads the entry in the queue.
            ends[i].Entry = entry;
            live.Add(ends[i]);
            removals.Add(entry);
        }

        if (live.Count == 0)
        {
            return;
        }

        // The removals come first. Thus, the queue that the strategy reads, and the queue that
        // an Admit of this same transaction reads, hold no item that ends here. A loop from
        // the result stream to the input stream makes one transaction of the two calls. The
        // two must agree about what this pipeline holds.
        TrackedQueue tracked = queue.Remove(removals);

        IReadOnlyList<AsyncToStart<TStrategyInput>> next;
        bool publish;

        // EndItem read the record of the cancel before this transaction got the lock. A cancel on
        // a different thread can commit after that test and before this transaction. The record of
        // that cancel is there now, because the lock puts the two transactions in sequence. Thus,
        // the end goes to OnCanceled and publishes nothing, as a cancel that committed earlier does.
        // Before, the test of EndItem was the only one, and that end published its result.
        bool completes = sends && !live[0].Item.Cancellation.IsCancelCommitted;

        if (completes)
        {
            // One end, because EndItem gives an end that can send a call of its own. The
            // strategy reads how the operation ended and not its result, thus this call comes
            // before the construction of a result. See AsyncCompletion for what that gives:
            // the pipeline makes a result only for an item that it publishes.
            AsyncCompletionDecision<TStrategyInput> decision;

            try
            {
                decision =
                    this.stateManager.OnCompleted(
                        item: live[0].Item,
                        completion: live[0]
                            .Outcome.Match(
                                onSucceeded: static _ => AsyncCompletion.Succeeded(),
                                onFailed: AsyncCompletion.Failed,

                                // EndItem gives a canceled end to the other branch, thus this code
                                // is unreachable. AsyncCompletion has no Canceled value to give here.
                                onCanceled: static () =>
                                    throw new InvalidOperationException("A canceled end cannot come to OnCompleted.")),
                        tracked: tracked);
            }
            catch (Exception)
            {
                live[0].StrategyFailed = true;

                throw;
            }

            // A second end, which has a report, publishes nothing, whatever the strategy says.
            publish = report is null && decision.Publish;
            next = decision.Next;
        }
        else
        {
            AsyncQueuedItem<TStrategyInput>[] canceled =
                new AsyncQueuedItem<TStrategyInput>[live.Count];

            for (int i = 0; i < live.Count; i++)
            {
                canceled[i] = live[i].Item;
            }

            // A canceled item sends nothing, thus this method makes no publish decision. It
            // gives the items to start and no more.
            try
            {
                next =
                    this.stateManager.OnCanceled(
                        canceled: canceled,
                        tracked: tracked);
            }
            catch (Exception)
            {
                MarkTheStrategyFailure(live);

                throw;
            }

            publish = false;
        }

        // The answer of each Execute call, at the same index as `live`. These run when this
        // transaction commits, thus a transaction that fails answers no Task.
        Action?[]? settlements = null;

        for (int i = 0; i < live.Count; i++)
        {
            PendingEnd end = live[i];
            ExecuteCompletion<TResult>? completion = end.Completion;

            if (!publish)
            {
                // A cancellation says that no code wants this result, and a strategy that
                // does not publish says the same. Thus, Execute answers as a cancellation
                // answers. The remarks of AsyncCompletion give the same rule. An end that the
                // first transaction published is different: a listener stopped that outcome, and
                // the Task fails with the report that the errors get. An end whose strategy failed
                // in OnCompleted, or after it, is the same: the strategy made no decision, and
                // the outcome is lost.
                if (completion != null)
                {
                    (settlements ??= new Action?[live.Count])[i] =
                        report != null && (end.Published || (completes && end.StrategyFailed))
                            ? () => completion.TrySetException(report)
                            : completion.TrySetCanceled;
                }

                continue;
            }

            end.Published = true;

            // One send at the most reaches this code, because EndItem gives an end that sends
            // a call of its own. Thus, the send is in the transaction that removed the item,
            // and a graph that reads the queue and the result sees one instant.
            Action? settlement =
                end.Outcome.Match(
                    onSucceeded: operationResult =>
                        this.Publish(
                            end: end,
                            operationResult: operationResult,
                            completion: completion),
                    onFailed: e =>
                    {
                        end.SentError = MaybeInternal.Some(e);
                        this.SendError(input: end.Input, error: e);

                        return completion is null ? null : () => completion.TrySetException(e);
                    },

                    // A canceled end never publishes: OnCanceled makes no publish decision, thus
                    // the test above sends each one to the release of its Task.
                    onCanceled: static () =>
                        throw new InvalidOperationException("A canceled end cannot publish."));

            if (settlement != null)
            {
                (settlements ??= new Action?[live.Count])[i] = settlement;
            }
        }

        Entry[] promote;

        try
        {
            promote = ReadTheStartList(toStart: next, queue: tracked);
        }
        catch (Exception)
        {
            MarkTheStrategyFailure(live);

            throw;
        }

        tracked = tracked.Promote(promote);

        this.completedQueueAndOwner = (Queue: tracked, Owner: transaction);

        this.queueUpdatesStreamSink.SendImpl(tracked);

        // The removal of the entries and the disposal of their sources stay in one transaction.
        // A last action runs only at the commit. Before, the failure of a flush disposed the source of
        // an item in the queue. The cancellation at a disposal then threw.
        transaction.Last(() => Settle(live: live, settlements: settlements));

        for (int i = 0; i < next.Count; i++)
        {
            this.PromoteAndLaunch(
                transaction: transaction,
                toStart: next[i],
                value: promote[i].Value,
                trackedCell: trackedCell,
                batch: batch);
        }
    }

    /// <summary>
    ///     Makes the result of an item and sends it. This is the one code that calls
    ///     the function of a <see cref="MapAsyncResult{TResult}" />, and it runs in
    ///     the transaction that publishes. Thus, a result that holds a cell or a
    ///     stream comes into existence in that transaction, and that is the cause for
    ///     a constructor and not a value.
    ///     <para>
    ///         A throw from that function goes to the errors. The strategy saw this
    ///         item as Succeeded, because the operation did return, and this code then
    ///         publishes the error of the construction and not a result. A
    ///         cancellation that the function throws, with the token of this item
    ///         canceled, publishes nothing, as a cancellation always does.
    ///     </para>
    ///     <para>
    ///         The send operation is not in the try. A listener that throws is not a
    ///         failure of this operation, and an error stream that receives such a
    ///         throw hides its source.
    ///     </para>
    /// </summary>
    /// <returns>
    ///     The action that answers the Task of <paramref name="completion" />, or null
    ///     where there is no Task. The caller runs it when the transaction commits.
    /// </returns>
    private Action? Publish(
        PendingEnd end,
        MapAsyncResult<TResult> operationResult,
        ExecuteCompletion<TResult>? completion)
    {
        TResult result;

        try
        {
            result = operationResult.GetResult();
        }
        catch (OperationCanceledException) when (end.TokenToCheck is { IsCancellationRequested: true })
        {
            return completion is null ? null : completion.TrySetCanceled;
        }
        catch (Exception e)
        {
            end.SentError = MaybeInternal.Some(e);
            this.SendError(input: end.Input, error: e);

            return completion is null ? null : () => completion.TrySetException(e);
        }

        // The stream first, then the Task. The Task gives the same object that the results stream
        // gets, thus a caller of Execute and a listener of that stream see one result.
        this.resultsStreamSink.SendImpl(result);

        return completion?.PrepareResult(result);
    }

    // ---- The records of the tracked items. A strategy cannot read them. Entry and TrackedQueue are
    // internal, and not private, because a test compares the two paths of a removal. ----

    // The ends of one flush whose two transactions failed, with the report of the first failure.
    // Reports counts the failures of these ends that went to handleException.
    private sealed class FailedEnd(
        in IReadOnlyList<PendingEnd> ends,
        in bool sends,
        in Cell<TrackedQueue> trackedCell,
        in MapAsyncDeliveryExceptionBase report)
    {
        public IReadOnlyList<PendingEnd> Ends { get; } = ends;

        public bool Sends { get; } = sends;

        public Cell<TrackedQueue> TrackedCell { get; } = trackedCell;

        public MapAsyncDeliveryExceptionBase Report { get; } = report;

        public int Reports { get; set; } = 1;
    }

    // The first transaction of an end that waits in the line of AsyncMapPool. See AsyncMapEndBatch. The
    // transactions after a failure go into the line again, each with a turn of its own. See RunInATurn.
    private sealed class FlushInTheLine(
        in AsyncMapExecutionManager<TInput, TResult, TStrategyInput> manager,
        in IReadOnlyList<PendingEnd> ends,
        in bool sends,
        in Cell<TrackedQueue> trackedCell) : AsyncMapEndInTheLine
    {
        private readonly IReadOnlyList<PendingEnd> ends = ends;
        private readonly AsyncMapExecutionManager<TInput, TResult, TStrategyInput> manager = manager;
        private readonly bool sends = sends;
        private readonly Cell<TrackedQueue> trackedCell = trackedCell;
        private bool leftTheLine;

        public override void Run(TransactionInternal transaction, AsyncMapEndBatch? batch)
        {
            this.LeaveTheLine();

            // An end is a transaction of this pipeline, thus a kept end gets its retry after it. See
            // Keep.
            this.manager.TryFailedEndsAfterThisTransaction();

            this.manager.FlushInTransaction(
                transaction: transaction,
                ends: this.ends,
                sends: this.sends,
                trackedCell: this.trackedCell,
                report: null,
                batch: batch);
        }

        public override void Report(Exception failure) => this.manager.Report(failure);

        public override void Fail(Exception failure)
        {
            this.LeaveTheLine();
            this.manager.Recover(ends: this.ends, sends: this.sends, trackedCell: this.trackedCell, failure: failure);
        }

        private void LeaveTheLine()
        {
            if (this.leftTheLine)
            {
                return;
            }

            this.leftTheLine = true;
            Interlocked.Decrement(ref this.manager.turnsInTheLine);
        }
    }

    // The turn of an end that waits in the line of AsyncMapPool. HasTheLock is true after the end got
    // the transaction lock, or failed before that.
    private sealed class TurnInTheLine
    {
        public bool HasTheLock { get; set; }
    }

    // The canceled ends of one transaction, and the Flush of them after that transaction. See
    // EndItem. The object is the list. Thus, one allocation holds the list and the state of the
    // Flush.
    private sealed class PendingCancellations(
        in AsyncMapExecutionManager<TInput, TResult, TStrategyInput> manager,
        in TransactionInternal owner,
        in Cell<TrackedQueue> trackedCell) : List<PendingEnd>
    {
        private readonly AsyncMapExecutionManager<TInput, TResult, TStrategyInput> manager = manager;

        private readonly Cell<TrackedQueue> trackedCell = trackedCell;

        public TransactionInternal Owner { get; } = owner;

        // The field of the manager must not keep the list after the Flush takes it. An item of a
        // QueuePerGroup or a custom strategy holds its input value, and a pipeline can stay idle for a
        // long time. This runs after the release of the lock. Thus, a transaction of a different
        // thread can put its own list in the field before this runs. The exchange clears the field
        // only where it holds this object.
        public void Flush()
        {
            Interlocked.CompareExchange(
                location1: ref this.manager.pendingCancellations,
                value: null,
                comparand: this);

            this.manager.FlushOnTheTrampoline(ends: this, sends: false, trackedCell: this.trackedCell);
        }
    }

    // One item that ended, with what its operation gave and the token to test at the publish.
    private sealed class PendingEnd(
        in AsyncQueuedItem<TStrategyInput> item,
        in AsyncOutcome<MapAsyncResult<TResult>> outcome,
        in CancellationToken? tokenToCheck,
        in bool onlyIfQueued)
    {
        public AsyncQueuedItem<TStrategyInput> Item { get; } = item;

        // True for the end that a cancel of the item by a strategy asks for. That end applies only
        // while the item has the Queued status and the cancel committed. See EndIfQueued.
        public bool OnlyIfQueued { get; } = onlyIfQueued;

        public AsyncOutcome<MapAsyncResult<TResult>> Outcome { get; } = outcome;

        public CancellationToken? TokenToCheck { get; } = tokenToCheck;

        // The entry of this end, where the queue held that entry at the last flush. The flush writes
        // it. Recover and Keep read it after a transaction fails.
        public Entry? Entry { get; set; }

        public ExecuteCompletion<TResult>? Completion => this.Entry?.Completion;

        // The input of the item. Only a flush reads it, after it found the entry.
        public TInput Input =>
            this.Entry is { } entry
                ? entry.Value
                : throw new InvalidOperationException("The flush did not find the entry of this end.");

        // The exception that the flush of this end sent to the errors, where it sent one. The
        // flush writes it in its transaction. Recover reads it after that transaction fails, on the
        // same thread, and puts it in the report.
        public MaybeInternal<Exception> SentError { get; set; }

        // True when a flush published the outcome of this end. The second end reads it, because the
        // strategy can give a different decision on its second call. SwitchLatest does that.
        public bool Published { get; set; }

        // True when the strategy threw in a flush of this end, or gave a start list that the
        // pipeline refused. Recover reads it for the message of the report, and the second end
        // reads it for the answer of the Task.
        public bool StrategyFailed { get; set; }
    }

    // One value that this pipeline admits: the value, and the ExecuteCompletion of the Execute
    // call that gave it. Completion is null for a value from the source stream, which answers
    // through the results stream and the errors stream alone.
    //
    // A readonly struct, because the pipeline makes one of these for each value that it admits. The
    // type is private, thus no code can make a default instance of it. That is what made the
    // records that a strategy reads into sealed classes, and it does not apply here.
    private readonly struct Admission(in TInput value, in ExecuteCompletion<TResult>? completion)
    {
        public TInput Value { get; } = value;

        public ExecuteCompletion<TResult>? Completion { get; } = completion;
    }

    internal sealed class Entry(
        in TInput value,
        in AsyncTrackedItem<TStrategyInput> tracked,
        in ExecuteCompletion<TResult>? completion)
    {
        // The ExecuteCompletion of the Execute call that gave this value, and null for a value
        // from the source stream. Flush answers it at the end of this item.
        public ExecuteCompletion<TResult>? Completion { get; } = completion;

        // The initial TInput of this item. The item of the strategy holds the converted value.
        public TInput Value { get; } = value;

        // The item in the types of the strategy, with its status. This is what the queue that
        // Admit and OnCompleted read is made of, and the status lives here alone. The entry has no
        // item of its own in TInput: the id and the cancellation source come from this item, and
        // the value from Value. Before, a second item held the same three, and cost an object for
        // each admitted value.
        public AsyncTrackedItem<TStrategyInput> Tracked { get; } = tracked;

        public Guid Id => this.Tracked.Item.Id;

        // The key of this entry in the queue. See AsyncQueuedItem.Sequence.
        public long Sequence => this.Tracked.Item.Sequence;

        public AsyncItemCancellationSource Cancellation => this.Tracked.Item.Cancellation;

        public AsyncItemStatus Status => this.Tracked.Status;

        // The item as a caller of the pipeline sees it.
        public AsyncItem<TInput> ToItem() => new(value: this.Value, status: this.Status, id: this.Sequence);

        public Entry WithStatus(AsyncItemStatus status) =>
            new(
                value: this.Value,
                tracked: this.Tracked.WithStatus(status),
                completion: this.Completion);
    }

    // Marks an entry with the Running status. The tree of the queue counts these entries.
    private readonly struct RunningEntry : ISequenceMark<Entry>
    {
        public bool IsMarked(Entry value) => value.Status == AsyncItemStatus.Running;
    }

    /// <summary>
    ///     The queue of the pipeline: each entry that it tracks, in the sequence of
    ///     the admissions, with the index of the strategy. A strategy reads it with
    ///     no copy. It is immutable. Each edit gives a new queue, and the queue
    ///     before the edit stays as it was. Thus, a transaction that fails keeps the
    ///     queue from before it, as for each other value of a cell. A strategy, a
    ///     snapshot, and a cancellation can keep a queue that they got.
    /// </summary>
    /// <remarks>
    ///     A short queue is an array, and each edit copies it. A long queue is a tree
    ///     with the sequence number of the admission as the key. Thus, an admission,
    ///     an end, and a promotion copy one path of the tree, and not the full queue.
    ///     A removal of many entries walks the tree one time and builds a new tree.
    ///     The queue counts the Running entries, thus <see cref="HasRunning" /> does
    ///     not walk the queue. The index of the strategy exists only for a long
    ///     queue. A strategy walks a short queue.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    internal sealed class TrackedQueue : IAsyncTrackedQueue<TStrategyInput>
    {
        // A copy of a short array costs less than an edit of a tree, and a walk of a short queue
        // costs less than an edit of an index. Thus, the queue changes to a tree only above
        // TreeAbove entries, and back to an array only below ArrayBelow entries. The space
        // between the two limits stops a change between the array and the tree at each edit of a
        // queue near one limit. A change of these values needs a measurement at each length.
        private const int TreeAbove = 128;
        private const int ArrayBelow = 64;

        // A removal of more than Count / OnePassFraction entries from the tree walks the tree and
        // builds a new tree. A smaller removal copies one path for each entry. The value comes from
        // a measurement on .NET 10, with Queue and with eight groups, at 200 to 100,000 entries. Above
        // a quarter, the build allocates less memory than the copies at each length. From 1,000
        // entries, it also takes about the same time or less. Above an eighth, it allocated less, but
        // it took up to two times the time.
        private const int OnePassFraction = 4;

        // The entries of a short queue, in the sequence of their keys, or null for a long queue.
        private readonly Entry[]? array;

        // The entries of a long queue. A short queue has the empty tree.
        private readonly SequenceTree<Entry, RunningEntry> tree;

        // The empty index that the strategy made, or null. It calculates the key of each admitted
        // value, and it is the start of the index of a queue that becomes long.
        private readonly AsyncTrackedIndex<TStrategyInput>? emptyIndex;

        // The items of a long queue in an array, from the first read through the index. A custom
        // strategy that reads the list by its index then reads the array, and does not search the
        // tree for each position. The library strategies do not use the index, and an edit makes a
        // queue with no array. Two threads can make an array at the same time. CompareExchange
        // keeps the first.
        private AsyncTrackedItem<TStrategyInput>[]? items;

        private TrackedQueue(
            Entry[]? array,
            SequenceTree<Entry, RunningEntry> tree,
            int running,
            AsyncTrackedIndex<TStrategyInput>? emptyIndex,
            AsyncTrackedIndex<TStrategyInput>? index)
        {
            this.array = array;
            this.tree = tree;
            this.RunningCount = running;
            this.emptyIndex = emptyIndex;
            this.Index = index;
        }

        public AsyncTrackedIndex<TStrategyInput>? Index { get; }

        public int Count => this.array?.Length ?? this.tree.Count;

        public bool HasRunning => this.RunningCount > 0;

        public int RunningCount { get; }

        public AsyncTrackedItem<TStrategyInput>? FirstQueued
        {
            get
            {
                if (this.array == null)
                {
                    return this.tree.FindFirstUnmarked()?.Value.Tracked;
                }

                // ReSharper disable once LoopCanBeConvertedToQuery - Done for performance reasons.
                foreach (Entry entry in this.array)
                {
                    if (entry.Status != AsyncItemStatus.Running)
                    {
                        return entry.Tracked;
                    }
                }

                return null;
            }
        }

        public AsyncTrackedItem<TStrategyInput> this[int index] =>
            this.array is { } entries
                ? entries[index].Tracked
                : (Volatile.Read(ref this.items) ?? this.BuildItems())[index];

        public static TrackedQueue Empty(AsyncTrackedIndex<TStrategyInput>? index) =>
            new(array: [], tree: default, running: 0, emptyIndex: index, index: null);

        public IEnumerator<AsyncTrackedItem<TStrategyInput>> GetEnumerator()
        {
            if (this.array != null)
            {
                foreach (Entry entry in this.array)
                {
                    yield return entry.Tracked;
                }

                yield break;
            }

            foreach (Entry entry in this.tree)
            {
                yield return entry.Tracked;
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

        // The key of an admitted value, or null while the queue is short. See
        // AsyncQueuedItem.IndexKey. A short queue has no index, and the strategy calculates the key
        // of an item with no key again where it needs it. Thus, a short queue does not pay for a key.
        public object? KeyOf(TStrategyInput value) =>
            this.array is { Length: < TreeAbove } ? null : this.emptyIndex?.KeyOf(value);

        // Finds the entry of `item`. The key finds the entry, and the id shows that the entry is of
        // that item. An item of a different pipeline can have the same key.
        public Entry? Find(AsyncQueuedItem<TStrategyInput> item)
        {
            Entry? found =
                this.array is { } entries
                    ? PositionOf(entries: entries, sequence: item.Sequence) is var position and >= 0
                        ? entries[position]
                        : null
                    : this.tree.Find(item.Sequence)?.Value;

            return found != null && found.Id == item.Id ? found : null;
        }

        // Gives the queue with `entry` at its end. The admission gives each entry a higher key than
        // each key in the queue.
        public TrackedQueue Add(Entry entry)
        {
            int runningAfter = this.RunningCount + (entry.Status == AsyncItemStatus.Running ? 1 : 0);

            if (this.array == null)
            {
                return new TrackedQueue(
                    array: null,
                    tree: this.tree.Add(key: entry.Sequence, value: entry),
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: this.Index?.Add(entry.Tracked.Item));
            }

            if (this.array.Length < TreeAbove)
            {
                return new TrackedQueue(
                    array: [.. this.array, entry],
                    tree: default,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: null);
            }

            // The queue becomes a tree. One build makes the tree from the entries, which are in the
            // sequence of their keys, and one build makes the index. Before, the change added each entry
            // to the tree and to the index one at a time, and each add copied a path of each.
            Entry[] grown = [.. this.array, entry];

            return this.WithTree(
                tree: SequenceTree<Entry, RunningEntry>.FromSorted(values: grown, keyOf: static e => e.Sequence),
                runningAfter: runningAfter);
        }

        // Gives the queue without each entry in `removed`. An entry that the queue does not hold, or
        // that the list names two times, changes nothing.
        public TrackedQueue Remove(IReadOnlyList<Entry> removed) =>
            this.array != null
                ? this.RemoveFromArray(entries: this.array, removed: removed)
                : removed.Count > this.tree.Count / OnePassFraction
                    ? this.RemoveInOnePass(removed)
                    : this.RemoveEachFromTree(removed);

        // Gives the queue with each entry in `promoted` Running. An entry that the queue does not
        // hold, or that is Running, changes nothing. ReadTheStartList refuses each of these.
        public TrackedQueue Promote(IReadOnlyList<Entry> promoted)
        {
            if (promoted.Count == 0)
            {
                return this;
            }

            if (this.array != null)
            {
                return this.PromoteInArray(entries: this.array, promoted: promoted);
            }

            SequenceTree<Entry, RunningEntry> updated = this.tree;
            AsyncTrackedIndex<TStrategyInput>? index = this.Index;
            int runningAfter = this.RunningCount;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < promoted.Count; i++)
            {
                Entry entry = promoted[i];

                if (updated.Find(entry.Sequence)?.Value is not { } current
                    || current.Id != entry.Id
                    || current.Status == AsyncItemStatus.Running)
                {
                    continue;
                }

                updated = updated.SetValue(key: entry.Sequence, value: current.WithStatus(AsyncItemStatus.Running));
                index = index?.Promote(current.Tracked.Item);
                runningAfter++;
            }

            return new TrackedQueue(
                array: null,
                tree: updated,
                running: runningAfter,
                emptyIndex: this.emptyIndex,
                index: index);
        }

        // Each entry, in the sequence of the admissions. A cancellation reads this. The array of a
        // short queue does not change, thus this gives it with no copy.
        public Entry[] ToEntryArray() => this.array ?? this.tree.ToArray();

        // Each entry that `match` accepts, in the sequence of the admissions.
        public Entry[] FindAll(Predicate<Entry> match)
        {
            if (this.array != null)
            {
                return Array.FindAll(array: this.array, match: match);
            }

            List<Entry> found = [];

            foreach (Entry entry in this.tree)
            {
                if (match(entry))
                {
                    found.Add(entry);
                }
            }

            return [.. found];
        }

        // The items of ItemsCell, in the sequence of the admissions.
        public AsyncItem<TInput>[] ToItems()
        {
            if (this.array != null)
            {
                return Array.ConvertAll(
                    array: this.array,
                    converter: static e => e.ToItem());
            }

            AsyncItem<TInput>[] built = new AsyncItem<TInput>[this.tree.Count];
            int i = 0;

            foreach (Entry entry in this.tree)
            {
                built[i++] = entry.ToItem();
            }

            return built;
        }

        // The position of the entry with this key in an array in the sequence of the keys, or -1.
        // ReSharper disable once SuggestBaseTypeForParameter - Done for performance reasons.
        private static int PositionOf(Entry[] entries, long sequence)
        {
            int low = 0;
            int high = entries.Length - 1;

            while (low <= high)
            {
                int middle = low + ((high - low) >> 1);
                long key = entries[middle].Sequence;

                if (key == sequence)
                {
                    return middle;
                }

                if (key < sequence)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return -1;
        }

        private TrackedQueue RemoveFromArray(Entry[] entries, IReadOnlyList<Entry> removed)
        {
            // Most ends remove one entry. That case needs no list of positions and no sort.
            if (removed.Count == 1)
            {
                int only = PositionOf(entries: entries, sequence: removed[0].Sequence);

                if (only < 0 || entries[only].Id != removed[0].Id)
                {
                    return this;
                }

                Entry[] rest = new Entry[entries.Length - 1];
                Array.Copy(sourceArray: entries, destinationArray: rest, length: only);

                Array.Copy(
                    sourceArray: entries,
                    sourceIndex: only + 1,
                    destinationArray: rest,
                    destinationIndex: only,
                    length: rest.Length - only);

                return new TrackedQueue(
                    array: rest,
                    tree: default,
                    running: this.RunningCount - (entries[only].Status == AsyncItemStatus.Running ? 1 : 0),
                    emptyIndex: this.emptyIndex,
                    index: null);
            }

            int[] positions = new int[removed.Count];
            int count = 0;
            int runningAfter = this.RunningCount;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < removed.Count; i++)
            {
                int position = PositionOf(entries: entries, sequence: removed[i].Sequence);

                if (position < 0
                    || entries[position].Id != removed[i].Id
                    || Array.IndexOf(array: positions, value: position, startIndex: 0, count: count) >= 0)
                {
                    continue;
                }

                positions[count++] = position;

                if (entries[position].Status == AsyncItemStatus.Running)
                {
                    runningAfter--;
                }
            }

            if (count == 0)
            {
                return this;
            }

            Array.Sort(array: positions, index: 0, length: count);

            Entry[] kept = new Entry[entries.Length - count];
            int from = 0;
            int to = 0;

            for (int i = 0; i < count; i++)
            {
                int length = positions[i] - from;

                Array.Copy(
                    sourceArray: entries,
                    sourceIndex: from,
                    destinationArray: kept,
                    destinationIndex: to,
                    length: length);

                to += length;
                from = positions[i] + 1;
            }

            Array.Copy(
                sourceArray: entries,
                sourceIndex: from,
                destinationArray: kept,
                destinationIndex: to,
                length: entries.Length - from);

            return new TrackedQueue(
                array: kept,
                tree: default,
                running: runningAfter,
                emptyIndex: this.emptyIndex,
                index: null);
        }

        // Removes each entry from the tree and from the index. Each removal copies one path. A test
        // compares this with RemoveInOnePass, thus it is not private.
        internal TrackedQueue RemoveEachFromTree(IReadOnlyList<Entry> removed)
        {
            SequenceTree<Entry, RunningEntry> kept = this.tree;
            AsyncTrackedIndex<TStrategyInput>? index = this.Index;
            int runningAfter = this.RunningCount;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < removed.Count; i++)
            {
                Entry entry = removed[i];

                if (kept.Find(entry.Sequence)?.Value is not { } current || current.Id != entry.Id)
                {
                    continue;
                }

                kept = kept.Remove(entry.Sequence);
                index = index?.Remove(item: current.Tracked.Item, status: current.Status);

                if (current.Status == AsyncItemStatus.Running)
                {
                    runningAfter--;
                }
            }

            return kept.Count < ArrayBelow
                ? new TrackedQueue(
                    array: kept.ToArray(),
                    tree: default,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: null)
                : new TrackedQueue(
                    array: null,
                    tree: kept,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: index);
        }

        // Walks the tree, and builds the queue and the index from the entries that it keeps. The cost
        // is linear in the length of the queue, and not in the count of the removals. A test compares
        // this with RemoveEachFromTree, thus it is not private.
        internal TrackedQueue RemoveInOnePass(IReadOnlyList<Entry> removed)
        {
            IReadOnlyList<Entry> sorted = InSequence(removed);

            // The first walk counts. Thus, the second walk knows the length of the result, and the
            // build makes a tree of that length with no array between.
            KeptEntries counted = new(tree: this.tree, removed: sorted);
            int count = counted.CountTheRest();

            if (count == this.tree.Count)
            {
                return this;
            }

            int runningAfter = this.RunningCount - counted.RemovedRunning;
            KeptEntries kept = new(tree: this.tree, removed: sorted);

            if (count < ArrayBelow)
            {
                Entry[] entries = new Entry[count];

                for (int i = 0; i < count; i++)
                {
                    entries[i] = kept.Next(out _);
                }

                return new TrackedQueue(
                    array: entries,
                    tree: default,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: null);
            }

            return this.WithTree(
                tree: SequenceTree<Entry, RunningEntry>.FromSorted(count: count, source: ref kept),
                runningAfter: runningAfter);
        }

        // The queue of a tree that a build made, with the index that one build of the index makes. The
        // index reads the items of the queue, thus the queue with no index comes first.
        private TrackedQueue WithTree(SequenceTree<Entry, RunningEntry> tree, int runningAfter)
        {
            TrackedQueue withoutIndex =
                new(
                    array: null,
                    tree: tree,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: null);

            return this.emptyIndex == null
                ? withoutIndex
                : new TrackedQueue(
                    array: null,
                    tree: tree,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: this.emptyIndex.Rebuild(withoutIndex));
        }

        // The removals in the sequence of their keys. The cancellations give them in that sequence,
        // thus most calls make no copy.
        private static IReadOnlyList<Entry> InSequence(IReadOnlyList<Entry> removed)
        {
            for (int i = 1; i < removed.Count; i++)
            {
                if (removed[i].Sequence < removed[i - 1].Sequence)
                {
                    Entry[] sorted = [.. removed];
                    Array.Sort(keys: Array.ConvertAll(array: sorted, converter: static e => e.Sequence), items: sorted);

                    return sorted;
                }
            }

            return removed;
        }

        private TrackedQueue PromoteInArray(Entry[] entries, IReadOnlyList<Entry> promoted)
        {
            Entry[]? updated = null;
            int runningAfter = this.RunningCount;

            // ReSharper disable once ForCanBeConvertedToForeach - Done for performance reasons.
            for (int i = 0; i < promoted.Count; i++)
            {
                int position = PositionOf(entries: entries, sequence: promoted[i].Sequence);

                if (position < 0)
                {
                    continue;
                }

                Entry current = (updated ?? entries)[position];

                if (current.Id != promoted[i].Id || current.Status == AsyncItemStatus.Running)
                {
                    continue;
                }

                updated ??= [.. entries];
                updated[position] = current.WithStatus(AsyncItemStatus.Running);
                runningAfter++;
            }

            return updated == null
                ? this
                : new TrackedQueue(
                    array: updated,
                    tree: default,
                    running: runningAfter,
                    emptyIndex: this.emptyIndex,
                    index: null);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private AsyncTrackedItem<TStrategyInput>[] BuildItems()
        {
            AsyncTrackedItem<TStrategyInput>[] built = new AsyncTrackedItem<TStrategyInput>[this.tree.Count];
            int i = 0;

            foreach (Entry entry in this.tree)
            {
                built[i++] = entry.Tracked;
            }

            return Interlocked.CompareExchange(location1: ref this.items, value: built, comparand: null) ?? built;
        }

        // The entries of a tree that a list of removals does not hold, in the sequence of the keys.
        // The list is in the same sequence, thus one walk of each finds the removed entries. An
        // entry of the list that the tree does not hold, or that the list holds two times, removes
        // nothing more, as in RemoveEachFromTree.
        private struct KeptEntries(in SequenceTree<Entry, RunningEntry> tree, in IReadOnlyList<Entry> removed)
            : ISequenceSource<Entry>
        {
            private readonly IReadOnlyList<Entry> removed = removed;
            private SequenceTree<Entry, RunningEntry>.Enumerator entries = tree.GetEnumerator();

            // The position in `removed` of the first removal that the walk did not pass.
            private int next;

            // The count of the removed entries with the Running status that the walk passed.
            public int RemovedRunning { get; private set; }

            public Entry Next(out long key)
            {
                while (this.entries.MoveNext())
                {
                    Entry entry = this.entries.Current;
                    key = this.entries.CurrentKey;

                    if (!this.Removes(entry: entry, key: key))
                    {
                        return entry;
                    }

                    this.CountTheRemoval(entry);
                }

                throw new InvalidOperationException("The source has no more values.");
            }

            // Walks to the end, and gives the count of the entries that it keeps.
            public int CountTheRest()
            {
                int count = 0;

                while (this.entries.MoveNext())
                {
                    Entry entry = this.entries.Current;

                    if (this.Removes(entry: entry, key: this.entries.CurrentKey))
                    {
                        this.CountTheRemoval(entry);
                    }
                    else
                    {
                        count++;
                    }
                }

                return count;
            }

            private void CountTheRemoval(Entry entry)
            {
                if (entry.Status == AsyncItemStatus.Running)
                {
                    this.RemovedRunning++;
                }
            }

            // True when the list holds `entry`. A removal usually is the same object as the entry of
            // the tree, thus the test of the reference comes first. It also reads no key.
            private bool Removes(Entry entry, long key)
            {
                while (this.next < this.removed.Count)
                {
                    Entry candidate = this.removed[this.next];

                    if (ReferenceEquals(objA: candidate, objB: entry))
                    {
                        this.next++;

                        return true;
                    }

                    long candidateKey = candidate.Sequence;

                    if (candidateKey > key)
                    {
                        return false;
                    }

                    this.next++;

                    if (candidateKey == key && candidate.Id == entry.Id)
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }

    /// <summary>
    ///     The queue of the pipeline, as a caller reads it through ItemsCell. It holds
    ///     the queue that the tracked cell has now, until the first build of the
    ///     items. Then it releases the queue. Thus, a snapshot that a caller keeps
    ///     after a read holds only its items, and not the entries, with their
    ///     cancellation sources and completions. See
    ///     <see cref="AsyncItemsSnapshot{TInput}" />.
    /// </summary>
    /// <remarks>
    ///     The queue is immutable, as <see cref="TrackedQueue" /> gives. Thus, a
    ///     snapshot that a caller got earlier keeps its contents after a subsequent
    ///     update.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ItemsView(in TrackedQueue queue) : AsyncItemsSnapshot<TInput>
    {
        // The queue, until the first build. The build sets the items first and then releases
        // this. A reader that finds null here must then find the items. Thus, each read of this
        // field must come before the read of the items after it. The field is volatile because
        // each access needs that order. A plain access with no Volatile.Read does not keep it.
        // The items of the base class have plain reads on the fast path, thus they stay a plain
        // field.
        private volatile TrackedQueue? queue = queue;

        private protected override int? CountOfTheSource() => this.queue?.Count;

        private protected override AsyncItem<TInput>[]? MakeItems() => this.queue?.ToItems();

        private protected override void ReleaseTheSource() => this.queue = null;
    }
}
