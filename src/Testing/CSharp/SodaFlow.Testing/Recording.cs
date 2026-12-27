using System;
using System.Collections;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow.Testing;

/// <summary>
///     The values of a stream or a cell, in the order that they came, from
///     <see cref="RecordExtensions.Record{T}(Stream{T})" /> or
///     <see cref="RecordExtensions.Record{T}(Cell{T})" />.
/// </summary>
/// <typeparam name="T">The type of the values.</typeparam>
/// <remarks>
///     <para>
///         The recording holds its listener. Thus, the recording continues while
///         the test keeps the recording, and the test has no listener to keep. A
///         disposal stops the recording. The values that came before it stay.
///     </para>
///     <para>
///         The list is the values at the time of the read. A read can occur on a
///         different thread from the values, and an enumeration reads a copy.
///     </para>
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public sealed class Recording<T> : IReadOnlyList<T>, IDisposable
{
    private readonly IListener listener;

    // Code that holds the lock on this list uses it.
    private readonly List<T> values = [];

    private bool isDisposed;

    // The listen comes in the constructor. The listen of a cell gives the current value before it
    // returns, thus Add can run before the field holds the listener.
    internal Recording(Func<Action<T>, IListener> listen) => this.listener = listen(this.Add);

    /// <inheritdoc />
    public int Count
    {
        get
        {
            lock (this.values)
            {
                return this.values.Count;
            }
        }
    }

    /// <inheritdoc />
    public T this[int index]
    {
        get
        {
            lock (this.values)
            {
                return this.values[index];
            }
        }
    }

    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)this.Copy()).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

    /// <summary>
    ///     Gives the values that came, and removes them from the recording.
    /// </summary>
    /// <returns>The values that came after the last call, in their order.</returns>
    /// <remarks>
    ///     A test that reads in steps calls this at each step. The values of the
    ///     step then do not include the values of an earlier step.
    /// </remarks>
    public IReadOnlyList<T> TakeAll()
    {
        lock (this.values)
        {
            T[] taken = [.. this.values];
            this.values.Clear();

            return taken;
        }
    }

    /// <summary>
    ///     Stops the recording. The values that came before stay.
    /// </summary>
    /// <remarks>A second call does nothing.</remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public void Dispose()
    {
        lock (this.values)
        {
            this.isDisposed = true;
        }

        this.listener.Dispose();
    }

    private T[] Copy()
    {
        lock (this.values)
        {
            return [.. this.values];
        }
    }

    // A value can come on a different thread from the disposal. The flag stops it after the disposal.
    private void Add(T value)
    {
        lock (this.values)
        {
            if (!this.isDisposed)
            {
                this.values.Add(value);
            }
        }
    }
}
