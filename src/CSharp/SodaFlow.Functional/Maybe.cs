using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Functional;

/// <summary>
///     Constructors for <see cref="Maybe{T}" /> with no type argument in the code.
/// </summary>
[PublicAPI]
public static class Maybe
{
    /// <summary>
    ///     The absence of a value, convertible to a <see cref="Maybe{T}" /> of any
    ///     type.
    /// </summary>
    /// <remarks>
    ///     Assigning or returning this changes it implicitly to the
    ///     <see cref="Maybe{T}" /> the context needs, thus a caller never writes the
    ///     type argument. Where no conversion is available - a ternary whose other
    ///     branch is also untyped, for instance - use <see cref="Maybe{T}.None" /> as
    ///     an alternative.
    /// </remarks>
    public static readonly NoneType None;

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the given value.
    /// </summary>
    /// <typeparam name="T">
    ///     The type of the value, inferred from
    ///     <paramref name="value" />.
    /// </typeparam>
    /// <param name="value">The value to contain.</param>
    /// <returns>A <see cref="Maybe{T}" /> containing <paramref name="value" />.</returns>
    /// <remarks>
    ///     This holds a <see langword="null" /> value as it holds each other value. It
    ///     gives a <see cref="Maybe{T}" /> which has a value, and that value is
    ///     <see langword="null" />.
    /// </remarks>
    [Pure]
    public static Maybe<T> Some<T>(T value) => Maybe<T>.Some(value);

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the given value if a condition
    ///     holds, and one containing nothing if it does not.
    /// </summary>
    /// <typeparam name="T">
    ///     The type of the value, inferred from
    ///     <paramref name="value" />.
    /// </typeparam>
    /// <param name="condition">True to hold the value.</param>
    /// <param name="value">
    ///     The value to contain when <paramref name="condition" />
    ///     holds.
    /// </param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing <paramref name="value" /> if
    ///     <paramref name="condition" /> is <see langword="true" />, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <remarks>
    ///     This is the translation of an <c>if</c> that gives a value in one branch
    ///     and has nothing to give in the other. This code evaluates
    ///     <paramref name="value" /> in each condition, because it is an argument.
    ///     Where that is not necessary, use
    ///     <see cref="SomeIf{T}(bool,System.Func{T})" />.
    /// </remarks>
    [Pure]
    public static Maybe<T> SomeIf<T>(bool condition, T value) => condition ? Some(value) : None;

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the result of the given
    ///     function if a condition holds, and one containing nothing if it does not.
    /// </summary>
    /// <typeparam name="T">
    ///     The type of the value, inferred from
    ///     <paramref name="valueFactory" />.
    /// </typeparam>
    /// <param name="condition">True to make a value and hold it.</param>
    /// <param name="valueFactory">
    ///     Run to give the value when
    ///     <paramref name="condition" /> holds.
    /// </param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the result of
    ///     <paramref name="valueFactory" /> if <paramref name="condition" /> is
    ///     <see langword="true" />, and one containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="valueFactory" /> is null.
    /// </exception>
    /// <remarks>
    ///     <paramref name="valueFactory" /> runs only when
    ///     <paramref name="condition" /> holds. Thus, use this version when the value
    ///     has a high cost, or when the value is only correct in that condition.
    /// </remarks>
    [Pure]
    public static Maybe<T> SomeIf<T>(
        bool condition,
        [InstantHandle] Func<T> valueFactory)
    {
        ThrowHelper.ThrowIfNull(argument: valueFactory, paramName: nameof(valueFactory));

        return condition ? Some(valueFactory()) : None;
    }

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the result of the given
    ///     function and a state if a condition holds, and one containing nothing if it
    ///     does not.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">
    ///     The type of the value, inferred from
    ///     <paramref name="valueFactory" />.
    /// </typeparam>
    /// <param name="condition">True to make a value and hold it.</param>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="valueFactory">
    ///     Run with the state to give the value when
    ///     <paramref name="condition" /> holds.
    /// </param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the result of
    ///     <paramref name="valueFactory" /> if <paramref name="condition" /> is
    ///     <see langword="true" />, and one containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="valueFactory" /> is null.
    /// </exception>
    /// <remarks>
    ///     <paramref name="valueFactory" /> runs only when
    ///     <paramref name="condition" /> holds. See
    ///     <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    [Pure]
    public static Maybe<T> SomeIf<TState, T>(
        bool condition,
        TState state,
        [InstantHandle] Func<TState, T> valueFactory)
    {
        ThrowHelper.ThrowIfNull(argument: valueFactory, paramName: nameof(valueFactory));

        return condition ? Some(valueFactory(state)) : None;
    }

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the given reference, unless it
    ///     is <see langword="null" />.
    /// </summary>
    /// <typeparam name="T">
    ///     The type of the value, inferred from
    ///     <paramref name="value" />.
    /// </typeparam>
    /// <param name="value">
    ///     The reference to contain if it is not
    ///     <see langword="null" />.
    /// </param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing <paramref name="value" /> if it is not
    ///     <see langword="null" />, and one containing no value otherwise.
    /// </returns>
    /// <remarks>
    ///     This is the bridge from the older convention, where a
    ///     <see langword="null" /> reference stands for the absence of a value. It is
    ///     deliberately not what <see cref="Some{T}" /> does.
    ///     That one holds <see langword="null" /> as it holds each other value. Thus,
    ///     a <see cref="Maybe{T}" /> of a nullable type can tell no value at all from
    ///     a value that is <see langword="null" />.
    /// </remarks>
    [Pure]
    public static Maybe<T> SomeNotNull<T>(T? value)
        where T : class =>
        value == null ? None : Some(value);

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the value of the given
    ///     <see cref="System.Nullable{T}" />, if it has one.
    /// </summary>
    /// <typeparam name="T">The underlying type of <paramref name="value" />.</typeparam>
    /// <param name="value">The nullable value to change.</param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value of <paramref name="value" />
    ///     if it has one, and one containing no value otherwise.
    /// </returns>
    [Pure]
    public static Maybe<T> SomeNotNull<T>(T? value)
        where T : struct =>
        value.HasValue ? Some(value.Value) : None;

    /// <summary>
    ///     Runs a method of the <c>bool Try...(out TResult)</c> shape and returns what
    ///     it produced.
    /// </summary>
    /// <typeparam name="TResult">The type of the value the method produces.</typeparam>
    /// <param name="tryGet">The method to run.</param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the output of
    ///     <paramref name="tryGet" /> if it returned <see langword="true" />, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="tryGet" /> is null.
    /// </exception>
    /// <remarks>
    ///     The wrappers this library ships - on <see cref="StringExtensionMethods" />
    ///     and <see cref="ReadOnlyDictionaryExtensionMethods" /> - cover the usual
    ///     conditions. This is for the ones it does not know about: your own, or a
    ///     different library.
    /// </remarks>
    [Pure]
    public static Maybe<TResult> FromTryGet<TResult>([InstantHandle] TryGet<TResult> tryGet)
    {
        ThrowHelper.ThrowIfNull(argument: tryGet, paramName: nameof(tryGet));

        return tryGet(out TResult result) ? Some(result) : None;
    }

    /// <summary>
    ///     Runs a method of the <c>bool Try...(T, out TResult)</c> shape against the
    ///     given input and returns what it produced.
    /// </summary>
    /// <typeparam name="T">The type of the input.</typeparam>
    /// <typeparam name="TResult">The type of the value the method produces.</typeparam>
    /// <param name="value">The input to give to <paramref name="tryGet" />.</param>
    /// <param name="tryGet">The method to run.</param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the output of
    ///     <paramref name="tryGet" /> if it returned <see langword="true" />, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="tryGet" /> is null.
    /// </exception>
    /// <remarks>
    ///     A caller must write the two type arguments. A method group carries no type
    ///     of its own for type inference to work from:
    ///     <c>Maybe.FromTryGet&lt;string, int&gt;(s, int.TryParse)</c>.
    /// </remarks>
    [Pure]
    public static Maybe<TResult> FromTryGet<T, TResult>(
        T value,
        [InstantHandle] TryGet<T, TResult> tryGet)
    {
        ThrowHelper.ThrowIfNull(argument: tryGet, paramName: nameof(tryGet));

        return tryGet(value: value, result: out TResult result) ? Some(result) : None;
    }

    /// <summary>
    ///     Runs a method of the <c>bool Try...(T1, T2, out TResult)</c> shape against
    ///     the given inputs and returns what it produced.
    /// </summary>
    /// <typeparam name="T1">The type of the first input.</typeparam>
    /// <typeparam name="T2">The type of the second input.</typeparam>
    /// <typeparam name="TResult">The type of the value the method produces.</typeparam>
    /// <param name="value1">The first input to give to <paramref name="tryGet" />.</param>
    /// <param name="value2">The second input to give to <paramref name="tryGet" />.</param>
    /// <param name="tryGet">The method to run.</param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the output of
    ///     <paramref name="tryGet" /> if it returned <see langword="true" />, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="tryGet" /> is null.
    /// </exception>
    [Pure]
    public static Maybe<TResult> FromTryGet<T1, T2, TResult>(
        T1 value1,
        T2 value2,
        [InstantHandle] TryGet<T1, T2, TResult> tryGet)
    {
        ThrowHelper.ThrowIfNull(argument: tryGet, paramName: nameof(tryGet));

        return tryGet(value1: value1, value2: value2, result: out TResult result) ? Some(result) : None;
    }

    /// <summary>
    ///     Runs a method of the <c>bool Try...(T1, T2, T3, out TResult)</c> shape
    ///     against the given inputs and returns what it produced.
    /// </summary>
    /// <typeparam name="T1">The type of the first input.</typeparam>
    /// <typeparam name="T2">The type of the second input.</typeparam>
    /// <typeparam name="T3">The type of the third input.</typeparam>
    /// <typeparam name="TResult">The type of the value the method produces.</typeparam>
    /// <param name="value1">The first input to give to <paramref name="tryGet" />.</param>
    /// <param name="value2">The second input to give to <paramref name="tryGet" />.</param>
    /// <param name="value3">The third input to give to <paramref name="tryGet" />.</param>
    /// <param name="tryGet">The method to run.</param>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the output of
    ///     <paramref name="tryGet" /> if it returned <see langword="true" />, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="tryGet" /> is null.
    /// </exception>
    [Pure]
    public static Maybe<TResult> FromTryGet<T1, T2, T3, TResult>(
        T1 value1,
        T2 value2,
        T3 value3,
        [InstantHandle] TryGet<T1, T2, T3, TResult> tryGet)
    {
        ThrowHelper.ThrowIfNull(argument: tryGet, paramName: nameof(tryGet));

        return tryGet(value1: value1, value2: value2, value3: value3, result: out TResult result) ? Some(result) : None;
    }

    /// <summary>
    ///     The type of <see cref="Maybe.None" />: a value carrying no information,
    ///     whose only purpose is to change to a <see cref="Maybe{T}" /> containing
    ///     nothing.
    /// </summary>
    public readonly struct NoneType;
}

/// <summary>
///     A value that is there, or that is not there.
/// </summary>
/// <typeparam name="T">The type of the value, when there is one.</typeparam>
/// <remarks>
///     Unlike <see cref="System.Nullable{T}" /> this works for reference types and
///     for value types. Unlike a <see langword="null" /> reference, the type
///     itself shows that there can be no value.
///     There is no property that hands the value out unchecked. Read the value
///     with <see cref="Match{TResult}" />, or with one of the helpers on it, thus
///     the caller must answer for the condition with no value.
///     This is a struct, so <see langword="default" /> is a correct instance and
///     holds nothing:
///     the same as <see cref="None" />.
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public readonly struct Maybe<T> : IMaybe, IEquatable<Maybe<T>>, IComparable<Maybe<T>>
{
    private readonly bool hasValue;
    private readonly T? value;

    private Maybe(T value)
    {
        this.hasValue = true;
        this.value = value;
    }

    #region Type Constructors

    /// <summary>
    ///     Creates a <see cref="Maybe{T}" /> containing the given value.
    /// </summary>
    /// <param name="value">The value to contain.</param>
    /// <returns>A <see cref="Maybe{T}" /> containing <paramref name="value" />.</returns>
    /// <remarks>
    ///     <see cref="Maybe.Some{T}" /> is usually more convenient, since it infers
    ///     the type argument from the value.
    /// </remarks>
    [Pure]
    public static Maybe<T> Some(T value) => new(value);

    /// <summary>
    ///     A <see cref="Maybe{T}" /> containing no value.
    /// </summary>
    /// <remarks>
    ///     <see cref="Maybe.None" /> is usually more convenient, since it changes to
    ///     whichever <see cref="Maybe{T}" /> the context calls for. Use this where no
    ///     such conversion is available.
    /// </remarks>
    public static readonly Maybe<T> None;

    #endregion

    #region Base Functionality

    /// <summary>
    ///     Reads the value and uses no callback. The members here read the fields
    ///     through this, thus a call to one of them allocates nothing. This stays
    ///     internal, and a caller answers the two cases through
    ///     <see cref="Match{TResult}" />. That is the member that gives the value to
    ///     code in a different package.
    /// </summary>
    internal bool TryGetValue(out T value)
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - The value is null only when hasValue is false,
        // and a caller reads it only when this returns true.
        value = this.value!;
        return this.hasValue;
    }

    T1 IMaybe.Match<T1>(Func<object?, T1> onSome, Func<T1> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.hasValue ? onSome(this.value) : onNone();
    }

    /// <summary>
    ///     Runs one function when there is a value, and a different one when there is
    ///     none.
    /// </summary>
    /// <typeparam name="TResult">The type each of the two functions returns.</typeparam>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <param name="onNone">Run when there is no value.</param>
    /// <returns>Whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is the member that gives the contained value to the caller. The
    ///     other members read the fields, thus a call to one of them allocates
    ///     nothing. This calls one function of the two, before this method returns.
    /// </remarks>
    public TResult Match<TResult>(
        [InstantHandle] Func<T, TResult> onSome,
        [InstantHandle] Func<TResult> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return // ReSharper disable once NullableWarningSuppressionIsUsed - If hasValue is true, then value will have a
        // non-null value.
        this.hasValue ? onSome(this.value!) : onNone();
    }

    /// <summary>
    ///     Runs one function when there is a value, and a different one when there is
    ///     none. The function that runs gets the state.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="TResult">The type each of the two functions returns.</typeparam>
    /// <param name="state">A value that this method gives to the function that it runs.</param>
    /// <param name="onSome">Run with the state and the contained value when there is one.</param>
    /// <param name="onNone">Run with the state when there is no value.</param>
    /// <returns>Whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     A lambda that reads a local captures it, and that capture allocates for
    ///     each call. Give the local as <paramref name="state" /> and make each
    ///     lambda static. The call then allocates nothing. Use a tuple for a state of
    ///     more than one value.
    /// </remarks>
    public TResult Match<TState, TResult>(
        TState state,
        [InstantHandle] Func<TState, T, TResult> onSome,
        [InstantHandle] Func<TState, TResult> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return // ReSharper disable once NullableWarningSuppressionIsUsed - If hasValue is true, then value will have a
        // non-null value.
        this.hasValue ? onSome(arg1: state, arg2: this.value!) : onNone(state);
    }

    #endregion

    #region Helper Methods

    /// <summary>
    ///     Runs one action when there is a value, and a different action when there is
    ///     none.
    /// </summary>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <param name="onNone">Run when there is no value.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    public void MatchVoid(
        [InstantHandle] Action<T> onSome,
        [InstantHandle] Action onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        if (this.TryGetValue(out T value))
        {
            onSome(value);
        }
        else
        {
            onNone();
        }
    }

    /// <summary>
    ///     Runs one action when there is a value, and a different action when there is
    ///     none. The action that runs gets the state.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <param name="state">A value that this method gives to the action that it runs.</param>
    /// <param name="onSome">Run with the state and the contained value when there is one.</param>
    /// <param name="onNone">Run with the state when there is no value.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     See <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    public void MatchVoid<TState>(
        TState state,
        [InstantHandle] Action<TState, T> onSome,
        [InstantHandle] Action<TState> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        if (this.TryGetValue(out T value))
        {
            onSome(arg1: state, arg2: value);
        }
        else
        {
            onNone(state);
        }
    }

    /// <summary>
    ///     Runs an action with the contained value when there is one, and otherwise
    ///     does nothing.
    /// </summary>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> is null.
    /// </exception>
    public void MatchSome([InstantHandle] Action<T> onSome)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));

        if (this.TryGetValue(out T value))
        {
            onSome(value);
        }
    }

    /// <summary>
    ///     Runs an action with a state and the contained value when there is one, and
    ///     otherwise does nothing.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <param name="state">A value that this method gives to the action.</param>
    /// <param name="onSome">Run with the state and the contained value when there is one.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> is null.
    /// </exception>
    /// <remarks>
    ///     See <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    public void MatchSome<TState>(TState state, [InstantHandle] Action<TState, T> onSome)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));

        if (this.TryGetValue(out T value))
        {
            onSome(arg1: state, arg2: value);
        }
    }

    /// <summary>
    ///     Runs an action when there is no value, and otherwise does nothing.
    /// </summary>
    /// <param name="onNone">Run when there is no value.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onNone" /> is null.
    /// </exception>
    public void MatchNone([InstantHandle] Action onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        if (!this.hasValue)
        {
            onNone();
        }
    }

    /// <summary>
    ///     Runs an action with a state when there is no value, and otherwise does
    ///     nothing.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <param name="state">A value that this method gives to the action.</param>
    /// <param name="onNone">Run with the state when there is no value.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     See <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    public void MatchNone<TState>(TState state, [InstantHandle] Action<TState> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        if (!this.hasValue)
        {
            onNone(state);
        }
    }

    /// <summary>
    ///     Runs one asynchronous function when there is a value, and a different one
    ///     when there is none, and gives the result.
    /// </summary>
    /// <typeparam name="TResult">The type each of the two functions produces.</typeparam>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <param name="onNone">Run when there is no value.</param>
    /// <returns>The task returned by whichever function was run.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     Only the selected function runs. The task from this call is its task, and
    ///     not a wrapper.
    ///     Thus, a function that throws before it gives a task throws from this call.
    ///     A failure after that, as in an <c>async</c> function, shows as a fault on
    ///     that task.
    /// </remarks>
    public Task<TResult> MatchAsync<TResult>(
        [InstantHandle] Func<T, Task<TResult>> onSome,
        [InstantHandle] Func<Task<TResult>> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.Match(onSome: onSome, onNone: onNone);
    }

    /// <summary>
    ///     Runs one asynchronous action when there is a value, and a different one
    ///     when there is none.
    /// </summary>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <param name="onNone">Run when there is no value.</param>
    /// <returns>A task that completes at the end of the selected action.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    public Task MatchVoidAsync(
        [InstantHandle] Func<T, Task> onSome,
        [InstantHandle] Func<Task> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return // ReSharper disable once NullableWarningSuppressionIsUsed - If hasValue is true, then value will have a
        // non-null value.
        this.hasValue ? AsyncActions.Run(action: onSome, value: this.value!) : AsyncActions.Run(onNone);
    }

    /// <summary>
    ///     Runs one asynchronous action when there is a value, and a different one
    ///     when there is none.
    /// </summary>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <param name="onNone">Run when there is no value.</param>
    /// <returns>A task that completes at the end of the selected action.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> or <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is the old name of <see cref="MatchVoidAsync" />, and it calls
    ///     that method. The next major version removes it.
    /// </remarks>
    [Obsolete("Use MatchVoidAsync. The next major version removes MatchAsyncVoid.")]
    public Task MatchAsyncVoid(
        [InstantHandle] Func<T, Task> onSome,
        [InstantHandle] Func<Task> onNone) =>
        this.MatchVoidAsync(onSome: onSome, onNone: onNone);

    /// <summary>
    ///     Runs an asynchronous action with the contained value when there is one, and
    ///     otherwise does nothing.
    /// </summary>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task that completes at the end of the action, or a completed task if no
    ///     value is there.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onSome" /> is null.
    /// </exception>
    public Task MatchSomeAsync([InstantHandle] Func<T, Task> onSome)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));

        return // ReSharper disable once NullableWarningSuppressionIsUsed - If hasValue is true, then value will have a
        // non-null value.
        this.hasValue ? AsyncActions.Run(action: onSome, value: this.value!) : Task.CompletedTask;
    }

    /// <summary>
    ///     Runs an asynchronous action when there is no value, and otherwise does
    ///     nothing.
    /// </summary>
    /// <param name="onNone">Run when there is no value.</param>
    /// <returns>
    ///     A task that completes at the end of the action, or a completed task if a
    ///     value is there.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onNone" /> is null.
    /// </exception>
    public Task MatchNoneAsync([InstantHandle] Func<Task> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.hasValue ? Task.CompletedTask : AsyncActions.Run(onNone);
    }

    /// <summary>
    ///     Maps the value with the given function when there is one, and gives no
    ///     value when there is none.
    /// </summary>
    /// <param name="f">The function to transform this <see cref="Maybe{T}" />.</param>
    /// <typeparam name="TResult">The type of the maybe result value.</typeparam>
    /// <returns>
    ///     The <see cref="Maybe{TResult}" /> which results from transforming this
    ///     <see cref="Maybe{T}" /> using <paramref name="f" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    public Maybe<TResult> Map<TResult>([InstantHandle] Func<T, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.TryGetValue(out T value) ? Maybe.Some(f(value)) : Maybe<TResult>.None;
    }

    /// <summary>
    ///     Maps the value with the given function and a state when there is one, and
    ///     gives no value when there is none.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="TResult">The type of the maybe result value.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">The function to transform this <see cref="Maybe{T}" />, with the state.</param>
    /// <returns>
    ///     The <see cref="Maybe{TResult}" /> which results from transforming this
    ///     <see cref="Maybe{T}" /> using <paramref name="f" />.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     See <see cref="Maybe{T}.Match{TState,TResult}(TState,Func{TState,T,TResult},Func{TState,TResult})" />
    ///     for the purpose of the state.
    /// </remarks>
    public Maybe<TResult> Map<TState, TResult>(TState state, [InstantHandle] Func<TState, T, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.TryGetValue(out T value) ? Maybe.Some(f(arg1: state, arg2: value)) : Maybe<TResult>.None;
    }

    /// <summary>
    ///     Gives true when there is a value.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if this contains a value, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     There is no matching property to read the value with, deliberately. This is
    ///     for the cases where only the existence of a value matters. Where the value
    ///     is necessary, use <see cref="Match{TResult}" />, thus the code answers the
    ///     two cases.
    /// </remarks>
    [Pure]
    public bool HasValue() => this.hasValue;

    void IMaybe.MatchVoid(Action<object?> onSome, Action onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        if (this.hasValue)
        {
            onSome(this.value);
        }
        else
        {
            onNone();
        }
    }

    void IMaybe.MatchSome(Action<object?> onSome)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));

        if (this.hasValue)
        {
            onSome(this.value);
        }
    }

    void IMaybe.MatchNone(Action onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        if (!this.hasValue)
        {
            onNone();
        }
    }

    Task<TResult> IMaybe.MatchAsync<TResult>(Func<object?, Task<TResult>> onSome, Func<Task<TResult>> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.Upcast<IMaybe>().Match(onSome: onSome, onNone: onNone);
    }

    Task IMaybe.MatchVoidAsync(Func<object?, Task> onSome, Func<Task> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.hasValue ? AsyncActions.Run(action: onSome, value: this.value) : AsyncActions.Run(onNone);
    }

    Task IMaybe.MatchAsyncVoid(Func<object?, Task> onSome, Func<Task> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.hasValue ? AsyncActions.Run(action: onSome, value: this.value) : AsyncActions.Run(onNone);
    }

    Task IMaybe.MatchSomeAsync(Func<object?, Task> onSome)
    {
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));

        return this.hasValue ? AsyncActions.Run(action: onSome, value: this.value) : Task.CompletedTask;
    }

    Task IMaybe.MatchNoneAsync(Func<Task> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return this.hasValue ? Task.CompletedTask : AsyncActions.Run(onNone);
    }

    #endregion

    /// <summary>
    ///     Changes the untyped <see cref="Maybe.None" /> into a
    ///     <see cref="Maybe{T}" /> of this type containing no value.
    /// </summary>
    /// <param name="_">The untyped absence of a value. It carries no information.</param>
    /// <returns>A <see cref="Maybe{T}" /> containing no value.</returns>
    /// <remarks>
    ///     This is what lets code give <see cref="Maybe.None" /> as a result or a
    ///     value wherever a <see cref="Maybe{T}" />, with no name for the type
    ///     argument.
    /// </remarks>
    public static implicit operator Maybe<T>(Maybe.NoneType _) => None;

    /// <summary>
    ///     Gives true when two instances contain equal values, or the two contain
    ///     none.
    /// </summary>
    /// <param name="x">The first instance.</param>
    /// <param name="y">The second instance.</param>
    /// <returns>
    ///     <see langword="true" /> if the two contain no value, or the two contain
    ///     values which <see cref="EqualityComparer{T}.Default" /> considers equal.
    /// </returns>
    public static bool operator ==(Maybe<T> x, Maybe<T> y) =>
        // ReSharper disable NullableWarningSuppressionIsUsed - .NET 4.7.2 and .NET Standard 2.0 did not define these
        // parameters as being nullable as they should have.
        x.hasValue == y.hasValue && EqualityComparer<T>.Default.Equals(x: x.value!, y: y.value!);
    // ReSharper restore NullableWarningSuppressionIsUsed

    /// <summary>
    ///     Gives true when two instances are different. This negates
    ///     <see cref="op_Equality" />.
    /// </summary>
    /// <param name="x">The first instance.</param>
    /// <param name="y">The second instance.</param>
    /// <returns>
    ///     <see langword="true" /> if one contains a value and the other does not, or
    ///     if the two contain values which are not equal.
    /// </returns>
    public static bool operator !=(Maybe<T> x, Maybe<T> y) => !(x == y);

    /// <summary>
    ///     Gives true when the given object is a <see cref="Maybe{T}" /> of this type
    ///     equal to this one.
    /// </summary>
    /// <param name="obj">The object to compare against.</param>
    /// <returns>
    ///     <see langword="true" /> if <paramref name="obj" /> is a
    ///     <see cref="Maybe{T}" /> of the same type which <see cref="op_Equality" />
    ///     considers equal to this one.
    /// </returns>
    /// <remarks>
    ///     A <see cref="Maybe{T}" /> is never equal to the bare value it contains,
    ///     only to a second <see cref="Maybe{T}" />.
    /// </remarks>
    public override bool Equals(object? obj) => obj is Maybe<T> m && this == m;

    /// <summary>
    ///     Gives true when the given instance is equal to this one.
    /// </summary>
    /// <param name="other">The instance to compare against.</param>
    /// <returns>
    ///     <see langword="true" /> if <see cref="op_Equality" /> considers the two
    ///     equal.
    /// </returns>
    /// <remarks>
    ///     The same compare as <see cref="op_Equality" />, with the name
    ///     <see cref="EqualityComparer{T}.Default" /> looks for. Without it, this
    ///     struct has no <see cref="IEquatable{T}" /> and sends each compare through
    ///     <see cref="Equals(object)" />, which boxes the two operands. That occurs on
    ///     each
    ///     <see cref="System.Linq.Enumerable.Distinct{TSource}(IEnumerable{TSource})" />
    ///     ,
    ///     <see
    ///         cref="System.Linq.Enumerable.Contains{TSource}(IEnumerable{TSource},TSource)" />
    ///     , <see cref="List{T}.IndexOf(T)" />, and dictionary lookup. A struct is how
    ///     this type avoids an allocation, and that made it allocate in the
    ///     collection-heavy code that notices.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public bool Equals(Maybe<T> other) => this == other;

    /// <summary>
    ///     Puts this instance in order against a second one, and a missing value comes
    ///     first.
    /// </summary>
    /// <param name="other">The instance to compare against.</param>
    /// <returns>
    ///     A negative number when this sorts before <paramref name="other" />, and a
    ///     positive number when this sorts after it. Zero when no one of the two sorts
    ///     before the other.
    /// </returns>
    /// <remarks>
    ///     No value sorts before each value. That is how
    ///     <see cref="Comparer{T}.Default" /> puts a <see cref="System.Nullable{T}" />
    ///     in order, thus it is the answer with the fewest surprises. This puts two
    ///     instances that each have a value in order by
    ///     <see cref="Comparer{T}.Default" /> for <typeparamref name="T" />, which
    ///     throws when <typeparamref name="T" /> has no ordering. That is the same
    ///     failure, at the same point, as an order of bare <typeparamref name="T" />
    ///     values gives.
    ///     This reads <see cref="Comparer{T}.Default" /> where
    ///     <see cref="op_Equality" /> reads <see cref="EqualityComparer{T}.Default" />
    ///     . Take a type whose ordering and equality disagree, and
    ///     <see cref="string" /> is one: the culture gives its order, and an ordinal
    ///     compare gives its equality. Thus, a zero result here does not have to mean
    ///     that <see cref="op_Equality" /> gives <see langword="true" />. This
    ///     inherits that from those two comparers, and an order of bare
    ///     <typeparamref name="T" /> values does the same.
    ///     There are deliberately no <c>&lt;</c> and <c>&gt;</c> operators to go with
    ///     this.
    ///     <see cref="System.Nullable{T}" /> has them, and they are a trap. They
    ///     answer <see langword="false" /> in the two directions when one side is
    ///     missing, thus <c>!(a &lt; b)</c> stops to mean <c>a &gt;= b</c>. A sort is
    ///     what needs an ordering, and a sort uses this method.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public int CompareTo(Maybe<T> other)
    {
        // This reads the fields and not Match. Match takes two delegates, and each one
        // here captured a value, thus one call allocated two closures. A sort of n
        // values makes approximately n log n calls.
        if (this.hasValue)
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - .NET 4.7.2 and .NET Standard 2.0 did not define
            // these parameters as being nullable as they should have.
            return other.hasValue ? Comparer<T>.Default.Compare(x: this.value!, y: other.value!) : 1;
            // ReSharper restore NullableWarningSuppressionIsUsed
        }

        return other.hasValue ? -1 : 0;
    }

    /// <summary>
    ///     Gives a hash code that agrees with <see cref="op_Equality" />.
    /// </summary>
    /// <returns>A hash code for this instance.</returns>
    public override int GetHashCode()
    {
        unchecked
        {
            int hashCode = this.hasValue.GetHashCode();

            if (this.value is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T>.Default.GetHashCode(this.value);
            }

            return hashCode;
        }
    }

    /// <summary>
    ///     Returns a readable description of this instance, for diagnostics.
    /// </summary>
    /// <returns>
    ///     <c>{Some: value}</c> when there is a value, and <c>{None}</c> when one is
    ///     not.
    /// </returns>
    public override string ToString() =>
        this.Match(onSome: static v => $"{{Some: {v}}}", onNone: static () => "{None}");
}
