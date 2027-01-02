using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Empty listeners, and combinators for treating some listeners as one.
/// </summary>
/// <remarks>
///     Each composite here keeps each listener that made it, and stops each of
///     them. Thus, one handle keeps some subscriptions, and releases them with a
///     part of the graph.
/// </remarks>
[PublicAPI]
public static class Listener
{
    /// <summary>
    ///     A listener which is not listening to anything, and whose
    ///     <see cref="System.IDisposable.Dispose" /> does nothing.
    /// </summary>
    /// <remarks>
    ///     Useful as the identity for <see cref="Append" />, and as the result of a
    ///     code path which has nothing to unsubscribe.
    /// </remarks>
    public static readonly IListener Empty = ListenerInternal.EmptyImpl;

    /// <summary>
    ///     Combines some listeners into one which stops all of them.
    /// </summary>
    /// <param name="listeners">The listeners to put together.</param>
    /// <returns>
    ///     A listener whose <see cref="System.IDisposable.Dispose" /> stops each listener
    ///     in <paramref name="listeners" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="listeners" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="listeners" /> contains null.
    /// </exception>
    /// <remarks>
    ///     This code reads the list at the construction of the composite. A subsequent
    ///     change to the list has no effect.
    /// </remarks>
    public static IListener CreateComposite(IReadOnlyList<IListener> listeners) =>
        CreateComposite((IEnumerable<IListener>)listeners);

    /// <summary>
    ///     Combines some listeners into one which stops all of them.
    /// </summary>
    /// <param name="listeners">The listeners to put together.</param>
    /// <returns>
    ///     A listener whose <see cref="System.IDisposable.Dispose" /> stops each listener
    ///     in <paramref name="listeners" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="listeners" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="listeners" /> contains null.
    /// </exception>
    /// <remarks>
    ///     This code reads the sequence one time, at the construction of the composite.
    ///     A subsequent change to the sequence has no effect.
    /// </remarks>
    public static IListener CreateComposite(IEnumerable<IListener> listeners)
    {
        ThrowHelper.ThrowIfNull(argument: listeners, paramName: nameof(listeners));

        // The composite gets a copy. Thus, a change to the sequence after the call does not change the
        // composite, and a null cannot enter after the check. The copy is the one read of the sequence.
        IListener[] copy = [.. listeners];
        Elements.ThrowIfAnyNull(items: copy, paramName: nameof(listeners));

        return ListenerInternal.CreateCompositeImpl(copy);
    }

    /// <summary>
    ///     Combines two listeners into one which stops the two.
    /// </summary>
    /// <param name="listener1">The first listener.</param>
    /// <param name="listener2">The second listener.</param>
    /// <returns>A listener which stops the two given listeners.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="listener1" /> or <paramref name="listener2" /> is null.
    /// </exception>
    /// <remarks>
    ///     A convenience over <see cref="CreateComposite(IReadOnlyList{IListener})" /> for two listeners.
    /// </remarks>
    public static IListener Append(IListener listener1, IListener listener2)
    {
        ThrowHelper.ThrowIfNull(argument: listener1, paramName: nameof(listener1));
        ThrowHelper.ThrowIfNull(argument: listener2, paramName: nameof(listener2));

        return CreateComposite([listener1, listener2]);
    }
}
