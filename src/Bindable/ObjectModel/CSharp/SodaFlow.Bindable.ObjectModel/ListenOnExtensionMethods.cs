using System;
using JetBrains.Annotations;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     Listens to a stream or a cell, and runs the handler on the binding thread,
///     out of the transaction.
/// </summary>
/// <remarks>
///     These are the forms of <c>ListenOn</c> of SodaFlow that use the
///     <see cref="IBindingScheduler" /> of a <see cref="BindableFactory" />. Its
///     <see cref="IBindingScheduler.Post" /> is the post function. The schedulers
///     of this package, and a dispatcher, run the handler with no transaction
///     open, in the sequence of the transactions. Thus, the handler can send to a
///     sink. A value of a transaction that fails does not get to the scheduler.
/// </remarks>
[PublicAPI]
public static class ListenOnExtensionMethods
{
    /// <summary>
    ///     Listens to a stream, and gives each value to the handler through the
    ///     scheduler.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="scheduler">The scheduler that runs the handler.</param>
    /// <param name="handler">The handler to run with each value.</param>
    /// <returns>
    ///     An <see cref="IListener" />. Keep it for as long as the handler must run.
    ///     A call to its <see cref="IDisposable.Dispose" /> stops the listener.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" />, <paramref name="scheduler" />, or
    ///     <paramref name="handler" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         After <see cref="IDisposable.Dispose" /> returns on the thread of the
    ///         scheduler, the handler does not run again. A value in the queue at
    ///         that time does not get to the handler.
    ///     </para>
    ///     <para>
    ///         The listener keeps the stream and the graph behind it in memory, as
    ///         <c>Listen</c> does. Only the caller keeps the listener in memory.
    ///     </para>
    ///     <para>
    ///         A throw from the handler comes out of the action of the scheduler, as
    ///         a throw from a post to a dispatcher does.
    ///     </para>
    /// </remarks>
    public static IListener ListenOn<T>(this Stream<T> stream, IBindingScheduler scheduler, Action<T> handler)
    {
        // The method group of a null scheduler throws before ListenOn can check it. Thus, this checks it first.
        ThrowHelper.ThrowIfNull(argument: scheduler, paramName: nameof(scheduler));

        return stream.ListenOn(post: scheduler.Post, handler: handler);
    }

    /// <summary>
    ///     Listens to a cell, and gives the current value and each update to the
    ///     handler through the scheduler.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="cell">The cell.</param>
    /// <param name="scheduler">The scheduler that runs the handler.</param>
    /// <param name="handler">The handler to run with each value.</param>
    /// <returns>
    ///     An <see cref="IListener" />. Keep it for as long as the handler must run.
    ///     A call to its <see cref="IDisposable.Dispose" /> stops the listener.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="cell" />, <paramref name="scheduler" />, or
    ///     <paramref name="handler" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         The current value goes to the scheduler in the transaction of this
    ///         call, as <c>Listen</c> gives it. Thus, the handler gets it first, and
    ///         then each update.
    ///     </para>
    ///     <para>
    ///         After <see cref="IDisposable.Dispose" /> returns on the thread of the
    ///         scheduler, the handler does not run again. A value in the queue at
    ///         that time does not get to the handler.
    ///     </para>
    ///     <para>
    ///         The listener keeps the cell and the graph behind it in memory, as
    ///         <c>Listen</c> does. Only the caller keeps the listener in memory.
    ///     </para>
    ///     <para>
    ///         A throw from the handler comes out of the action of the scheduler, as
    ///         a throw from a post to a dispatcher does.
    ///     </para>
    /// </remarks>
    public static IListener ListenOn<T>(this Cell<T> cell, IBindingScheduler scheduler, Action<T> handler)
    {
        // The method group of a null scheduler throws before ListenOn can check it. Thus, this checks it first.
        ThrowHelper.ThrowIfNull(argument: scheduler, paramName: nameof(scheduler));

        return cell.ListenOn(post: scheduler.Post, handler: handler);
    }
}
