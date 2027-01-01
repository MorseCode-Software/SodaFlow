using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

// These are extension methods and not instance members. Thus, the combinators stay out of the
// small assembly that holds the FRP engine. The effect at the call site is the same.
/// <summary>
///     The operations available on a <see cref="Behavior{T}" />.
/// </summary>
/// <remarks>
///     A behavior is a continuously varying value.
///     See <see cref="CellExtensionMethods" /> for the corresponding operations on
///     cells, which are behaviors that also give the stream of their changes.
/// </remarks>
[PublicAPI]
public static class BehaviorExtensionMethods
{
    /// <summary>
    ///     Sample the current value of the behavior.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <returns>The current value of the behavior.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    /// <remarks>
    ///     <para>
    ///         The functions that the primitives give to a stream can call this
    ///         method. Those primitives are
    ///         <see
    ///             cref="StreamExtensionMethods.Map{T, TResult}(Stream{T}, Func{T,TResult})" />
    ///         , where a call here is the same as a snapshot of the behavior,
    ///         <see
    ///             cref=" StreamExtensionMethods.Snapshot{T, T2, TResult}(Stream{T}, Behavior{T2}, Func{T, T2, TResult})" />
    ///         ,
    ///         <see cref="StreamExtensionMethods.Filter{T}(Stream{T}, Func{T, bool})" />
    ///         , and
    ///         <see
    ///             cref="StreamExtensionMethods.Merge{T}(Stream{T}, Stream{T}, Func{T, T, T})" />
    ///         .
    ///     </para>
    ///     <para>
    ///         It can be best to use this method in an explicit transaction (using
    ///         <see cref="Transaction.Run{T}(Func{T})" /> or
    ///         <see cref="Transaction.RunVoid(Action)" />). For example, a b.Sample()
    ///         in an explicit transaction, with a b.Updates().Listen(...),
    ///         captures the current value and each update. The code keeps each value
    ///         between the two.
    ///     </para>
    /// </remarks>
    public static T Sample<T>(this Behavior<T> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.SampleImpl();
    }

    /// <summary>
    ///     Return a reference to this <see cref="Behavior{T}" /> as a
    ///     <see cref="Behavior{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <returns>This behavior.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    /// <remarks>
    ///     This does nothing at run time. In a loop block, it marks a value that comes
    ///     from the placeholder as one that no callee reads before the loop closes.
    ///     Write it at the argument that the promise is about. A static analyzer reads
    ///     the mark, and the compiler does not.
    /// </remarks>
    public static Behavior<T> AsBehavior<T>(this Behavior<T> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior;
    }

    /// <summary>
    ///     Sample the current value of the behavior lazily.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <returns>
    ///     A lazy sample of the committed value of the behavior, which is the value
    ///     that <see cref="Sample{T}" /> gives. Only SodaFlow reads it, one time in
    ///     the transaction.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    /// <remarks>
    ///     This is a variant of <see cref="Sample{T}" /> that works with a
    ///     <see cref="LoopedBehavior{T}" /> before its loop closes. Use it in code
    ///     that can get a <see cref="LoopedBehavior{T}" /> argument. See
    ///     <see
    ///         cref="StreamExtensionMethods.HoldLazy{T}(Stream{T}, LazySample{T})" />.
    /// </remarks>
    public static LazySample<T> SampleLazy<T>(this Behavior<T> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.SampleLazyImpl();
    }

    /// <summary>
    ///     Transforms the values of a behavior with the given function. The behavior
    ///     from this call has the value of that function on the value of the input
    ///     behavior.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="TResult">The type of values fired by the returned behavior.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="f">
    ///     Function to apply to change the values.  It must be a pure function.
    /// </param>
    /// <returns>
    ///     A behavior which fires values transformed by <paramref name="f" /> for each
    ///     value fired by this behavior.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Map<T, TResult>(this Behavior<T> behavior, Func<T, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.MapImpl(f);
    }

    /// <summary>
    ///     Gives the behavior as a behavior of a base type of its values. This replaces
    ///     a map with a function that only converts a value to its base type.
    /// </summary>
    /// <typeparam name="TBase">
    ///     The type of values of the returned behavior. For values of a reference type,
    ///     the compiler accepts a base type or the type itself. For values of a value
    ///     type, it accepts only the type itself.
    /// </typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <returns>
    ///     A behavior that holds the same values as <paramref name="behavior" />, as
    ///     <typeparamref name="TBase" />.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="behavior" /> is null.</exception>
    /// <remarks>
    ///     Widen to the type itself gives the same object.
    /// </remarks>
    public static Behavior<TBase> Widen<TBase>(this IBehavior<TBase> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        // A widen to a base type costs what a map costs, because it is a map. A widen to the type
        // itself costs nothing.
        return behavior.WidenImpl();
    }

    /// <summary>
    ///     Lift a binary function into behaviors, so the returned behavior always
    ///     reflects the specified function applied to the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="T2">The type of second behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the binary function applied to
    ///     the input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Func<T, T2, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(secondBehavior: behavior2, f: f);
    }

    /// <summary>
    ///     Lift a ternary function into behaviors, so the returned behavior always
    ///     reflects the specified function applied to the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="T2">The type of second behavior.</typeparam>
    /// <typeparam name="T3">The type of third behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="behavior3">The third behavior.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the ternary function applied to
    ///     the input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />,
    ///     <paramref name="behavior3" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, T3, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Func<T, T2, T3, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(secondBehavior: behavior2, thirdBehavior: behavior3, f: f);
    }

    /// <summary>
    ///     Lift a quaternary function into behaviors, so the returned behavior always
    ///     reflects the specified function applied to the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="T2">The type of second behavior.</typeparam>
    /// <typeparam name="T3">The type of third behavior.</typeparam>
    /// <typeparam name="T4">The type of fourth behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="behavior3">The third behavior.</param>
    /// <param name="behavior4">The fourth behavior.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the quaternary function applied
    ///     to the input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />,
    ///     <paramref name="behavior3" />, <paramref name="behavior4" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, T3, T4, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Func<T, T2, T3, T4, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, f: f);
    }

    /// <summary>
    ///     Lift a 5-argument function into behaviors, so the returned behavior always
    ///     reflects the specified function applied to the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="T2">The type of second behavior.</typeparam>
    /// <typeparam name="T3">The type of third behavior.</typeparam>
    /// <typeparam name="T4">The type of fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of fifth behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="behavior3">The third behavior.</param>
    /// <param name="behavior4">The fourth behavior.</param>
    /// <param name="behavior5">The fifth behavior.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the 5-argument function applied
    ///     to the input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />,
    ///     <paramref name="behavior3" />, <paramref name="behavior4" />,
    ///     <paramref name="behavior5" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, T3, T4, T5, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Func<T, T2, T3, T4, T5, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(
            secondBehavior: behavior2,
            thirdBehavior: behavior3,
            fourthBehavior: behavior4,
            fifthBehavior: behavior5,
            f: f);
    }

    /// <summary>
    ///     Lift a 6-argument function into behaviors, so the returned behavior always
    ///     reflects the specified function applied to the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="T2">The type of second behavior.</typeparam>
    /// <typeparam name="T3">The type of third behavior.</typeparam>
    /// <typeparam name="T4">The type of fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of sixth behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="behavior3">The third behavior.</param>
    /// <param name="behavior4">The fourth behavior.</param>
    /// <param name="behavior5">The fifth behavior.</param>
    /// <param name="behavior6">The sixth behavior.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the 6-argument function applied
    ///     to the input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />,
    ///     <paramref name="behavior3" />, <paramref name="behavior4" />,
    ///     <paramref name="behavior5" />, <paramref name="behavior6" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, T3, T4, T5, T6, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Func<T, T2, T3, T4, T5, T6, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(
            secondBehavior: behavior2,
            thirdBehavior: behavior3,
            fourthBehavior: behavior4,
            fifthBehavior: behavior5,
            sixthBehavior: behavior6,
            f: f);
    }

    /// <summary>
    ///     Lifts a function of seven arguments into behaviors. The behavior from this
    ///     call always has the value of that function on the values of the input
    ///     behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="T7">The type of the seventh behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The first behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="behavior3">The third behavior.</param>
    /// <param name="behavior4">The fourth behavior.</param>
    /// <param name="behavior5">The fifth behavior.</param>
    /// <param name="behavior6">The sixth behavior.</param>
    /// <param name="behavior7">The seventh behavior.</param>
    /// <param name="f">
    ///     The function to lift into the behaviors. It must be a pure
    ///     function.
    /// </param>
    /// <returns>
    ///     A behavior with the value of <paramref name="f" /> on the values of the
    ///     input behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />,
    ///     <paramref name="behavior3" />, <paramref name="behavior4" />,
    ///     <paramref name="behavior5" />, <paramref name="behavior6" />,
    ///     <paramref name="behavior7" />, or <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, T3, T4, T5, T6, T7, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Behavior<T7> behavior7,
        Func<T, T2, T3, T4, T5, T6, T7, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: behavior7, paramName: nameof(behavior7));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, seventhBehavior: behavior7, f: f);
    }

    /// <summary>
    ///     Lifts a function of eight arguments into behaviors. The behavior from this
    ///     call always has the value of that function on the values of the input
    ///     behaviors.
    /// </summary>
    /// <typeparam name="T">The type of the first behavior.</typeparam>
    /// <typeparam name="T2">The type of the second behavior.</typeparam>
    /// <typeparam name="T3">The type of the third behavior.</typeparam>
    /// <typeparam name="T4">The type of the fourth behavior.</typeparam>
    /// <typeparam name="T5">The type of the fifth behavior.</typeparam>
    /// <typeparam name="T6">The type of the sixth behavior.</typeparam>
    /// <typeparam name="T7">The type of the seventh behavior.</typeparam>
    /// <typeparam name="T8">The type of the eighth behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The first behavior.</param>
    /// <param name="behavior2">The second behavior.</param>
    /// <param name="behavior3">The third behavior.</param>
    /// <param name="behavior4">The fourth behavior.</param>
    /// <param name="behavior5">The fifth behavior.</param>
    /// <param name="behavior6">The sixth behavior.</param>
    /// <param name="behavior7">The seventh behavior.</param>
    /// <param name="behavior8">The eighth behavior.</param>
    /// <param name="f">
    ///     The function to lift into the behaviors. It must be a pure
    ///     function.
    /// </param>
    /// <returns>
    ///     A behavior with the value of <paramref name="f" /> on the values of the
    ///     input behaviors.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" />, <paramref name="behavior2" />,
    ///     <paramref name="behavior3" />, <paramref name="behavior4" />,
    ///     <paramref name="behavior5" />, <paramref name="behavior6" />,
    ///     <paramref name="behavior7" />, <paramref name="behavior8" />, or
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, T2, T3, T4, T5, T6, T7, T8, TResult>(
        this Behavior<T> behavior,
        Behavior<T2> behavior2,
        Behavior<T3> behavior3,
        Behavior<T4> behavior4,
        Behavior<T5> behavior5,
        Behavior<T6> behavior6,
        Behavior<T7> behavior7,
        Behavior<T8> behavior8,
        Func<T, T2, T3, T4, T5, T6, T7, T8, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: behavior2, paramName: nameof(behavior2));
        ThrowHelper.ThrowIfNull(argument: behavior3, paramName: nameof(behavior3));
        ThrowHelper.ThrowIfNull(argument: behavior4, paramName: nameof(behavior4));
        ThrowHelper.ThrowIfNull(argument: behavior5, paramName: nameof(behavior5));
        ThrowHelper.ThrowIfNull(argument: behavior6, paramName: nameof(behavior6));
        ThrowHelper.ThrowIfNull(argument: behavior7, paramName: nameof(behavior7));
        ThrowHelper.ThrowIfNull(argument: behavior8, paramName: nameof(behavior8));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behavior.LiftImpl(secondBehavior: behavior2, thirdBehavior: behavior3, fourthBehavior: behavior4, fifthBehavior: behavior5, sixthBehavior: behavior6, seventhBehavior: behavior7, eighthBehavior: behavior8, f: f);
    }

    /// <summary>
    ///     Apply a value in a behavior to a function in a behavior.  This is the
    ///     primitive for all function lifting.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behavior">The behavior.</param>
    /// <param name="functionBehavior">The behavior containing the function to apply the value to.</param>
    /// <returns>
    ///     A behavior whose value is the result of applying the current function in
    ///     behavior <paramref name="functionBehavior" /> to this behavior's current value.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> or <paramref name="functionBehavior" /> is
    ///     null.
    /// </exception>
    public static Behavior<TResult> Apply<T, TResult>(this Behavior<T> behavior, Behavior<Func<T, TResult>> functionBehavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: functionBehavior, paramName: nameof(functionBehavior));

        return behavior.ApplyImpl(functionBehavior);
    }

    /// <summary>
    ///     Unwrap a behavior in a second behavior to give a time-varying behavior
    ///     implementation.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <param name="behavior">The behavior that holds a second behavior.</param>
    /// <returns>The unwrapped behavior.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    public static Behavior<T> SwitchB<T>(this Behavior<Behavior<T>> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.SwitchBImpl<T, Behavior<T>>();
    }

    /// <summary>
    ///     Unwrap a behavior in a cell or a behavior. The type of the behavior
    ///     derives from <see cref="Behavior{T}" />, as <see cref="Cell{T}" />
    ///     does.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <param name="behavior">The cell or behavior that holds the behavior.</param>
    /// <returns>The unwrapped behavior.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    public static Behavior<T> SwitchB<T>(this IBehavior<Behavior<T>> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.WidenImpl().SwitchBImpl<T, Behavior<T>>();
    }

    /// <summary>
    ///     Get a behavior from the value of a cell or a behavior, and follow
    ///     the behavior of the current value.
    /// </summary>
    /// <typeparam name="T">The type of the values of the cell or behavior.</typeparam>
    /// <typeparam name="TResult">The type of the selected behavior.</typeparam>
    /// <param name="behavior">The cell or behavior that holds the value.</param>
    /// <param name="selector">Gives the behavior of one value. It must be a pure function.</param>
    /// <returns>A behavior that follows the selected behavior.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> or <paramref name="selector" /> is
    ///     null.
    /// </exception>
    /// <remarks>
    ///     This gives what <c>behavior.Map(selector).SwitchB()</c> gives. The
    ///     rules for the function of that map also apply to the selector.
    /// </remarks>
    public static Behavior<TResult> SwitchB<T, TResult>(
        this Behavior<T> behavior,
        Func<T, Behavior<TResult>> selector)
    {
        // A cell is a behavior. Thus, one overload does the work for the two.
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return behavior.MapImpl(selector).SwitchBImpl<TResult, Behavior<TResult>>();
    }

    /// <summary>
    ///     Unwrap a cell in a behavior to give a time-varying cell implementation.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="behavior">The behavior containing a cell.</param>
    /// <returns>The unwrapped cell.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    public static Cell<T> SwitchC<T>(this Behavior<Cell<T>> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.SwitchCImpl<T, Cell<T>>();
    }

    /// <summary>
    ///     Unwrap a cell in a cell or a behavior. The type of the cell derives
    ///     from <see cref="Cell{T}" />, as <see cref="CellSink{T}" /> does.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="behavior">The cell or behavior that holds the cell.</param>
    /// <returns>The unwrapped cell.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    public static Cell<T> SwitchC<T>(this IBehavior<Cell<T>> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.WidenImpl().SwitchCImpl<T, Cell<T>>();
    }

    /// <summary>
    ///     Get a cell from the value of a cell or a behavior, and follow the
    ///     cell of the current value.
    /// </summary>
    /// <typeparam name="T">The type of the values of the cell or behavior.</typeparam>
    /// <typeparam name="TResult">The type of the selected cell.</typeparam>
    /// <param name="behavior">The cell or behavior that holds the value.</param>
    /// <param name="selector">Gives the cell of one value. It must be a pure function.</param>
    /// <returns>A cell that follows the selected cell.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> or <paramref name="selector" /> is
    ///     null.
    /// </exception>
    /// <remarks>
    ///     This gives what <c>behavior.Map(selector).SwitchC()</c> gives. The
    ///     rules for the function of that map also apply to the selector.
    /// </remarks>
    public static Cell<TResult> SwitchC<T, TResult>(
        this Behavior<T> behavior,
        Func<T, Cell<TResult>> selector)
    {
        // A cell is a behavior. Thus, one overload does the work for the two.
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return behavior.MapImpl(selector).SwitchCImpl<TResult, Cell<TResult>>();
    }

    /// <summary>
    ///     Unwrap a stream in a behavior to give a time-varying stream implementation.
    ///     At a change to the behavior, the output stream fires the simultaneous
    ///     firing, if there is one. That firing comes from the stream that the
    ///     behavior held at the start of the transaction.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="behavior">The behavior containing the stream.</param>
    /// <returns>The unwrapped stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    public static Stream<T> SwitchS<T>(this Behavior<Stream<T>> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.SwitchSImpl<T, Stream<T>>();
    }

    /// <summary>
    ///     Unwrap a stream in a cell or a behavior. The type of the stream
    ///     derives from <see cref="Stream{T}" />, as
    ///     <see cref="StreamSink{T}" /> does. At a change of the value, the
    ///     output stream fires the simultaneous firing, if there is one. That
    ///     firing comes from the stream that the behavior held at the start of
    ///     the transaction.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="behavior">The cell or behavior that holds the stream.</param>
    /// <returns>The unwrapped stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> is null.
    /// </exception>
    public static Stream<T> SwitchS<T>(this IBehavior<Stream<T>> behavior)
    {
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));

        return behavior.WidenImpl().SwitchSImpl<T, Stream<T>>();
    }

    /// <summary>
    ///     Get a stream from the value of a cell or a behavior, and follow the
    ///     stream of the current value. At a change of the value, the output
    ///     stream fires the simultaneous firing, if there is one. That firing
    ///     comes from the stream that the behavior held at the start of the
    ///     transaction.
    /// </summary>
    /// <typeparam name="T">The type of the values of the cell or behavior.</typeparam>
    /// <typeparam name="TResult">The type of the selected stream.</typeparam>
    /// <param name="behavior">The cell or behavior that holds the value.</param>
    /// <param name="selector">Gives the stream of one value. It must be a pure function.</param>
    /// <returns>A stream that fires the firings of the selected stream.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behavior" /> or <paramref name="selector" /> is
    ///     null.
    /// </exception>
    /// <remarks>
    ///     This gives what <c>behavior.Map(selector).SwitchS()</c> gives. The
    ///     rules for the function of that map also apply to the selector.
    /// </remarks>
    public static Stream<TResult> SwitchS<T, TResult>(
        this Behavior<T> behavior,
        Func<T, Stream<TResult>> selector)
    {
        // A cell is a behavior. Thus, one overload does the work for the two.
        ThrowHelper.ThrowIfNull(argument: behavior, paramName: nameof(behavior));
        ThrowHelper.ThrowIfNull(argument: selector, paramName: nameof(selector));

        return behavior.MapImpl(selector).SwitchSImpl<TResult, Stream<TResult>>();
    }

    /// <summary>
    ///     Lift a function into a collection of behaviors, so the returned behavior
    ///     always reflects the specified function applied to the input behaviors'
    ///     values.
    /// </summary>
    /// <typeparam name="T">The type of the behaviors.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behaviors">The collection of behaviors.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the function applied to the
    ///     input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behaviors" /> or <paramref name="f" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="behaviors" /> contains null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, TResult>(
        this IEnumerable<Behavior<T>> behaviors,
        Func<IReadOnlyList<T>, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behaviors, paramName: nameof(behaviors));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behaviors.LiftBehaviorsImpl(f: f, paramName: nameof(behaviors));
    }

    /// <summary>
    ///     Lift a function into a collection of behaviors, so the returned behavior
    ///     always reflects the specified function applied to the input behaviors'
    ///     values.
    /// </summary>
    /// <typeparam name="T">The type of the behaviors.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="behaviors">The collection of behaviors.</param>
    /// <param name="f">The binary function to lift into the behaviors.</param>
    /// <returns>
    ///     A behavior containing values resulting from the function applied to the
    ///     input behaviors' values.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behaviors" /> or <paramref name="f" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="behaviors" /> contains null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<TResult> Lift<T, TResult>(
        this IReadOnlyCollection<Behavior<T>> behaviors,
        Func<IReadOnlyList<T>, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: behaviors, paramName: nameof(behaviors));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return behaviors.LiftBehaviorsImpl(f: f, paramName: nameof(behaviors));
    }

    /// <summary>
    ///     Lift into a collection of behaviors, so the returned behavior always
    ///     reflects a list of the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behaviors.</typeparam>
    /// <param name="behaviors">The collection of behaviors.</param>
    /// <returns>A behavior containing a list of the input behaviors' values.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behaviors" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="behaviors" /> contains null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<IReadOnlyList<T>> Lift<T>(this IEnumerable<Behavior<T>> behaviors)
    {
        ThrowHelper.ThrowIfNull(argument: behaviors, paramName: nameof(behaviors));

        return behaviors.LiftBehaviorsImpl<T, Behavior<T>, IReadOnlyList<T>>(
            f: static v => v,
            paramName: nameof(behaviors));
    }

    /// <summary>
    ///     Lift into a collection of behaviors, so the returned behavior always
    ///     reflects a list of the input behaviors' values.
    /// </summary>
    /// <typeparam name="T">The type of the behaviors.</typeparam>
    /// <param name="behaviors">The collection of behaviors.</param>
    /// <returns>A behavior containing a list of the input behaviors' values.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="behaviors" /> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    ///     <paramref name="behaviors" /> contains null.
    /// </exception>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Behavior<IReadOnlyList<T>> Lift<T>(this IReadOnlyCollection<Behavior<T>> behaviors)
    {
        ThrowHelper.ThrowIfNull(argument: behaviors, paramName: nameof(behaviors));

        return behaviors.LiftBehaviorsImpl<T, Behavior<T>, IReadOnlyList<T>>(
            f: static v => v,
            paramName: nameof(behaviors));
    }
}
