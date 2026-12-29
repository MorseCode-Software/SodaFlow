using System.Collections;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The values that a <see cref="MultipleSelection{T}" /> has at one time. It does
///     not change.
/// </summary>
/// <typeparam name="T">The type of the selected values.</typeparam>
/// <remarks>
///     The values come in no given sequence. For the selected items of a reactive
///     collection in the sequence of the collection, use <c>Selected</c> of the
///     collections package.
/// </remarks>
// This is a class and not an interface, as the other values of the library are. IReadOnlyCollection has no Contains,
// and IReadOnlySet is not in each target.
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage - The summary says what these values are, which the interface does not.
public abstract class SelectedValues<T> : IReadOnlyCollection<T>
    where T : notnull
{
    // Each implementation is in this library, and one is in the collections package. NuGet can put a later minor of this
    // package under it. Thus, a member that this class gets after its first release must have a body. The type of the
    // other package does not load with an abstract member that it does not implement.
    internal SelectedValues()
    {
    }

    /// <inheritdoc />
    public abstract int Count { get; }

    /// <summary>True when a value is selected.</summary>
    /// <param name="value">The value.</param>
    /// <returns>True when the selection has the value.</returns>
    public abstract bool Contains(T value);

    /// <inheritdoc />
    public abstract IEnumerator<T> GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
}
