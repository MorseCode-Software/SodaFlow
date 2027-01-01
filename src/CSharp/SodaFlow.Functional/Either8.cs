using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Functional;

/// <summary>
///     A value which is one of eight possibilities.
/// </summary>
/// <typeparam name="T1">The type of the first possibility.</typeparam>
/// <typeparam name="T2">The type of the second possibility.</typeparam>
/// <typeparam name="T3">The type of the third possibility.</typeparam>
/// <typeparam name="T4">The type of the fourth possibility.</typeparam>
/// <typeparam name="T5">The type of the fifth possibility.</typeparam>
/// <typeparam name="T6">The type of the sixth possibility.</typeparam>
/// <typeparam name="T7">The type of the seventh possibility.</typeparam>
/// <typeparam name="T8">The type of the eighth possibility.</typeparam>
/// <remarks>
///     A discriminated union. The value is one of the eight cases. Which one it is
///     is part of the value, and not something the caller must monitor next to it.
///     There is no property that hands the value out unchecked. Read it with
///     <c>Match</c>, or with one of the helpers on it, thus the code must answer
///     each case.
///     This is a struct, thus <see langword="default" /> exists, but it holds no
///     case. <c>Match</c> throws <see cref="InvalidOperationException" /> for it,
///     and each other member that reads the value throws for it too. A default
///     instance is equal to a default instance and to no other.
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public readonly struct Either<T1, T2, T3, T4, T5, T6, T7, T8>
    : IEitherOfEight, IEquatable<Either<T1, T2, T3, T4, T5, T6, T7, T8>>
{
    private readonly int valueType;
    private readonly T1? value1;
    private readonly T2? value2;
    private readonly T3? value3;
    private readonly T4? value4;
    private readonly T5? value5;
    private readonly T6? value6;
    private readonly T7? value7;
    private readonly T8? value8;

    internal Either(
        int valueType,
        T1? value1,
        T2? value2,
        T3? value3,
        T4? value4,
        T5? value5,
        T6? value6,
        T7? value7,
        T8? value8)
    {
        this.valueType = valueType;
        this.value1 = value1;
        this.value2 = value2;
        this.value3 = value3;
        this.value4 = value4;
        this.value5 = value5;
        this.value6 = value6;
        this.value7 = value7;
        this.value8 = value8;
    }

    #region Type Constructors

    /// <summary>
    ///     Creates an either holding the given value as its first case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its first case.</returns>
    /// <remarks>
    ///     <see cref="Either.First{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> First(T1 value) =>
        new(
            valueType: 1,
            value1: value,
            value2: default,
            value3: default,
            value4: default,
            value5: default,
            value6: default,
            value7: default,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its second case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its second case.</returns>
    /// <remarks>
    ///     <see cref="Either.Second{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Second(T2 value) =>
        new(
            valueType: 2,
            value1: default,
            value2: value,
            value3: default,
            value4: default,
            value5: default,
            value6: default,
            value7: default,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its third case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its third case.</returns>
    /// <remarks>
    ///     <see cref="Either.Third{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Third(T3 value) =>
        new(
            valueType: 3,
            value1: default,
            value2: default,
            value3: value,
            value4: default,
            value5: default,
            value6: default,
            value7: default,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its fourth case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its fourth case.</returns>
    /// <remarks>
    ///     <see cref="Either.Fourth{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Fourth(T4 value) =>
        new(
            valueType: 4,
            value1: default,
            value2: default,
            value3: default,
            value4: value,
            value5: default,
            value6: default,
            value7: default,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its fifth case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its fifth case.</returns>
    /// <remarks>
    ///     <see cref="Either.Fifth{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Fifth(T5 value) =>
        new(
            valueType: 5,
            value1: default,
            value2: default,
            value3: default,
            value4: default,
            value5: value,
            value6: default,
            value7: default,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its sixth case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its sixth case.</returns>
    /// <remarks>
    ///     <see cref="Either.Sixth{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Sixth(T6 value) =>
        new(
            valueType: 6,
            value1: default,
            value2: default,
            value3: default,
            value4: default,
            value5: default,
            value6: value,
            value7: default,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its seventh case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its seventh case.</returns>
    /// <remarks>
    ///     <see cref="Either.Seventh{T}" /> is usually more convenient, since it
    ///     leaves the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Seventh(T7 value) =>
        new(
            valueType: 7,
            value1: default,
            value2: default,
            value3: default,
            value4: default,
            value5: default,
            value6: default,
            value7: value,
            value8: default);

    /// <summary>
    ///     Creates an either holding the given value as its eighth case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its eighth case.</returns>
    /// <remarks>
    ///     <see cref="Either.Eighth{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2, T3, T4, T5, T6, T7, T8> Eighth(T8 value) =>
        new(
            valueType: 8,
            value1: default,
            value2: default,
            value3: default,
            value4: default,
            value5: default,
            value6: default,
            value7: default,
            value8: value);

    #endregion

    #region Base Functionality

    T IEitherOfEight.Match<T>(
        Func<object?, T> onFirst,
        Func<object?, T> onSecond,
        Func<object?, T> onThird,
        Func<object?, T> onFourth,
        Func<object?, T> onFifth,
        Func<object?, T> onSixth,
        Func<object?, T> onSeventh,
        Func<object?, T> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.valueType switch
        {
            1 => onFirst(this.value1),
            2 => onSecond(this.value2),
            3 => onThird(this.value3),
            4 => onFourth(this.value4),
            5 => onFifth(this.value5),
            6 => onSixth(this.value6),
            7 => onSeventh(this.value7),
            8 => onEighth(this.value8),
            _ => throw Either.NoCase()
        };
    }

    object IEither.GetValueAsObject() => Either.GetValueAs<object>().From(this);

    /// <summary>
    ///     Runs one of the eight functions depending on which case is held, and
    ///     returns its result.
    /// </summary>
    /// <typeparam name="T">The type each of the functions returns.</typeparam>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <param name="onThird">Run with the value when the third case is held.</param>
    /// <param name="onFourth">Run with the value when the fourth case is held.</param>
    /// <param name="onFifth">Run with the value when the fifth case is held.</param>
    /// <param name="onSixth">Run with the value when the sixth case is held.</param>
    /// <param name="onSeventh">Run with the value when the seventh case is held.</param>
    /// <param name="onEighth">Run with the value when the eighth case is held.</param>
    /// <returns>Whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls one function of the set, and it calls that function before
    ///     this method returns.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     This instance is a default instance, which holds no case.
    /// </exception>
    public T Match<T>(
        [InstantHandle] Func<T1, T> onFirst,
        [InstantHandle] Func<T2, T> onSecond,
        [InstantHandle] Func<T3, T> onThird,
        [InstantHandle] Func<T4, T> onFourth,
        [InstantHandle] Func<T5, T> onFifth,
        [InstantHandle] Func<T6, T> onSixth,
        [InstantHandle] Func<T7, T> onSeventh,
        [InstantHandle] Func<T8, T> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - valueType determined that the respective field is
            // non-null within its switch expression
            1 => onFirst(this.value1!),
            2 => onSecond(this.value2!),
            3 => onThird(this.value3!),
            4 => onFourth(this.value4!),
            5 => onFifth(this.value5!),
            6 => onSixth(this.value6!),
            7 => onSeventh(this.value7!),
            8 => onEighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Runs one of the eight functions depending on which case is held, gives it a
    ///     state, and returns its result.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type each of the functions returns.</typeparam>
    /// <param name="state">A value that this method gives to the function that it runs.</param>
    /// <param name="onFirst">
    ///     Run with the state and the value when the first case is held.
    /// </param>
    /// <param name="onSecond">
    ///     Run with the state and the value when the second case is held.
    /// </param>
    /// <param name="onThird">
    ///     Run with the state and the value when the third case is held.
    /// </param>
    /// <param name="onFourth">
    ///     Run with the state and the value when the fourth case is held.
    /// </param>
    /// <param name="onFifth">
    ///     Run with the state and the value when the fifth case is held.
    /// </param>
    /// <param name="onSixth">
    ///     Run with the state and the value when the sixth case is held.
    /// </param>
    /// <param name="onSeventh">
    ///     Run with the state and the value when the seventh case is held.
    /// </param>
    /// <param name="onEighth">
    ///     Run with the state and the value when the eighth case is held.
    /// </param>
    /// <returns>Whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    /// <remarks>
    ///     For performance, give each local that a lambda reads as
    ///     <paramref name="state" />, and make each lambda static. Use a tuple for a
    ///     state of more than one value.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     This instance is a default instance, which holds no case.
    /// </exception>
    public T Match<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T1, T> onFirst,
        [InstantHandle] Func<TState, T2, T> onSecond,
        [InstantHandle] Func<TState, T3, T> onThird,
        [InstantHandle] Func<TState, T4, T> onFourth,
        [InstantHandle] Func<TState, T5, T> onFifth,
        [InstantHandle] Func<TState, T6, T> onSixth,
        [InstantHandle] Func<TState, T7, T> onSeventh,
        [InstantHandle] Func<TState, T8, T> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - The case number tells which field holds
            // a value.
            1 => onFirst(arg1: state, arg2: this.value1!),
            2 => onSecond(arg1: state, arg2: this.value2!),
            3 => onThird(arg1: state, arg2: this.value3!),
            4 => onFourth(arg1: state, arg2: this.value4!),
            5 => onFifth(arg1: state, arg2: this.value5!),
            6 => onSixth(arg1: state, arg2: this.value6!),
            7 => onSeventh(arg1: state, arg2: this.value7!),
            8 => onEighth(arg1: state, arg2: this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    #endregion

    #region Helper Methods

    /// <summary>
    ///     Runs one of the eight actions depending on which case is held.
    /// </summary>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <param name="onThird">Run with the value when the third case is held.</param>
    /// <param name="onFourth">Run with the value when the fourth case is held.</param>
    /// <param name="onFifth">Run with the value when the fifth case is held.</param>
    /// <param name="onSixth">Run with the value when the sixth case is held.</param>
    /// <param name="onSeventh">Run with the value when the seventh case is held.</param>
    /// <param name="onEighth">Run with the value when the eighth case is held.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    public void MatchVoid(
        [InstantHandle] Action<T1> onFirst,
        [InstantHandle] Action<T2> onSecond,
        [InstantHandle] Action<T3> onThird,
        [InstantHandle] Action<T4> onFourth,
        [InstantHandle] Action<T5> onFifth,
        [InstantHandle] Action<T6> onSixth,
        [InstantHandle] Action<T7> onSeventh,
        [InstantHandle] Action<T8> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        switch (this.valueType)
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            case 1:
                onFirst(this.value1!);

                break;

            case 2:
                onSecond(this.value2!);

                break;

            case 3:
                onThird(this.value3!);

                break;

            case 4:
                onFourth(this.value4!);

                break;

            case 5:
                onFifth(this.value5!);

                break;

            case 6:
                onSixth(this.value6!);

                break;

            case 7:
                onSeventh(this.value7!);

                break;

            case 8:
                onEighth(this.value8!);

                break;

            // ReSharper restore NullableWarningSuppressionIsUsed
            default:
                throw Either.NoCase();
        }
    }

    /// <summary>
    ///     Runs one of the eight actions depending on which case is held, and gives it a
    ///     state.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <param name="state">A value that this method gives to the action that it runs.</param>
    /// <param name="onFirst">
    ///     Run with the state and the value when the first case is held.
    /// </param>
    /// <param name="onSecond">
    ///     Run with the state and the value when the second case is held.
    /// </param>
    /// <param name="onThird">
    ///     Run with the state and the value when the third case is held.
    /// </param>
    /// <param name="onFourth">
    ///     Run with the state and the value when the fourth case is held.
    /// </param>
    /// <param name="onFifth">
    ///     Run with the state and the value when the fifth case is held.
    /// </param>
    /// <param name="onSixth">
    ///     Run with the state and the value when the sixth case is held.
    /// </param>
    /// <param name="onSeventh">
    ///     Run with the state and the value when the seventh case is held.
    /// </param>
    /// <param name="onEighth">
    ///     Run with the state and the value when the eighth case is held.
    /// </param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    /// <remarks>
    ///     For performance, give each local that a lambda reads as
    ///     <paramref name="state" />, and make each lambda static. Use a tuple for a
    ///     state of more than one value.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    ///     This instance is a default instance, which holds no case.
    /// </exception>
    public void MatchVoid<TState>(
        TState state,
        [InstantHandle] Action<TState, T1> onFirst,
        [InstantHandle] Action<TState, T2> onSecond,
        [InstantHandle] Action<TState, T3> onThird,
        [InstantHandle] Action<TState, T4> onFourth,
        [InstantHandle] Action<TState, T5> onFifth,
        [InstantHandle] Action<TState, T6> onSixth,
        [InstantHandle] Action<TState, T7> onSeventh,
        [InstantHandle] Action<TState, T8> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        switch (this.valueType)
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - The case number tells which field holds
            // a value.
            case 1:
                onFirst(arg1: state, arg2: this.value1!);

                break;

            case 2:
                onSecond(arg1: state, arg2: this.value2!);

                break;

            case 3:
                onThird(arg1: state, arg2: this.value3!);

                break;

            case 4:
                onFourth(arg1: state, arg2: this.value4!);

                break;

            case 5:
                onFifth(arg1: state, arg2: this.value5!);

                break;

            case 6:
                onSixth(arg1: state, arg2: this.value6!);

                break;

            case 7:
                onSeventh(arg1: state, arg2: this.value7!);

                break;

            case 8:
                onEighth(arg1: state, arg2: this.value8!);

                break;

            // ReSharper restore NullableWarningSuppressionIsUsed
            default:
                throw Either.NoCase();
        }
    }

    /// <summary>
    ///     Runs one of the eight asynchronous functions depending on which case is
    ///     held, and returns its result.
    /// </summary>
    /// <typeparam name="T">The type each of the functions produces.</typeparam>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <param name="onThird">Run with the value when the third case is held.</param>
    /// <param name="onFourth">Run with the value when the fourth case is held.</param>
    /// <param name="onFifth">Run with the value when the fifth case is held.</param>
    /// <param name="onSixth">Run with the value when the sixth case is held.</param>
    /// <param name="onSeventh">Run with the value when the seventh case is held.</param>
    /// <param name="onEighth">Run with the value when the eighth case is held.</param>
    /// <returns>The task returned by whichever function was run.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    /// <remarks>
    ///     Only the selected function runs. The task from this call is its task, and
    ///     not a wrapper.
    /// </remarks>
    public Task<T> MatchAsync<T>(
        [InstantHandle] Func<T1, Task<T>> onFirst,
        [InstantHandle] Func<T2, Task<T>> onSecond,
        [InstantHandle] Func<T3, Task<T>> onThird,
        [InstantHandle] Func<T4, Task<T>> onFourth,
        [InstantHandle] Func<T5, Task<T>> onFifth,
        [InstantHandle] Func<T6, Task<T>> onSixth,
        [InstantHandle] Func<T7, Task<T>> onSeventh,
        [InstantHandle] Func<T8, Task<T>> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.Match(
            onFirst: onFirst,
            onSecond: onSecond,
            onThird: onThird,
            onFourth: onFourth,
            onFifth: onFifth,
            onSixth: onSixth,
            onSeventh: onSeventh,
            onEighth: onEighth);
    }

    /// <summary>
    ///     Runs one of the eight asynchronous actions depending on which case is held.
    /// </summary>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <param name="onThird">Run with the value when the third case is held.</param>
    /// <param name="onFourth">Run with the value when the fourth case is held.</param>
    /// <param name="onFifth">Run with the value when the fifth case is held.</param>
    /// <param name="onSixth">Run with the value when the sixth case is held.</param>
    /// <param name="onSeventh">Run with the value when the seventh case is held.</param>
    /// <param name="onEighth">Run with the value when the eighth case is held.</param>
    /// <returns>A task that completes at the end of the selected action.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    public Task MatchVoidAsync(
        [InstantHandle] Func<T1, Task> onFirst,
        [InstantHandle] Func<T2, Task> onSecond,
        [InstantHandle] Func<T3, Task> onThird,
        [InstantHandle] Func<T4, Task> onFourth,
        [InstantHandle] Func<T5, Task> onFifth,
        [InstantHandle] Func<T6, Task> onSixth,
        [InstantHandle] Func<T7, Task> onSeventh,
        [InstantHandle] Func<T8, Task> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - The case number tells which field holds a value.
            1 => AsyncActions.Run(action: onFirst, value: this.value1!),
            2 => AsyncActions.Run(action: onSecond, value: this.value2!),
            3 => AsyncActions.Run(action: onThird, value: this.value3!),
            4 => AsyncActions.Run(action: onFourth, value: this.value4!),
            5 => AsyncActions.Run(action: onFifth, value: this.value5!),
            6 => AsyncActions.Run(action: onSixth, value: this.value6!),
            7 => AsyncActions.Run(action: onSeventh, value: this.value7!),
            8 => AsyncActions.Run(action: onEighth, value: this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Runs one of the eight asynchronous actions depending on which case is held.
    /// </summary>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <param name="onThird">Run with the value when the third case is held.</param>
    /// <param name="onFourth">Run with the value when the fourth case is held.</param>
    /// <param name="onFifth">Run with the value when the fifth case is held.</param>
    /// <param name="onSixth">Run with the value when the sixth case is held.</param>
    /// <param name="onSeventh">Run with the value when the seventh case is held.</param>
    /// <param name="onEighth">Run with the value when the eighth case is held.</param>
    /// <returns>A task that completes at the end of the selected action.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" />, <paramref name="onSecond" />,
    ///     <paramref name="onThird" />, <paramref name="onFourth" />,
    ///     <paramref name="onFifth" />, <paramref name="onSixth" />,
    ///     <paramref name="onSeventh" />, or <paramref name="onEighth" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is an obsolete name for <see cref="MatchVoidAsync" />, and it calls
    ///     that method. The next major version removes it.
    /// </remarks>
    [Obsolete("Use MatchVoidAsync. The next major version removes MatchAsyncVoid.")]
    public Task MatchAsyncVoid(
        [InstantHandle] Func<T1, Task> onFirst,
        [InstantHandle] Func<T2, Task> onSecond,
        [InstantHandle] Func<T3, Task> onThird,
        [InstantHandle] Func<T4, Task> onFourth,
        [InstantHandle] Func<T5, Task> onFifth,
        [InstantHandle] Func<T6, Task> onSixth,
        [InstantHandle] Func<T7, Task> onSeventh,
        [InstantHandle] Func<T8, Task> onEighth) =>
        this.MatchVoidAsync(onFirst: onFirst, onSecond: onSecond, onThird: onThird, onFourth: onFourth, onFifth: onFifth, onSixth: onSixth, onSeventh: onSeventh, onEighth: onEighth);

    /// <summary>
    ///     Transforms the value if this holds the first case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the first case becomes.</typeparam>
    /// <param name="f">The function to transform the first case with.</param>
    /// <returns>
    ///     An either whose first case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the first case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the first case.
    /// </remarks>
    public Either<T, T2, T3, T4, T5, T6, T7, T8> MapFirst<T>([InstantHandle] Func<T1, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T, T2, T3, T4, T5, T6, T7, T8>.First(f(this.value1!)),
            2 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Second(this.value2!),
            3 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Third(this.value3!),
            4 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     first case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the first case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the first case.
    /// </param>
    /// <returns>
    ///     An either whose first case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the first case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the first case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T, T2, T3, T4, T5, T6, T7, T8> MapFirst<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T1, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T, T2, T3, T4, T5, T6, T7, T8>.First(f(arg1: state, arg2: this.value1!)),
            2 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Second(this.value2!),
            3 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Third(this.value3!),
            4 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T, T2, T3, T4, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the second case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the second case becomes.</typeparam>
    /// <param name="f">The function to transform the second case with.</param>
    /// <returns>
    ///     An either whose second case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the second case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the second case.
    /// </remarks>
    public Either<T1, T, T3, T4, T5, T6, T7, T8> MapSecond<T>([InstantHandle] Func<T2, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T, T3, T4, T5, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Second(f(this.value2!)),
            3 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Third(this.value3!),
            4 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     second case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the second case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the second case.
    /// </param>
    /// <returns>
    ///     An either whose second case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the second case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the second case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T, T3, T4, T5, T6, T7, T8> MapSecond<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T2, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T, T3, T4, T5, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Second(f(arg1: state, arg2: this.value2!)),
            3 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Third(this.value3!),
            4 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T, T3, T4, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the third case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the third case becomes.</typeparam>
    /// <param name="f">The function to transform the third case with.</param>
    /// <returns>
    ///     An either whose third case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the third case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the third case.
    /// </remarks>
    public Either<T1, T2, T, T4, T5, T6, T7, T8> MapThird<T>([InstantHandle] Func<T3, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T, T4, T5, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Third(f(this.value3!)),
            4 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     third case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the third case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the third case.
    /// </param>
    /// <returns>
    ///     An either whose third case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the third case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the third case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T2, T, T4, T5, T6, T7, T8> MapThird<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T3, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T, T4, T5, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Third(f(arg1: state, arg2: this.value3!)),
            4 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T, T4, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the fourth case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the fourth case becomes.</typeparam>
    /// <param name="f">The function to transform the fourth case with.</param>
    /// <returns>
    ///     An either whose fourth case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the fourth case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the fourth case.
    /// </remarks>
    public Either<T1, T2, T3, T, T5, T6, T7, T8> MapFourth<T>([InstantHandle] Func<T4, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T, T5, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Fourth(f(this.value4!)),
            5 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     fourth case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the fourth case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the fourth case.
    /// </param>
    /// <returns>
    ///     An either whose fourth case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the fourth case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the fourth case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T2, T3, T, T5, T6, T7, T8> MapFourth<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T4, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T, T5, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Fourth(f(arg1: state, arg2: this.value4!)),
            5 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T, T5, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the fifth case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the fifth case becomes.</typeparam>
    /// <param name="f">The function to transform the fifth case with.</param>
    /// <returns>
    ///     An either whose fifth case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the fifth case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the fifth case.
    /// </remarks>
    public Either<T1, T2, T3, T4, T, T6, T7, T8> MapFifth<T>([InstantHandle] Func<T5, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Fifth(f(this.value5!)),
            6 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     fifth case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the fifth case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the fifth case.
    /// </param>
    /// <returns>
    ///     An either whose fifth case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the fifth case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the fifth case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T2, T3, T4, T, T6, T7, T8> MapFifth<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T5, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T, T6, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Fifth(f(arg1: state, arg2: this.value5!)),
            6 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T4, T, T6, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the sixth case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the sixth case becomes.</typeparam>
    /// <param name="f">The function to transform the sixth case with.</param>
    /// <returns>
    ///     An either whose sixth case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the sixth case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the sixth case.
    /// </remarks>
    public Either<T1, T2, T3, T4, T5, T, T7, T8> MapSixth<T>([InstantHandle] Func<T6, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T5, T, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Sixth(f(this.value6!)),
            7 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     sixth case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the sixth case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the sixth case.
    /// </param>
    /// <returns>
    ///     An either whose sixth case has type <typeparamref name="T" />. It holds the
    ///     result of <paramref name="f" /> if this held the sixth case, and otherwise
    ///     the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the sixth case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T2, T3, T4, T5, T, T7, T8> MapSixth<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T6, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T5, T, T7, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Sixth(f(arg1: state, arg2: this.value6!)),
            7 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T4, T5, T, T7, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the seventh case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the seventh case becomes.</typeparam>
    /// <param name="f">The function to transform the seventh case with.</param>
    /// <returns>
    ///     An either whose seventh case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the seventh case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the seventh case.
    /// </remarks>
    public Either<T1, T2, T3, T4, T5, T6, T, T8> MapSeventh<T>([InstantHandle] Func<T7, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T5, T6, T, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Seventh(f(this.value7!)),
            8 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     seventh case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the seventh case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the seventh case.
    /// </param>
    /// <returns>
    ///     An either whose seventh case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the seventh case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the seventh case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T2, T3, T4, T5, T6, T, T8> MapSeventh<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T7, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T5, T6, T, T8>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Seventh(f(arg1: state, arg2: this.value7!)),
            8 => Either<T1, T2, T3, T4, T5, T6, T, T8>.Eighth(this.value8!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value if this holds the eighth case, and passes each other
    ///     case through unchanged.
    /// </summary>
    /// <typeparam name="T">The type that the eighth case becomes.</typeparam>
    /// <param name="f">The function to transform the eighth case with.</param>
    /// <returns>
    ///     An either whose eighth case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the eighth case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the eighth case.
    /// </remarks>
    public Either<T1, T2, T3, T4, T5, T6, T7, T> MapEighth<T>([InstantHandle] Func<T8, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T5, T6, T7, T>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Eighth(f(this.value8!)),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Transforms the value with the given function and a state if this holds the
    ///     eighth case, and passes each other case through unchanged.
    /// </summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="T">The type that the eighth case becomes.</typeparam>
    /// <param name="state">A value that this method gives to the function.</param>
    /// <param name="f">
    ///     Run with the state and the value when this holds the eighth case.
    /// </param>
    /// <returns>
    ///     An either whose eighth case has type <typeparamref name="T" />. It holds
    ///     the result of <paramref name="f" /> if this held the eighth case, and
    ///     otherwise the same case and value as this.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     This calls <paramref name="f" /> only when this holds the eighth case.
    ///     See <see cref="Match{TState,T}" /> for the purpose of the state.
    /// </remarks>
    public Either<T1, T2, T3, T4, T5, T6, T7, T> MapEighth<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T8, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T2, T3, T4, T5, T6, T7, T>.First(this.value1!),
            2 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Second(this.value2!),
            3 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Third(this.value3!),
            4 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Fourth(this.value4!),
            5 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Fifth(this.value5!),
            6 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Sixth(this.value6!),
            7 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Seventh(this.value7!),
            8 => Either<T1, T2, T3, T4, T5, T6, T7, T>.Eighth(f(arg1: state, arg2: this.value8!)),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Gets the held value if this holds the first case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the first
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T1> TryGetFirst() =>
        this.Match(
            onFirst: Maybe.Some,
            onSecond: static _ => Maybe.None,
            onThird: static _ => Maybe.None,
            onFourth: static _ => Maybe.None,
            onFifth: static _ => Maybe.None,
            onSixth: static _ => Maybe.None,
            onSeventh: static _ => Maybe.None,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the second case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the second
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T2> TryGetSecond() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: Maybe.Some,
            onThird: static _ => Maybe.None,
            onFourth: static _ => Maybe.None,
            onFifth: static _ => Maybe.None,
            onSixth: static _ => Maybe.None,
            onSeventh: static _ => Maybe.None,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the third case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the third
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T3> TryGetThird() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: static _ => Maybe.None,
            onThird: Maybe.Some,
            onFourth: static _ => Maybe.None,
            onFifth: static _ => Maybe.None,
            onSixth: static _ => Maybe.None,
            onSeventh: static _ => Maybe.None,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the fourth case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the fourth
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T4> TryGetFourth() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: static _ => Maybe.None,
            onThird: static _ => Maybe.None,
            onFourth: Maybe.Some,
            onFifth: static _ => Maybe.None,
            onSixth: static _ => Maybe.None,
            onSeventh: static _ => Maybe.None,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the fifth case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the fifth
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T5> TryGetFifth() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: static _ => Maybe.None,
            onThird: static _ => Maybe.None,
            onFourth: static _ => Maybe.None,
            onFifth: Maybe.Some,
            onSixth: static _ => Maybe.None,
            onSeventh: static _ => Maybe.None,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the sixth case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the sixth
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T6> TryGetSixth() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: static _ => Maybe.None,
            onThird: static _ => Maybe.None,
            onFourth: static _ => Maybe.None,
            onFifth: static _ => Maybe.None,
            onSixth: Maybe.Some,
            onSeventh: static _ => Maybe.None,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the seventh case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the seventh
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T7> TryGetSeventh() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: static _ => Maybe.None,
            onThird: static _ => Maybe.None,
            onFourth: static _ => Maybe.None,
            onFifth: static _ => Maybe.None,
            onSixth: static _ => Maybe.None,
            onSeventh: Maybe.Some,
            onEighth: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the eighth case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the eighth
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T8> TryGetEighth() =>
        this.Match(
            onFirst: static _ => Maybe.None,
            onSecond: static _ => Maybe.None,
            onThird: static _ => Maybe.None,
            onFourth: static _ => Maybe.None,
            onFifth: static _ => Maybe.None,
            onSixth: static _ => Maybe.None,
            onSeventh: static _ => Maybe.None,
            onEighth: Maybe.Some);

    /// <summary>
    ///     Gives true when this holds the first case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the first case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetFirst" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsFirst() =>
        this.Match(
            onFirst: static _ => true,
            onSecond: static _ => false,
            onThird: static _ => false,
            onFourth: static _ => false,
            onFifth: static _ => false,
            onSixth: static _ => false,
            onSeventh: static _ => false,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the second case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the second case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetSecond" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsSecond() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => true,
            onThird: static _ => false,
            onFourth: static _ => false,
            onFifth: static _ => false,
            onSixth: static _ => false,
            onSeventh: static _ => false,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the third case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the third case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetThird" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsThird() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => false,
            onThird: static _ => true,
            onFourth: static _ => false,
            onFifth: static _ => false,
            onSixth: static _ => false,
            onSeventh: static _ => false,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the fourth case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the fourth case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetFourth" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsFourth() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => false,
            onThird: static _ => false,
            onFourth: static _ => true,
            onFifth: static _ => false,
            onSixth: static _ => false,
            onSeventh: static _ => false,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the fifth case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the fifth case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetFifth" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsFifth() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => false,
            onThird: static _ => false,
            onFourth: static _ => false,
            onFifth: static _ => true,
            onSixth: static _ => false,
            onSeventh: static _ => false,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the sixth case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the sixth case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetSixth" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsSixth() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => false,
            onThird: static _ => false,
            onFourth: static _ => false,
            onFifth: static _ => false,
            onSixth: static _ => true,
            onSeventh: static _ => false,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the seventh case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the seventh case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetSeventh" />, or <c>Match</c>
    ///     to handle each case.
    /// </remarks>
    [Pure]
    public bool IsSeventh() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => false,
            onThird: static _ => false,
            onFourth: static _ => false,
            onFifth: static _ => false,
            onSixth: static _ => false,
            onSeventh: static _ => true,
            onEighth: static _ => false);

    /// <summary>
    ///     Gives true when this holds the eighth case.
    /// </summary>
    /// <returns>
    ///     <see langword="true" /> if the eighth case is held, and
    ///     <see langword="false" /> otherwise.
    /// </returns>
    /// <remarks>
    ///     To also read the value, use <see cref="TryGetEighth" />, or <c>Match</c> to
    ///     handle each case.
    /// </remarks>
    [Pure]
    public bool IsEighth() =>
        this.Match(
            onFirst: static _ => false,
            onSecond: static _ => false,
            onThird: static _ => false,
            onFourth: static _ => false,
            onFifth: static _ => false,
            onSixth: static _ => false,
            onSeventh: static _ => false,
            onEighth: static _ => true);

    void IEitherOfEight.MatchVoid(
        Action<object?> onFirst,
        Action<object?> onSecond,
        Action<object?> onThird,
        Action<object?> onFourth,
        Action<object?> onFifth,
        Action<object?> onSixth,
        Action<object?> onSeventh,
        Action<object?> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        switch (this.valueType)
        {
            case 1:
                onFirst(this.value1);

                break;

            case 2:
                onSecond(this.value2);

                break;

            case 3:
                onThird(this.value3);

                break;

            case 4:
                onFourth(this.value4);

                break;

            case 5:
                onFifth(this.value5);

                break;

            case 6:
                onSixth(this.value6);

                break;

            case 7:
                onSeventh(this.value7);

                break;

            case 8:
                onEighth(this.value8);

                break;

            default:
                throw Either.NoCase();
        }
    }

    Task<T> IEitherOfEight.MatchAsync<T>(
        Func<object?, Task<T>> onFirst,
        Func<object?, Task<T>> onSecond,
        Func<object?, Task<T>> onThird,
        Func<object?, Task<T>> onFourth,
        Func<object?, Task<T>> onFifth,
        Func<object?, Task<T>> onSixth,
        Func<object?, Task<T>> onSeventh,
        Func<object?, Task<T>> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.Upcast<IEitherOfEight>()
            .Match(
                onFirst: onFirst,
                onSecond: onSecond,
                onThird: onThird,
                onFourth: onFourth,
                onFifth: onFifth,
                onSixth: onSixth,
                onSeventh: onSeventh,
                onEighth: onEighth);
    }

    Task IEitherOfEight.MatchVoidAsync(
        Func<object?, Task> onFirst,
        Func<object?, Task> onSecond,
        Func<object?, Task> onThird,
        Func<object?, Task> onFourth,
        Func<object?, Task> onFifth,
        Func<object?, Task> onSixth,
        Func<object?, Task> onSeventh,
        Func<object?, Task> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.valueType switch
        {
            1 => AsyncActions.Run(action: onFirst, value: this.value1),
            2 => AsyncActions.Run(action: onSecond, value: this.value2),
            3 => AsyncActions.Run(action: onThird, value: this.value3),
            4 => AsyncActions.Run(action: onFourth, value: this.value4),
            5 => AsyncActions.Run(action: onFifth, value: this.value5),
            6 => AsyncActions.Run(action: onSixth, value: this.value6),
            7 => AsyncActions.Run(action: onSeventh, value: this.value7),
            8 => AsyncActions.Run(action: onEighth, value: this.value8),
            _ => throw Either.NoCase()
        };
    }

    Task IEitherOfEight.MatchAsyncVoid(
        Func<object?, Task> onFirst,
        Func<object?, Task> onSecond,
        Func<object?, Task> onThird,
        Func<object?, Task> onFourth,
        Func<object?, Task> onFifth,
        Func<object?, Task> onSixth,
        Func<object?, Task> onSeventh,
        Func<object?, Task> onEighth)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));
        ThrowHelper.ThrowIfNull(argument: onThird, paramName: nameof(onThird));
        ThrowHelper.ThrowIfNull(argument: onFourth, paramName: nameof(onFourth));
        ThrowHelper.ThrowIfNull(argument: onFifth, paramName: nameof(onFifth));
        ThrowHelper.ThrowIfNull(argument: onSixth, paramName: nameof(onSixth));
        ThrowHelper.ThrowIfNull(argument: onSeventh, paramName: nameof(onSeventh));
        ThrowHelper.ThrowIfNull(argument: onEighth, paramName: nameof(onEighth));

        return this.valueType switch
        {
            1 => AsyncActions.Run(action: onFirst, value: this.value1),
            2 => AsyncActions.Run(action: onSecond, value: this.value2),
            3 => AsyncActions.Run(action: onThird, value: this.value3),
            4 => AsyncActions.Run(action: onFourth, value: this.value4),
            5 => AsyncActions.Run(action: onFifth, value: this.value5),
            6 => AsyncActions.Run(action: onSixth, value: this.value6),
            7 => AsyncActions.Run(action: onSeventh, value: this.value7),
            8 => AsyncActions.Run(action: onEighth, value: this.value8),
            _ => throw Either.NoCase()
        };
    }

    #endregion

    /// <summary>
    ///     Changes a value marked for the first position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.First{T}" />.
    /// </param>
    /// <returns>An either holding that value as its first case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.First{T}" /> usable as a replacement
    ///     for this type's own <c>First</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherFirst<T1> value) =>
        First(value.Value);

    /// <summary>
    ///     Changes a value marked for the second position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Second{T}" />.
    /// </param>
    /// <returns>An either holding that value as its second case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Second{T}" /> usable as a replacement
    ///     for this type's own <c>Second</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherSecond<T2> value) =>
        Second(value.Value);

    /// <summary>
    ///     Changes a value marked for the third position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Third{T}" />.
    /// </param>
    /// <returns>An either holding that value as its third case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Third{T}" /> usable as a replacement
    ///     for this type's own <c>Third</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherThird<T3> value) =>
        Third(value.Value);

    /// <summary>
    ///     Changes a value marked for the fourth position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Fourth{T}" />.
    /// </param>
    /// <returns>An either holding that value as its fourth case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Fourth{T}" /> usable as a replacement
    ///     for this type's own <c>Fourth</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherFourth<T4> value) =>
        Fourth(value.Value);

    /// <summary>
    ///     Changes a value marked for the fifth position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Fifth{T}" />.
    /// </param>
    /// <returns>An either holding that value as its fifth case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Fifth{T}" /> usable as a replacement
    ///     for this type's own <c>Fifth</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherFifth<T5> value) =>
        Fifth(value.Value);

    /// <summary>
    ///     Changes a value marked for the sixth position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Sixth{T}" />.
    /// </param>
    /// <returns>An either holding that value as its sixth case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Sixth{T}" /> usable as a replacement
    ///     for this type's own <c>Sixth</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherSixth<T6> value) =>
        Sixth(value.Value);

    /// <summary>
    ///     Changes a value marked for the seventh position into an either of this
    ///     type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Seventh{T}" />.
    /// </param>
    /// <returns>An either holding that value as its seventh case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Seventh{T}" /> usable as a replacement
    ///     for this type's own <c>Seventh</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherSeventh<T7> value) =>
        Seventh(value.Value);

    /// <summary>
    ///     Changes a value marked for the eighth position into an either of this type.
    /// </summary>
    /// <param name="value">
    ///     The marked value, as produced by
    ///     <see cref="Either.Eighth{T}" />.
    /// </param>
    /// <returns>An either holding that value as its eighth case.</returns>
    /// <remarks>
    ///     This is what makes <see cref="Either.Eighth{T}" /> usable as a replacement
    ///     for this type's own <c>Eighth</c>.
    /// </remarks>
    public static implicit operator Either<T1, T2, T3, T4, T5, T6, T7, T8>(Either.EitherEighth<T8> value) =>
        Eighth(value.Value);

    /// <summary>
    ///     Gives true when two instances hold the same case with equal values.
    /// </summary>
    /// <param name="x">The first instance.</param>
    /// <param name="y">The second instance.</param>
    /// <returns>
    ///     <see langword="true" /> if the two hold the same case and the values they
    ///     hold are equal according to <see cref="EqualityComparer{T}.Default" />.
    /// </returns>
    public static bool operator ==(
        Either<T1, T2, T3, T4, T5, T6, T7, T8> x,
        Either<T1, T2, T3, T4, T5, T6, T7, T8> y) =>
        x.valueType == y.valueType
        // ReSharper disable NullableWarningSuppressionIsUsed - .NET 4.7.2 and .NET Standard 2.0 did not define these
        // parameters as being nullable as they should have.
        && EqualityComparer<T1>.Default.Equals(x: x.value1!, y: y.value1!)
        && EqualityComparer<T2>.Default.Equals(x: x.value2!, y: y.value2!)
        && EqualityComparer<T3>.Default.Equals(x: x.value3!, y: y.value3!)
        && EqualityComparer<T4>.Default.Equals(x: x.value4!, y: y.value4!)
        && EqualityComparer<T5>.Default.Equals(x: x.value5!, y: y.value5!)
        && EqualityComparer<T6>.Default.Equals(x: x.value6!, y: y.value6!)
        && EqualityComparer<T7>.Default.Equals(x: x.value7!, y: y.value7!)
        && EqualityComparer<T8>.Default.Equals(x: x.value8!, y: y.value8!);
    // ReSharper restore NullableWarningSuppressionIsUsed

    /// <summary>
    ///     Gives true when two instances are different. This negates
    ///     <see cref="op_Equality" />.
    /// </summary>
    /// <param name="x">The first instance.</param>
    /// <param name="y">The second instance.</param>
    /// <returns>
    ///     <see langword="true" /> if the two hold different cases, or hold the same
    ///     case with values which are not equal.
    /// </returns>
    public static bool operator !=(
        Either<T1, T2, T3, T4, T5, T6, T7, T8> x,
        Either<T1, T2, T3, T4, T5, T6, T7, T8> y) =>
        !(x == y);

    /// <summary>
    ///     Gives true when the given object is an either of this same type which is
    ///     equal to this one.
    /// </summary>
    /// <param name="obj">The object to compare against.</param>
    /// <returns>
    ///     <see langword="true" /> if <paramref name="obj" /> is an either of the same
    ///     type which <see cref="op_Equality" /> considers equal to this one.
    /// </returns>
    /// <remarks>
    ///     An either is never equal to the bare value it holds, only to a second
    ///     either.
    /// </remarks>
    public override bool Equals(object? obj) => obj is Either<T1, T2, T3, T4, T5, T6, T7, T8> e && this == e;

    /// <summary>
    ///     Gives true when the given instance is equal to this one.
    /// </summary>
    /// <param name="other">The instance to compare against.</param>
    /// <returns>
    ///     <see langword="true" /> if <see cref="op_Equality" /> considers the two
    ///     equal.
    /// </returns>
    /// <remarks>
    ///     The same compare as <see cref="op_Equality" />, with the name that
    ///     <see cref="EqualityComparer{T}.Default" /> looks for.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    public bool Equals(Either<T1, T2, T3, T4, T5, T6, T7, T8> other) => this == other;

    /// <summary>
    ///     Gives a hash code that agrees with <see cref="op_Equality" />.
    /// </summary>
    /// <returns>A hash code for this instance.</returns>
    public override int GetHashCode()
    {
        unchecked
        {
            int hashCode = this.valueType;

            if (this.value1 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T1>.Default.GetHashCode(this.value1);
            }

            if (this.value2 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T2>.Default.GetHashCode(this.value2);
            }

            if (this.value3 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T3>.Default.GetHashCode(this.value3);
            }

            if (this.value4 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T4>.Default.GetHashCode(this.value4);
            }

            if (this.value5 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T5>.Default.GetHashCode(this.value5);
            }

            if (this.value6 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T6>.Default.GetHashCode(this.value6);
            }

            if (this.value7 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T7>.Default.GetHashCode(this.value7);
            }

            if (this.value8 is not null)
            {
                hashCode = (hashCode * 397) ^ EqualityComparer<T8>.Default.GetHashCode(this.value8);
            }

            return hashCode;
        }
    }

    /// <summary>
    ///     Returns a readable description of this instance, for diagnostics.
    /// </summary>
    /// <returns>
    ///     The name of the case held, followed by the value it holds. A default
    ///     instance holds no case and is not a valid value. It gives
    ///     <c>{Invalid: default Either}</c>, which no valid value gives.
    /// </returns>
    /// <remarks>
    ///     This does not throw for a default instance, where <c>Match</c> throws. A
    ///     description is for diagnostics, such as the message of a failed
    ///     assertion, and a default instance is the case where one is necessary.
    /// </remarks>
    public override string ToString() =>
        this.valueType == 0
            ? "{Invalid: default Either}"
            : this.Match(
                onFirst: static v1 => $"First: {v1}",
                onSecond: static v2 => $"Second: {v2}",
                onThird: static v3 => $"Third: {v3}",
                onFourth: static v4 => $"Fourth: {v4}",
                onFifth: static v5 => $"Fifth: {v5}",
                onSixth: static v6 => $"Sixth: {v6}",
                onSeventh: static v7 => $"Seventh: {v7}",
                onEighth: static v8 => $"Eighth: {v8}");
}
