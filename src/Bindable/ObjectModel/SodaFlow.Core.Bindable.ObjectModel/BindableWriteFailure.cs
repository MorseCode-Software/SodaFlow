using System;
using JetBrains.Annotations;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     A write from the view that the graph did not complete, because the graph
///     threw. A factory that has a handler for writes that failed gives this to
///     that handler, on the binding thread.
/// </summary>
/// <remarks>
///     <para>
///         When the handler gets this, the graph stopped the transaction of the write.
///         Thus, the graph keeps the state of the last transaction that committed.
///         The bindable value shows the value of its cell again, because it posts
///         its refresh before this.
///     </para>
///     <para>
///         Only a throw from the graph during a write from the view comes here. A
///         throw from a handler of <c>PropertyChanged</c> or
///         <c>CanExecuteChanged</c> goes to the binding thread as usual. A write in
///         an open transaction does not come here either, because its throw goes
///         to the code that opened the transaction.
///     </para>
/// </remarks>
[PublicAPI]
public sealed class BindableWriteFailure
{
    /// <summary>Creates a record of a write that failed.</summary>
    /// <param name="exception">The exception that the graph threw.</param>
    /// <param name="value">The value that the view wrote.</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception" /> is null.</exception>
    public BindableWriteFailure(Exception exception, object? value)
    {
        this.Exception = exception ?? throw new ArgumentNullException(nameof(exception));
        this.Value = value;
    }

    /// <summary>The exception that the graph threw.</summary>
    public Exception Exception { get; }

    /// <summary>
    ///     The value that the view wrote, as an object. A factory makes bindable
    ///     values of each type, thus its handler gets each type here. A null is a
    ///     value that the view wrote.
    /// </summary>
    public object? Value { get; }
}
