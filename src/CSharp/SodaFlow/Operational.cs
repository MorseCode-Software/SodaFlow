using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     Operational primitives to use with a precaution.
/// </summary>
[PublicAPI]
public static class Operational
{
    /// <summary>
    ///     A stream that gives the updates/steps for a behavior.
    /// </summary>
    /// <typeparam name="T">The type of the values in the behavior.</typeparam>
    /// <param name="behavior">The behavior to monitor.</param>
    /// <returns>
    ///     A stream which fires the updated value, in the transaction the update
    ///     happened in. It does not fire for the behavior's initial value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is an OPERATIONAL primitive, which is not part of the primary SodaFlow
    ///     API.  It breaks the property of non-detectability of behavior
    ///     steps/updates.
    ///     The rule with this primitive is to use it only in functions that do not let
    ///     the caller see the behavior updates.
    /// </remarks>
    public static Stream<T> Updates<T>(Behavior<T> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return OperationalInternal.UpdatesImpl(behavior);
    }

    /// <summary>
    ///     A stream that always fires one time at the start of the listener. That
    ///     firing gives the current value of a behavior, and each firing after it
    ///     gives an update or step.
    /// </summary>
    /// <typeparam name="T">The type of the values in the behavior.</typeparam>
    /// <param name="behavior">The behavior to monitor.</param>
    /// <returns>
    ///     A stream which fires the current value in the transaction of this call, and
    ///     then the updated value on each change.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is an OPERATIONAL primitive, which is not part of the primary SodaFlow
    ///     API.  It breaks the property of non-detectability of behavior
    ///     steps/updates.
    ///     The rule with this primitive is to use it only in functions that do not let
    ///     the caller see the behavior updates.
    /// </remarks>
    public static Stream<T> Value<T>(Behavior<T> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return OperationalInternal.ValueImpl(behavior);
    }

    /// <summary>
    ///     Push each stream event onto a new transaction guaranteed to come before the
    ///     next externally initiated transaction. Same as
    ///     <see cref="Split{T, TCollection}(Stream{TCollection})" /> but it works on a
    ///     single value.
    /// </summary>
    /// <typeparam name="T">The type of the stream to defer.</typeparam>
    /// <param name="stream">The stream to defer.</param>
    /// <returns>A stream firing the deferred event firings.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     The result can go back to the source of <paramref name="stream" />. Then, each
    ///     firing makes one more deferred transaction, and that chain must have an
    ///     end. A chain with no end throws
    ///     <see cref="DeferredChainLimitException" /> from the call that started the
    ///     first transaction.
    /// </remarks>
    public static Stream<T> Defer<T>(Stream<T> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return OperationalInternal.DeferImpl(stream);
    }

    /// <summary>
    ///     Push each stream event in the list of streams onto a new transaction, which
    ///     always comes before the next transaction from other code. Two calls to this
    ///     method can put stream events into the same new transaction. Thus, the
    ///     events of the stream from this call can be simultaneous with the events
    ///     from a <see cref="Split{T, TCollection}(Stream{TCollection})" /> or a
    ///     <see cref="Defer{T}(Stream{T})" /> elsewhere.
    /// </summary>
    /// <typeparam name="T">The collection item type of the stream to split.</typeparam>
    /// <typeparam name="TCollection">The collection type of the stream to split.</typeparam>
    /// <param name="stream">The stream to split.</param>
    /// <returns>A stream firing the split event firings.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     The result can go back to the source of <paramref name="stream" />. Then, each
    ///     firing makes one more deferred transaction, and that chain must have an
    ///     end. A chain with no end throws
    ///     <see cref="DeferredChainLimitException" /> from the call that started the
    ///     first transaction.
    /// </remarks>
    public static Stream<T> Split<T, TCollection>(Stream<TCollection> stream)
        where TCollection : IEnumerable<T>
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return OperationalInternal.SplitImpl<T, TCollection>(stream);
    }

    /// <summary>
    ///     Push each element of each collection that a stream fires onto a new
    ///     transaction, which always comes before the next transaction from other
    ///     code. This is <see cref="Split{T, TCollection}(Stream{TCollection})" />
    ///     for a collection of a reference type, and the compiler infers its type
    ///     argument.
    /// </summary>
    /// <typeparam name="T">The collection item type of the stream to split.</typeparam>
    /// <param name="stream">The stream to split.</param>
    /// <returns>A stream firing the split event firings.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="stream" /> is null.
    /// </exception>
    /// <remarks>
    ///     A stream of a struct, such as <c>ImmutableArray&lt;T&gt;</c>, does not
    ///     bind, because variance does not apply to a value type. For that stream,
    ///     use <see cref="Split{T, TCollection}(Stream{TCollection})" />. The
    ///     remarks there on a result that goes back to its source also apply here.
    /// </remarks>
    public static Stream<T> Split<T>(IStream<IEnumerable<T>> stream)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));

        return OperationalInternal.SplitImpl(stream);
    }
}
