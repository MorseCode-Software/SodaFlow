using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Functional;

/// <summary>
///     Constructors for the <see cref="Either{T1,T2}" /> family with no type
///     argument in the code.
/// </summary>
/// <remarks>
///     The name of an either holds all of its cases, thus a construction of one
///     directly repeats types that the code around it gives. The constructors here
///     give a small value with a mark for its position. That value changes
///     implicitly into the either that the code needs.
/// </remarks>
[PublicAPI]
public static class Either
{
    /// <summary>
    ///     Marks a value as belonging in the first position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose first type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>First</c> of the
    ///     either.
    /// </remarks>
    public static EitherFirst<T> First<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the second position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose second type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Second</c> of the
    ///     either.
    /// </remarks>
    public static EitherSecond<T> Second<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the third position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose third type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Third</c> of the
    ///     either.
    /// </remarks>
    public static EitherThird<T> Third<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the fourth position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose fourth type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Fourth</c> of the
    ///     either.
    /// </remarks>
    public static EitherFourth<T> Fourth<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the fifth position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose fifth type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Fifth</c> of the
    ///     either.
    /// </remarks>
    public static EitherFifth<T> Fifth<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the sixth position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose sixth type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Sixth</c> of the
    ///     either.
    /// </remarks>
    public static EitherSixth<T> Sixth<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the seventh position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose seventh type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Seventh</c> of
    ///     the either.
    /// </remarks>
    public static EitherSeventh<T> Seventh<T>(T value) => new(value);

    /// <summary>
    ///     Marks a value as belonging in the eighth position of an either.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>
    ///     A marked value which changes implicitly into any either whose eighth type
    ///     argument is <typeparamref name="T" />.
    /// </returns>
    /// <remarks>
    ///     This is what lets code give an either as a result or a value, with no name
    ///     for all of its type arguments. The marked value carries only the position
    ///     and the value, and the conversion at the assignment or the return gives the
    ///     others. Where no such conversion is available, use the <c>Eighth</c> of the
    ///     either.
    /// </remarks>
    public static EitherEighth<T> Eighth<T>(T value) => new(value);

    /// <summary>
    ///     Begins a call which collapses an either whose cases all derive from
    ///     <typeparamref name="T" /> down to a single <typeparamref name="T" />.
    /// </summary>
    /// <typeparam name="T">The type that the cases become.</typeparam>
    /// <returns>
    ///     A helper whose <c>From</c> overloads have the either as a parameter and do
    ///     this change.
    /// </returns>
    /// <remarks>
    ///     Written in two calls, <c>Either.GetValueAs&lt;TCommon&gt;().From(e)</c>,
    ///     because C# cannot specify one type argument and infer the others in one
    ///     call.
    /// </remarks>
    public static GetValueAsHelper<T> GetValueAs<T>() => GetValueAsHelper<T>.Instance;

    /// <summary>
    ///     A value marked as belonging in the first position of an either, as produced
    ///     by <see cref="Either.First{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its first position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherFirst<T>
    {
        internal EitherFirst(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the second position of an either, as
    ///     produced by <see cref="Either.Second{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its second position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherSecond<T>
    {
        internal EitherSecond(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the third position of an either, as produced
    ///     by <see cref="Either.Third{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its third position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherThird<T>
    {
        internal EitherThird(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the fourth position of an either, as
    ///     produced by <see cref="Either.Fourth{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its fourth position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherFourth<T>
    {
        internal EitherFourth(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the fifth position of an either, as produced
    ///     by <see cref="Either.Fifth{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its fifth position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherFifth<T>
    {
        internal EitherFifth(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the sixth position of an either, as produced
    ///     by <see cref="Either.Sixth{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its sixth position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherSixth<T>
    {
        internal EitherSixth(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the seventh position of an either, as
    ///     produced by <see cref="Either.Seventh{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its seventh position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherSeventh<T>
    {
        internal EitherSeventh(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     A value marked as belonging in the eighth position of an either, as
    ///     produced by <see cref="Either.Eighth{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the marked value.</typeparam>
    /// <remarks>
    ///     Has nothing usable of its own. Code changes it implicitly into an either
    ///     which has this type in its eighth position.    /// </remarks>
    [PublicAPI]
    public readonly struct EitherEighth<T>
    {
        internal EitherEighth(T value) => this.Value = value;

        internal T Value { get; }
    }

    /// <summary>
    ///     The second half of <see cref="Either.GetValueAs{T}" />, holding the
    ///     overloads which do the collapsing.
    /// </summary>
    /// <typeparam name="T">The type that each case of the either becomes.</typeparam>
    [PublicAPI]
    public class GetValueAsHelper<T>
    {
        internal static readonly GetValueAsHelper<T> Instance = new();

        private GetValueAsHelper()
        {
        }

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2>(Either<T1, T2> a)
            where T1 : T
            where T2 : T =>
            a.Match<T>(onFirst: static v1 => v1, onSecond: static v2 => v2);

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T3">
        ///     The type of the third case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2, T3>(Either<T1, T2, T3> a)
            where T1 : T
            where T2 : T
            where T3 : T =>
            a.Match<T>(onFirst: static v1 => v1, onSecond: static v2 => v2, onThird: static v3 => v3);

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T3">
        ///     The type of the third case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T4">
        ///     The type of the fourth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2, T3, T4>(Either<T1, T2, T3, T4> a)
            where T1 : T
            where T2 : T
            where T3 : T
            where T4 : T =>
            a.Match<T>(
                onFirst: static v1 => v1,
                onSecond: static v2 => v2,
                onThird: static v3 => v3,
                onFourth: static v4 => v4);

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T3">
        ///     The type of the third case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T4">
        ///     The type of the fourth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T5">
        ///     The type of the fifth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2, T3, T4, T5>(Either<T1, T2, T3, T4, T5> a)
            where T1 : T
            where T2 : T
            where T3 : T
            where T4 : T
            where T5 : T =>
            a.Match<T>(
                onFirst: static v1 => v1,
                onSecond: static v2 => v2,
                onThird: static v3 => v3,
                onFourth: static v4 => v4,
                onFifth: static v5 => v5);

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T3">
        ///     The type of the third case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T4">
        ///     The type of the fourth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T5">
        ///     The type of the fifth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T6">
        ///     The type of the sixth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2, T3, T4, T5, T6>(Either<T1, T2, T3, T4, T5, T6> a)
            where T1 : T
            where T2 : T
            where T3 : T
            where T4 : T
            where T5 : T
            where T6 : T =>
            a.Match<T>(
                onFirst: static v1 => v1,
                onSecond: static v2 => v2,
                onThird: static v3 => v3,
                onFourth: static v4 => v4,
                onFifth: static v5 => v5,
                onSixth: static v6 => v6);

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T3">
        ///     The type of the third case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T4">
        ///     The type of the fourth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T5">
        ///     The type of the fifth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T6">
        ///     The type of the sixth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T7">
        ///     The type of the seventh case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2, T3, T4, T5, T6, T7>(Either<T1, T2, T3, T4, T5, T6, T7> a)
            where T1 : T
            where T2 : T
            where T3 : T
            where T4 : T
            where T5 : T
            where T6 : T
            where T7 : T =>
            a.Match<T>(
                onFirst: static v1 => v1,
                onSecond: static v2 => v2,
                onThird: static v3 => v3,
                onFourth: static v4 => v4,
                onFifth: static v5 => v5,
                onSixth: static v6 => v6,
                onSeventh: static v7 => v7);

        /// <summary>
        ///     Collapses an either into the one type that all of its cases derive from.
        /// </summary>
        /// <typeparam name="T1">
        ///     The type of the first case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T2">
        ///     The type of the second case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T3">
        ///     The type of the third case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T4">
        ///     The type of the fourth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T5">
        ///     The type of the fifth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T6">
        ///     The type of the sixth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T7">
        ///     The type of the seventh case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <typeparam name="T8">
        ///     The type of the eighth case, which must be a
        ///     <typeparamref name="T" />.
        /// </typeparam>
        /// <param name="a">The either to change into one type.</param>
        /// <returns>Whichever value the either holds, typed as <typeparamref name="T" />.</returns>
        /// <remarks>
        ///     This changes nothing. The constraints guarantee that each case is a
        ///     <typeparamref name="T" />.
        /// </remarks>
        public T From<T1, T2, T3, T4, T5, T6, T7, T8>(Either<T1, T2, T3, T4, T5, T6, T7, T8> a)
            where T1 : T
            where T2 : T
            where T3 : T
            where T4 : T
            where T5 : T
            where T6 : T
            where T7 : T
            where T8 : T =>
            a.Match<T>(
                onFirst: static v1 => v1,
                onSecond: static v2 => v2,
                onThird: static v3 => v3,
                onFourth: static v4 => v4,
                onFifth: static v5 => v5,
                onSixth: static v6 => v6,
                onSeventh: static v7 => v7,
                onEighth: static v8 => v8);
    }

    /// <summary>
    ///     The exception for a read of a default instance, which holds no case.
    /// </summary>
    internal static InvalidOperationException NoCase() =>
        new("This Either is a default instance and holds no case. "
            + "Make a value with First, Second, or one of the other constructors.");
}

/// <summary>
///     A value which is one of two possibilities.
/// </summary>
/// <typeparam name="T1">The type of the first possibility.</typeparam>
/// <typeparam name="T2">The type of the second possibility.</typeparam>
/// <remarks>
///     A discriminated union. The value is one of the two cases. Which one it is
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
public readonly struct Either<T1, T2> : IEitherOfTwo, IEquatable<Either<T1, T2>>
{
    private readonly int valueType;
    private readonly T1? value1;
    private readonly T2? value2;

    private Either(int valueType, T1? value1, T2? value2)
    {
        this.valueType = valueType;
        this.value1 = value1;
        this.value2 = value2;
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
    public static Either<T1, T2> First(T1 value) => new(valueType: 1, value1: value, value2: default);

    /// <summary>
    ///     Creates an either holding the given value as its second case.
    /// </summary>
    /// <param name="value">The value to hold.</param>
    /// <returns>An either holding <paramref name="value" /> as its second case.</returns>
    /// <remarks>
    ///     <see cref="Either.Second{T}" /> is usually more convenient, since it leaves
    ///     the remaining type arguments for the context to supply.
    /// </remarks>
    public static Either<T1, T2> Second(T2 value) => new(valueType: 2, value1: default, value2: value);

    #endregion

    #region Base Functionality

    T IEitherOfTwo.Match<T>(Func<object?, T> onFirst, Func<object?, T> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.valueType switch
        {
            1 => onFirst(this.value1),
            2 => onSecond(this.value2),
            _ => throw Either.NoCase()
        };
    }

    object IEither.GetValueAsObject() => Either.GetValueAs<object>().From(this);

    /// <summary>
    ///     Runs one of the two functions depending on which case is held, and returns
    ///     its result.
    /// </summary>
    /// <typeparam name="T">The type each of the functions returns.</typeparam>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <returns>Whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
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
        [InstantHandle] Func<T2, T> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => onFirst(this.value1!),
            2 => onSecond(this.value2!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Runs one of the two functions depending on which case is held, gives it a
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
    /// <returns>Whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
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
        [InstantHandle] Func<TState, T2, T> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - The case number tells which field holds
            // a value.
            1 => onFirst(arg1: state, arg2: this.value1!),
            2 => onSecond(arg1: state, arg2: this.value2!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    #endregion

    #region Helper Methods

    /// <summary>
    ///     Runs one of the two actions depending on which case is held.
    /// </summary>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
    /// </exception>
    public void MatchVoid([InstantHandle] Action<T1> onFirst, [InstantHandle] Action<T2> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        switch (this.valueType)
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            case 1:
                onFirst(this.value1!);

                break;

            case 2:
                onSecond(this.value2!);

                break;

            // ReSharper restore NullableWarningSuppressionIsUsed
            default:
                throw Either.NoCase();
        }
    }

    /// <summary>
    ///     Runs one of the two actions depending on which case is held, and gives it a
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
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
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
        [InstantHandle] Action<TState, T2> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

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

            // ReSharper restore NullableWarningSuppressionIsUsed
            default:
                throw Either.NoCase();
        }
    }

    /// <summary>
    ///     Runs one of the two asynchronous functions depending on which case is held,
    ///     and returns its result.
    /// </summary>
    /// <typeparam name="T">The type each of the functions produces.</typeparam>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <returns>The task returned by whichever function was run.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
    /// </exception>
    /// <remarks>
    ///     Only the selected function runs. The task from this call is its task, and
    ///     not a wrapper.
    /// </remarks>
    public Task<T> MatchAsync<T>(
        [InstantHandle] Func<T1, Task<T>> onFirst,
        [InstantHandle] Func<T2, Task<T>> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.Match(onFirst: onFirst, onSecond: onSecond);
    }

    /// <summary>
    ///     Runs one of the two asynchronous actions depending on which case is held.
    /// </summary>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <returns>A task that completes at the end of the selected action.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
    /// </exception>
    public Task MatchVoidAsync(
        [InstantHandle] Func<T1, Task> onFirst,
        [InstantHandle] Func<T2, Task> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed - The case number tells which field holds a value.
            1 => AsyncActions.Run(action: onFirst, value: this.value1!),
            2 => AsyncActions.Run(action: onSecond, value: this.value2!),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Runs one of the two asynchronous actions depending on which case is held.
    /// </summary>
    /// <param name="onFirst">Run with the value when the first case is held.</param>
    /// <param name="onSecond">Run with the value when the second case is held.</param>
    /// <returns>A task that completes at the end of the selected action.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="onFirst" /> or <paramref name="onSecond" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is an obsolete name for <see cref="MatchVoidAsync" />, and it calls
    ///     that method. The next major version removes it.
    /// </remarks>
    [Obsolete("Use MatchVoidAsync. The next major version removes MatchAsyncVoid.")]
    public Task MatchAsyncVoid(
        [InstantHandle] Func<T1, Task> onFirst,
        [InstantHandle] Func<T2, Task> onSecond) =>
        this.MatchVoidAsync(onFirst: onFirst, onSecond: onSecond);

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
    public Either<T, T2> MapFirst<T>([InstantHandle] Func<T1, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T, T2>.First(f(this.value1!)),
            2 => Either<T, T2>.Second(this.value2!),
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
    public Either<T, T2> MapFirst<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T1, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T, T2>.First(f(arg1: state, arg2: this.value1!)),
            2 => Either<T, T2>.Second(this.value2!),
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
    public Either<T1, T> MapSecond<T>([InstantHandle] Func<T2, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T>.First(this.value1!),
            2 => Either<T1, T>.Second(f(this.value2!)),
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
    public Either<T1, T> MapSecond<TState, T>(
        TState state,
        [InstantHandle] Func<TState, T2, T> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return this.valueType switch
        {
            // ReSharper disable NullableWarningSuppressionIsUsed
            1 => Either<T1, T>.First(this.value1!),
            2 => Either<T1, T>.Second(f(arg1: state, arg2: this.value2!)),
            // ReSharper restore NullableWarningSuppressionIsUsed
            _ => throw Either.NoCase()
        };
    }

    /// <summary>
    ///     Exchanges the two cases. The first case becomes the second, and the second
    ///     becomes the first.
    /// </summary>
    /// <returns>
    ///     An either of the two types in the opposite order, holding the same value in
    ///     the other position.
    /// </returns>
    /// <remarks>
    ///     Use this to give an either to code that names the same two types in the
    ///     opposite sequence.
    ///     Use it also to get to the first case with an operation that only addresses
    ///     the second, or the opposite. Two exchanges give the initial value again.
    ///     This exists only here, on the two-case either.
    /// </remarks>
    // With three or more cases, there is no one change to make. A change is then a selection of one of
    // some reorderings. The name Swap on one of them makes the others look unavailable, and not
    // unnamed.
    [Pure]
    public Either<T2, T1> Swap() => this.Match(onFirst: Either<T2, T1>.Second, onSecond: Either<T2, T1>.First);

    /// <summary>
    ///     Gets the held value if this holds the first case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the first
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T1> TryGetFirst() => this.Match(onFirst: Maybe.Some, onSecond: static _ => Maybe.None);

    /// <summary>
    ///     Gets the held value if this holds the second case.
    /// </summary>
    /// <returns>
    ///     A <see cref="Maybe{T}" /> containing the value if this holds the second
    ///     case, and containing nothing otherwise.
    /// </returns>
    [Pure]
    public Maybe<T2> TryGetSecond() => this.Match(onFirst: static _ => Maybe.None, onSecond: Maybe.Some);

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
    public bool IsFirst() => this.Match(onFirst: static _ => true, onSecond: static _ => false);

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
    public bool IsSecond() => this.Match(onFirst: static _ => false, onSecond: static _ => true);

    void IEitherOfTwo.MatchVoid(Action<object?> onFirst, Action<object?> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        switch (this.valueType)
        {
            case 1:
                onFirst(this.value1);

                break;

            case 2:
                onSecond(this.value2);

                break;

            default:
                throw Either.NoCase();
        }
    }

    Task<T> IEitherOfTwo.MatchAsync<T>(Func<object?, Task<T>> onFirst, Func<object?, Task<T>> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.Upcast<IEitherOfTwo>().Match(onFirst: onFirst, onSecond: onSecond);
    }

    Task IEitherOfTwo.MatchVoidAsync(Func<object?, Task> onFirst, Func<object?, Task> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.valueType switch
        {
            1 => AsyncActions.Run(action: onFirst, value: this.value1),
            2 => AsyncActions.Run(action: onSecond, value: this.value2),
            _ => throw Either.NoCase()
        };
    }

    Task IEitherOfTwo.MatchAsyncVoid(Func<object?, Task> onFirst, Func<object?, Task> onSecond)
    {
        ThrowHelper.ThrowIfNull(argument: onFirst, paramName: nameof(onFirst));
        ThrowHelper.ThrowIfNull(argument: onSecond, paramName: nameof(onSecond));

        return this.valueType switch
        {
            1 => AsyncActions.Run(action: onFirst, value: this.value1),
            2 => AsyncActions.Run(action: onSecond, value: this.value2),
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
    public static implicit operator Either<T1, T2>(Either.EitherFirst<T1> value) => First(value.Value);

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
    public static implicit operator Either<T1, T2>(Either.EitherSecond<T2> value) => Second(value.Value);

    /// <summary>
    ///     Gives true when two instances hold the same case with equal values.
    /// </summary>
    /// <param name="x">The first instance.</param>
    /// <param name="y">The second instance.</param>
    /// <returns>
    ///     <see langword="true" /> if the two hold the same case and the values they
    ///     hold are equal according to <see cref="EqualityComparer{T}.Default" />.
    /// </returns>
    public static bool operator ==(Either<T1, T2> x, Either<T1, T2> y) =>
        x.valueType == y.valueType
        // ReSharper disable NullableWarningSuppressionIsUsed - .NET 4.7.2 and .NET Standard 2.0 did not define these
        // parameters as being nullable as they should have.
        && EqualityComparer<T1>.Default.Equals(x: x.value1!, y: y.value1!)
        && EqualityComparer<T2>.Default.Equals(x: x.value2!, y: y.value2!);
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
    public static bool operator !=(Either<T1, T2> x, Either<T1, T2> y) => !(x == y);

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
    public override bool Equals(object? obj) => obj is Either<T1, T2> e && this == e;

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
    public bool Equals(Either<T1, T2> other) => this == other;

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
            : this.Match(onFirst: static v1 => $"First: {v1}", onSecond: static v2 => $"Second: {v2}");
}
