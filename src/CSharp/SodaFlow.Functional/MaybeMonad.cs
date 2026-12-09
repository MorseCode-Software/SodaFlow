using System;
using JetBrains.Annotations;

namespace SodaFlow.Functional;

/// <summary>
///     Provides methods implementing a monad for <see cref="Maybe{T}" />.
/// </summary>
[PublicAPI]
public static class MaybeMonad
{
    #region Public Methods and Operators

    /// <summary>
    ///     The bind method for the <see cref="Maybe{T}" /> monad, which transforms an
    ///     <see cref="Maybe{T}" /> into an <see cref="Maybe{TResult}" />.
    /// </summary>
    /// <param name="value">
    ///     The <see cref="Maybe{T}" /> value to transform.
    /// </param>
    /// <param name="transformation">
    ///     The transformation function, which takes a value of type
    ///     <typeparamref name="T" /> contained in the monad and transforms it into a
    ///     new monad of type <see cref="Maybe{TResult}" />.
    /// </param>
    /// <typeparam name="T">
    ///     The type of the value contained in the monad to transform.
    /// </typeparam>
    /// <typeparam name="TResult">
    ///     The type of the value contained in the resulting monad.
    /// </typeparam>
    /// <returns>
    ///     The <see cref="Maybe{TResult}" /> which results from transforming
    ///     <paramref name="value" /> using <paramref name="transformation" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="transformation" /> is null.
    /// </exception>
    public static Maybe<TResult> Bind<T, TResult>(
        this Maybe<T> value,
        [InstantHandle] Func<T, Maybe<TResult>> transformation)
    {
        ThrowHelper.ThrowIfNull(argument: transformation, paramName: nameof(transformation));

        return value.TryGetValue(out T v) ? transformation(v) : Maybe<TResult>.None;
    }

    /// <summary>
    ///     The bind method for the <see cref="Maybe{T}" /> monad, with a state that
    ///     this method gives to the transformation.
    /// </summary>
    /// <param name="value">
    ///     The <see cref="Maybe{T}" /> value to transform.
    /// </param>
    /// <param name="state">A value that this method gives to the transformation.</param>
    /// <param name="transformation">
    ///     The transformation function. It takes the state and the value of type
    ///     <typeparamref name="T" /> contained in the monad, and transforms them into
    ///     a new monad of type <see cref="Maybe{TResult}" />.
    /// </param>
    /// <typeparam name="T">
    ///     The type of the value contained in the monad to transform.
    /// </typeparam>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="TResult">
    ///     The type of the value contained in the resulting monad.
    /// </typeparam>
    /// <returns>
    ///     The <see cref="Maybe{TResult}" /> which results from transforming
    ///     <paramref name="value" /> using <paramref name="transformation" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="transformation" /> is null.
    /// </exception>
    /// <remarks>
    ///     See <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    public static Maybe<TResult> Bind<T, TState, TResult>(
        this Maybe<T> value,
        TState state,
        [InstantHandle] Func<TState, T, Maybe<TResult>> transformation)
    {
        ThrowHelper.ThrowIfNull(argument: transformation, paramName: nameof(transformation));

        return value.TryGetValue(out T v) ? transformation(arg1: state, arg2: v) : Maybe<TResult>.None;
    }

    /// <summary>
    ///     The return method for the <see cref="Maybe{T}" /> monad, which encapsulates
    ///     a value of type <typeparamref name="T" /> in an <see cref="Maybe{T}" />
    ///     monad.
    /// </summary>
    /// <param name="value">
    ///     The value to encapsulate.
    /// </param>
    /// <typeparam name="T">
    ///     The type of the value.
    /// </typeparam>
    /// <returns>
    ///     The <see cref="Maybe{T}" /> which encapsulates <paramref name="value" />.
    /// </returns>
    public static Maybe<T> Return<T>(T value) => Maybe.Some(value);

    /// <summary>
    ///     Implements the LINQ select many operation for the <see cref="Maybe{T}" />
    ///     monad.
    /// </summary>
    /// <param name="value">
    ///     The <see cref="Maybe{T}" /> value to transform.
    /// </param>
    /// <param name="transformation">
    ///     The transformation function, which takes a value of type
    ///     <typeparamref name="T1" /> contained in the monad and transforms it into a
    ///     new monad of type <see cref="Maybe{T2}" />.
    /// </param>
    /// <param name="collation">
    ///     The collation function, which takes a value of type
    ///     <typeparamref name="T1" /> and a value of type <typeparamref name="T2" />
    ///     and combines them into a value of type <typeparamref name="TResult" />.
    /// </param>
    /// <typeparam name="T1">
    ///     The type of the value contained in the monad to transform.
    /// </typeparam>
    /// <typeparam name="T2">
    ///     The type of the value contained in the monad resulting from the
    ///     transformation.
    /// </typeparam>
    /// <typeparam name="TResult">
    ///     The type of the value contained in the monad resulting from collation.
    /// </typeparam>
    /// <returns>
    ///     The <see cref="Maybe{TResult}" /> which results from transforming
    ///     <paramref name="value" /> using <paramref name="transformation" /> and then
    ///     collating using <paramref name="collation" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="transformation" /> or <paramref name="collation" /> is
    ///     null.
    /// </exception>
    /// <remarks>
    ///     This reads the two values directly, and does not go through
    ///     <see cref="Bind{T,TResult}" /> twice. Each of those calls took a lambda
    ///     that captured an argument, thus a query allocated two closures and two
    ///     delegates. This allocates nothing.
    /// </remarks>
    public static Maybe<TResult> SelectMany<T1, T2, TResult>(
        this Maybe<T1> value,
        [InstantHandle] Func<T1, Maybe<T2>> transformation,
        [InstantHandle] Func<T1, T2, TResult> collation)
    {
        ThrowHelper.ThrowIfNull(argument: transformation, paramName: nameof(transformation));
        ThrowHelper.ThrowIfNull(argument: collation, paramName: nameof(collation));

        if (!value.TryGetValue(out T1 firstValue))
        {
            return Maybe<TResult>.None;
        }

        return transformation(firstValue).TryGetValue(out T2 secondValue)
            ? Maybe.Some(collation(arg1: firstValue, arg2: secondValue))
            : Maybe<TResult>.None;
    }

    /// <summary>
    ///     Implements the LINQ select operation for the <see cref="Maybe{T}" /> monad.
    /// </summary>
    /// <param name="value">
    ///     The <see cref="Maybe{T}" /> value to transform.
    /// </param>
    /// <param name="transformation">
    ///     The transformation function, which takes a value of type
    ///     <typeparamref name="T" /> contained in the monad and transforms it into a
    ///     value of type <typeparamref name="TResult" />.
    /// </param>
    /// <typeparam name="T">
    ///     The type of the value contained in the monad to transform.
    /// </typeparam>
    /// <typeparam name="TResult">
    ///     The type of the value contained in the resulting monad.
    /// </typeparam>
    /// <returns>
    ///     The <see cref="Maybe{TResult}" /> which results from transforming
    ///     <paramref name="value" /> using <paramref name="transformation" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="transformation" /> is null.
    /// </exception>
    /// <remarks>
    ///     The same operation as <see cref="Maybe{T}.Map{TResult}" />, with the name
    ///     the compiler looks for. It is what lets a <see cref="Maybe{T}" /> be the
    ///     source of a query expression, so that <c>from x in m select f(x)</c>
    ///     compiles.
    /// </remarks>
    public static Maybe<TResult> Select<T, TResult>(
        this Maybe<T> value,
        [InstantHandle] Func<T, TResult> transformation)
    {
        ThrowHelper.ThrowIfNull(argument: transformation, paramName: nameof(transformation));

        return value.Map(transformation);
    }

    /// <summary>
    ///     Implements the LINQ where operation for the <see cref="Maybe{T}" /> monad,
    ///     keeping the contained value only if it satisfies a predicate.
    /// </summary>
    /// <param name="value">
    ///     The <see cref="Maybe{T}" /> value to filter.
    /// </param>
    /// <param name="predicate">
    ///     The predicate, which is run against the contained value if there is one.
    /// </param>
    /// <typeparam name="T">
    ///     The type of the value contained in the monad to filter.
    /// </typeparam>
    /// <returns>
    ///     <paramref name="value" /> if it contains a value which satisfies
    ///     <paramref name="predicate" />, and a <see cref="Maybe{T}" /> containing no
    ///     value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="predicate" /> is null.
    /// </exception>
    /// <remarks>
    ///     <paramref name="predicate" /> is run only when there is a value, so this
    ///     narrows a value which is there, and does not make one. It is also what lets
    ///     a query expression over a <see cref="Maybe{T}" /> have a <c>where</c>
    ///     clause.
    /// </remarks>
    public static Maybe<T> Where<T>(
        this Maybe<T> value,
        [InstantHandle] Func<T, bool> predicate)
    {
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return value.TryGetValue(out T v) && predicate(v) ? value : Maybe<T>.None;
    }

    /// <summary>
    ///     Keeps the contained value only if it satisfies a predicate, which gets a
    ///     state.
    /// </summary>
    /// <param name="value">
    ///     The <see cref="Maybe{T}" /> value to filter.
    /// </param>
    /// <param name="state">A value that this method gives to the predicate.</param>
    /// <param name="predicate">
    ///     The predicate, which is run with the state and the contained value if there
    ///     is one.
    /// </param>
    /// <typeparam name="T">
    ///     The type of the value contained in the monad to filter.
    /// </typeparam>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <returns>
    ///     <paramref name="value" /> if it contains a value which satisfies
    ///     <paramref name="predicate" />, and a <see cref="Maybe{T}" /> containing no
    ///     value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="predicate" /> is null.
    /// </exception>
    /// <remarks>
    ///     <paramref name="predicate" /> is run only when there is a value.
    ///     See <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    public static Maybe<T> Where<T, TState>(
        this Maybe<T> value,
        TState state,
        [InstantHandle] Func<TState, T, bool> predicate)
    {
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return value.TryGetValue(out T v) && predicate(arg1: state, arg2: v) ? value : Maybe<T>.None;
    }

    #endregion
}
