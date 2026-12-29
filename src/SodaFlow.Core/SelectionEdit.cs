using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>What one step of a <see cref="SelectionEdit{T}" /> does with its values.</summary>
internal enum SelectionStepKind
{
    /// <summary>Each value enters the selection.</summary>
    Select,

    /// <summary>Each value leaves the selection.</summary>
    Deselect,

    /// <summary>Each value that is selected leaves, and each other value enters.</summary>
    Toggle,

    /// <summary>The selection becomes these values.</summary>
    Replace,

    /// <summary>The selection becomes each value that a user can select.</summary>
    SelectAll
}

/// <summary>
///     A request to change a <see cref="MultipleSelection{T}" />.
/// </summary>
/// <typeparam name="T">
///     The type of the selected values. For a selection in a reactive collection,
///     it is the type of the keys.
/// </typeparam>
/// <remarks>
///     <para>
///         A value that the selection cannot have, such as the key of an item that the
///         collection does not have, does nothing. The other values of the request
///         apply. The list or the collection after the transaction decides this.
///     </para>
///     <para>
///         More than one request can come in one transaction. They then apply one after
///         the other. See <see cref="Then" />.
///     </para>
/// </remarks>
[PublicAPI]
public sealed class SelectionEdit<T>
    where T : notnull
{
    private static readonly SelectionEdit<T> ClearRequest = new(kind: SelectionStepKind.Replace, values: []);

    private static readonly SelectionEdit<T> SelectAllRequest = new(kind: SelectionStepKind.SelectAll, values: []);

    /// <summary>The steps in their sequence, or null for a request with one step.</summary>
    private readonly SelectionEdit<T>[]? steps;

    private SelectionEdit(SelectionStepKind kind, T[] values)
    {
        this.Kind = kind;
        this.Values = values;
    }

    private SelectionEdit(SelectionEdit<T>[] steps)
    {
        this.steps = steps;
        this.Values = [];
    }

    /// <summary>What a request with one step does.</summary>
    internal SelectionStepKind Kind { get; }

    /// <summary>The number of steps, which is 1 for each request that is not a result of <see cref="Then" />.</summary>
    internal int StepCount => this.steps?.Length ?? 1;

    /// <summary>The values of a request with one step.</summary>
    internal T[] Values { get; }

    /// <summary>Makes a request that adds values to the selection.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="values" /> is null.
    /// </exception>
    public static SelectionEdit<T> Select(params T[] values) =>
        FromValues(kind: SelectionStepKind.Select, values: values);

    /// <inheritdoc cref="Select(T[])" />
    public static SelectionEdit<T> Select(IEnumerable<T> values) =>
        FromValues(kind: SelectionStepKind.Select, values: values);

    /// <summary>Makes a request that removes values from the selection.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="values" /> is null.
    /// </exception>
    public static SelectionEdit<T> Deselect(params T[] values) =>
        FromValues(kind: SelectionStepKind.Deselect, values: values);

    /// <inheritdoc cref="Deselect(T[])" />
    public static SelectionEdit<T> Deselect(IEnumerable<T> values) =>
        FromValues(kind: SelectionStepKind.Deselect, values: values);

    /// <summary>
    ///     Makes a request that removes each value that is selected, and adds each
    ///     other value.
    /// </summary>
    /// <param name="values">
    ///     The values. A value that is here two times changes two times.
    /// </param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="values" /> is null.
    /// </exception>
    public static SelectionEdit<T> Toggle(params T[] values) =>
        FromValues(kind: SelectionStepKind.Toggle, values: values);

    /// <inheritdoc cref="Toggle(T[])" />
    public static SelectionEdit<T> Toggle(IEnumerable<T> values) =>
        FromValues(kind: SelectionStepKind.Toggle, values: values);

    /// <summary>Makes a request that selects these values and no other value.</summary>
    /// <param name="values">The values.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="values" /> is null.
    /// </exception>
    public static SelectionEdit<T> Replace(params T[] values) =>
        FromValues(kind: SelectionStepKind.Replace, values: values);

    /// <inheritdoc cref="Replace(T[])" />
    public static SelectionEdit<T> Replace(IEnumerable<T> values) =>
        FromValues(kind: SelectionStepKind.Replace, values: values);

    /// <summary>Makes a request that removes each value from the selection.</summary>
    /// <returns>The request.</returns>
    public static SelectionEdit<T> Clear() => ClearRequest;

    /// <summary>
    ///     Makes a request that selects each value of the list or the collection that
    ///     the selection is in, as it is after the transaction.
    /// </summary>
    /// <returns>The request.</returns>
    public static SelectionEdit<T> SelectAll() => SelectAllRequest;

    /// <summary>Makes one request from this request and a second one that applies after it.</summary>
    /// <param name="next">The second request.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="next" /> is null.
    /// </exception>
    public SelectionEdit<T> Then(SelectionEdit<T> next)
    {
        ThrowHelper.ThrowIfNull(argument: next, paramName: nameof(next));

        return new SelectionEdit<T>(steps: [.. this.Steps(), .. next.Steps()]);
    }

    /// <summary>One step of this request. A request with one step is its own step.</summary>
    internal SelectionEdit<T> Step(int index) => this.steps?[index] ?? this;

    // The copy keeps the request as it was made. A caller can change its array or its list after the call.
    private static SelectionEdit<T> FromValues(SelectionStepKind kind, IEnumerable<T> values)
    {
        ThrowHelper.ThrowIfNull(argument: values, paramName: nameof(values));

        return new SelectionEdit<T>(kind: kind, values: [.. values]);
    }

    private SelectionEdit<T>[] Steps() => this.steps ?? [this];
}
