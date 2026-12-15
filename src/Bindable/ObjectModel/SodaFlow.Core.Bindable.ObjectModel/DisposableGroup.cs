using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using JetBrains.Annotations;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>
///     The objects that a view model must dispose, in one object that disposes all of
///     them. A view model adds each bindable as it builds it, and disposes the group in
///     its own <c>Dispose</c>.
/// </summary>
/// <remarks>
///     <para>
///         The group takes each <see cref="IDisposable" /> of a reference type: a
///         bindable, a projection of a collection, a listener. A struct such as a
///         <see cref="System.Threading.CancellationTokenRegistration" /> goes in as
///         <c>Add&lt;IDisposable&gt;(registration)</c>. <see cref="Add{T}" /> gives back
///         the object that it takes. Thus, one line builds a bindable, adds it, and
///         stores it.
///     </para>
///     <para>
///         <see cref="Dispose" /> disposes each object in the sequence that the group
///         took them, one time. A second call does nothing. If the group takes an
///         object after its disposal, it disposes that object at once. Thus, an
///         object that arrives late, such as from a callback during the disposal,
///         does not leak.
///     </para>
///     <para>
///         An object whose disposal throws does not stop the objects after it. After the
///         last one, the exception comes out of <see cref="Dispose" />. Two or more come
///         out together in an <see cref="AggregateException" />, in the sequence of the
///         objects.
///     </para>
///     <para>
///         <see cref="Add{T}" /> and <see cref="Dispose" /> can run on different threads.
///         A disposal that adds to the group does not wait.
///     </para>
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The type documents its own disposal.
public sealed class DisposableGroup : IDisposable
{
    // The group holds this lock only to take the list. It disposes no object while it holds the
    // lock. The rule for a disposal that throws is the rule of the binding scheduler of this
    // package and of the disposal of a projection.
    private readonly object gate = new();

    /// <summary>The objects to dispose, or null after the disposal.</summary>
    private List<IDisposable>? items = [];

    /// <summary>Adds an object that the group then disposes.</summary>
    /// <param name="item">The object to dispose with the group.</param>
    /// <typeparam name="T">
    ///     The type of the object, which the group gives back. A class, thus the
    ///     group disposes the object that it took and not a copy of it.
    /// </typeparam>
    /// <returns><paramref name="item" />, thus a caller can store it in the same line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="item" /> is null.</exception>
    public T Add<T>(T item)
        where T : class, IDisposable
    {
        ThrowHelper.ThrowIfNull(argument: item, paramName: nameof(item));

        lock (this.gate)
        {
            if (this.items is { } list)
            {
                list.Add(item);

                return item;
            }
        }

        item.Dispose();

        return item;
    }

    /// <summary>
    ///     Disposes each object that the group took, in that sequence. A second call does
    ///     nothing.
    /// </summary>
    /// <exception cref="AggregateException">The disposal of two or more objects threw.</exception>
    // ReSharper disable once InheritdocConsiderUsage - This states the sequence and the throws.
    public void Dispose()
    {
        List<IDisposable>? taken;

        lock (this.gate)
        {
            taken = this.items;
            this.items = null;
        }

        if (taken is null)
        {
            return;
        }

        List<Exception>? failures = null;

        foreach (IDisposable item in taken)
        {
            try
            {
                item.Dispose();
            }
            catch (Exception e)
            {
                (failures ??= []).Add(e);
            }
        }

        if (failures is null)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException(failures);
    }
}
