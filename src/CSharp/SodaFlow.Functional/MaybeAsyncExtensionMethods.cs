using System;
using System.Threading.Tasks;
using JetBrains.Annotations;

namespace SodaFlow.Functional;

/// <summary>
///     The operations that move a <see cref="Maybe{T}" /> across an asynchronous
///     step.
/// </summary>
/// <remarks>
///     <see cref="Maybe{T}" /> speaks asynchronously on the consuming side,
///     through <see cref="Maybe{T}.MatchAsync{TResult}" /> and the helpers built
///     on it. What is here is the composing side: the same <c>Map</c>, <c>Bind</c>
///     , <c>Where</c> and <c>ValueOr</c> vocabulary, in the two shapes an
///     asynchronous chain needs.
///     The <c>Async</c>-suffixed members have a function parameter that returns a
///     task, for the step with the await. The members with no suffix have a
///     <see cref="Task{TResult}" /> of a <see cref="Maybe{T}" /> as their subject.
///     Thus, a chain with an asynchronous start can continue with no await in the
///     middle of it. It also needs no parentheses:
///     <code>
///     Maybe&lt;string&gt; name = await id.TryParseInt32()
///         .BindAsync(i =&gt; repository.FindAsync(i))
///         .Map(u =&gt; u.Name)
///         .Where(n =&gt; n.Length &gt; 0);
///     </code>
///     The function runs only when there is a value, in each case, thus nothing
///     awaits on the empty path. That is also why the empty path gives a cached
///     completed task, and does not allocate one.
///     Each await here does not capture the calling context. Nothing in this file
///     runs caller code on the continuation, because the awaits are only there to
///     put a result in a task again.
///     Thus, a continuation on a captured context costs a hop and gains nothing.
///     It also deadlocks a caller that blocks on the task from this call.
/// </remarks>
[PublicAPI]
public static class MaybeAsyncExtensionMethods
{
    /// <summary>
    ///     Transforms the contained value with an asynchronous function, if there is
    ///     one.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type of the value the function produces.</typeparam>
    /// <param name="a">The value to transform.</param>
    /// <param name="f">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving a <see cref="Maybe{T}" /> containing the result of
    ///     <paramref name="f" /> if <paramref name="a" /> contained a value, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     <paramref name="f" /> is not run when there is no value, thus this is also
    ///     how to prevent starting work that has no input.
    /// </remarks>
    public static Task<Maybe<TResult>> MapAsync<T, TResult>(
        this Maybe<T> a,
        [InstantHandle] Func<T, Task<TResult>> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return a.TryGetValue(out T value) ? WrapAsync(f(value)) : NoneTask<TResult>();
    }

    /// <summary>
    ///     Transforms the contained value into a second <see cref="Maybe{T}" /> with
    ///     an asynchronous function, if there is one, flattening the result.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type of the value the function produces.</typeparam>
    /// <param name="a">The value to transform.</param>
    /// <param name="f">Run with the contained value when there is one.</param>
    /// <returns>
    ///     The task returned by <paramref name="f" /> if <paramref name="a" />
    ///     contained a value, and a completed task giving no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     The asynchronous <see cref="MaybeMonad.Bind{T,TResult}" />, for the lookup
    ///     which is itself asynchronous and can find nothing. When there is a value
    ///     the task returned is the one <paramref name="f" /> returned, not a wrapper
    ///     around it. Thus, an exception that <paramref name="f" /> throws before it
    ///     gives a task comes from this call. A failure after that shows as a fault on
    ///     that task.
    /// </remarks>
    public static Task<Maybe<TResult>> BindAsync<T, TResult>(
        this Maybe<T> a,
        [InstantHandle] Func<T, Task<Maybe<TResult>>> f)
    {
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return a.TryGetValue(out T value) ? f(value) : NoneTask<TResult>();
    }

    /// <summary>
    ///     Keeps the contained value only if it satisfies an asynchronous predicate.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The value to filter.</param>
    /// <param name="predicate">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving <paramref name="a" /> if it contained a value which satisfied
    ///     <paramref name="predicate" />, and a <see cref="Maybe{T}" /> containing no
    ///     value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="predicate" /> is null.
    /// </exception>
    public static Task<Maybe<T>> WhereAsync<T>(
        this Maybe<T> a,
        [InstantHandle] Func<T, Task<bool>> predicate)
    {
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return a.TryGetValue(out T value) ? KeepIfAsync(value: value, keep: predicate(value)) : NoneTask<T>();
    }

    /// <summary>
    ///     Transforms the value the task will give, if it gives one.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type of the value the function produces.</typeparam>
    /// <param name="a">The task giving the value to transform.</param>
    /// <param name="f">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving a <see cref="Maybe{T}" /> containing the result of
    ///     <paramref name="f" /> if the awaited value contained one, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Task<Maybe<TResult>> Map<T, TResult>(
        this Task<Maybe<T>> a,
        Func<T, TResult> f)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return MapCore(a: a, f: f);

        static async Task<Maybe<TResult>> MapCore(Task<Maybe<T>> a, Func<T, TResult> f) =>
            (await a.ConfigureAwait(false)).Map(f);
    }

    /// <summary>
    ///     Transforms the value the task will give with an asynchronous function, if
    ///     it gives one.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type of the value the function produces.</typeparam>
    /// <param name="a">The task giving the value to transform.</param>
    /// <param name="f">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving a <see cref="Maybe{T}" /> containing the result of
    ///     <paramref name="f" /> if the awaited value contained one, and one
    ///     containing no value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Task<Maybe<TResult>> MapAsync<T, TResult>(
        this Task<Maybe<T>> a,
        Func<T, Task<TResult>> f)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return MapAsyncCore(a: a, f: f);

        static async Task<Maybe<TResult>> MapAsyncCore(Task<Maybe<T>> a, Func<T, Task<TResult>> f) =>
            await (await a.ConfigureAwait(false)).MapAsync(f).ConfigureAwait(false);
    }

    /// <summary>
    ///     Transforms the value the task will give into a second
    ///     <see cref="Maybe{T}" />, if it gives one, flattening the result.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type of the value the function produces.</typeparam>
    /// <param name="a">The task giving the value to transform.</param>
    /// <param name="f">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving the result of <paramref name="f" /> if the awaited value
    ///     contained a value, and a <see cref="Maybe{T}" /> containing no value
    ///     otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Task<Maybe<TResult>> Bind<T, TResult>(
        this Task<Maybe<T>> a,
        Func<T, Maybe<TResult>> f)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return BindCore(a: a, f: f);

        static async Task<Maybe<TResult>> BindCore(Task<Maybe<T>> a, Func<T, Maybe<TResult>> f) =>
            (await a.ConfigureAwait(false)).Bind(f);
    }

    /// <summary>
    ///     Transforms the value the task will give into a second
    ///     <see cref="Maybe{T}" /> with an asynchronous function, if it gives one,
    ///     flattening the result.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type of the value the function produces.</typeparam>
    /// <param name="a">The task giving the value to transform.</param>
    /// <param name="f">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving the result of <paramref name="f" /> if the awaited value
    ///     contained a value, and a <see cref="Maybe{T}" /> containing no value
    ///     otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="f" /> is null.
    /// </exception>
    public static Task<Maybe<TResult>> BindAsync<T, TResult>(
        this Task<Maybe<T>> a,
        Func<T, Task<Maybe<TResult>>> f)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return BindAsyncCore(a: a, f: f);

        static async Task<Maybe<TResult>> BindAsyncCore(Task<Maybe<T>> a, Func<T, Task<Maybe<TResult>>> f) =>
            await (await a.ConfigureAwait(false)).BindAsync(f).ConfigureAwait(false);
    }

    /// <summary>
    ///     Keeps the value the task will give only if it satisfies a predicate.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The task giving the value to filter.</param>
    /// <param name="predicate">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving the awaited value if it contained one which satisfied
    ///     <paramref name="predicate" />, and a <see cref="Maybe{T}" /> containing no
    ///     value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="predicate" /> is null.
    /// </exception>
    public static Task<Maybe<T>> Where<T>(this Task<Maybe<T>> a, Func<T, bool> predicate)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return WhereCore(a: a, predicate: predicate);

        static async Task<Maybe<T>> WhereCore(Task<Maybe<T>> a, Func<T, bool> predicate) =>
            (await a.ConfigureAwait(false)).Where(predicate);
    }

    /// <summary>
    ///     Keeps the value the task will give only if it satisfies an asynchronous
    ///     predicate.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The task giving the value to filter.</param>
    /// <param name="predicate">Run with the contained value when there is one.</param>
    /// <returns>
    ///     A task giving the awaited value if it contained one which satisfied
    ///     <paramref name="predicate" />, and a <see cref="Maybe{T}" /> containing no
    ///     value otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="predicate" /> is null.
    /// </exception>
    public static Task<Maybe<T>> WhereAsync<T>(
        this Task<Maybe<T>> a,
        Func<T, Task<bool>> predicate)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: predicate, paramName: nameof(predicate));

        return WhereAsyncCore(a: a, predicate: predicate);

        static async Task<Maybe<T>> WhereAsyncCore(Task<Maybe<T>> a, Func<T, Task<bool>> predicate) =>
            await (await a.ConfigureAwait(false)).WhereAsync(predicate).ConfigureAwait(false);
    }

    /// <summary>
    ///     Uses a second <see cref="Maybe{T}" /> when the task gives no value.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The task giving the value to prefer.</param>
    /// <param name="b">Used when the awaited value contains none.</param>
    /// <returns>
    ///     A task giving the awaited value if it contains one, and
    ///     <paramref name="b" /> otherwise.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> is null.
    /// </exception>
    public static Task<Maybe<T>> OrElse<T>(this Task<Maybe<T>> a, Maybe<T> b)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));

        return OrElseCore(a: a, b: b);

        static async Task<Maybe<T>> OrElseCore(Task<Maybe<T>> a, Maybe<T> b) =>
            (await a.ConfigureAwait(false)).OrElse(b);
    }

    /// <summary>
    ///     Runs one function on the value that the task gives when there is a value,
    ///     and a different one, and returns its result.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <typeparam name="TResult">The type each of the two functions returns.</typeparam>
    /// <param name="a">The task that gives the value for <c>Match</c>.</param>
    /// <param name="onSome">Run with the contained value when there is one.</param>
    /// <param name="onNone">Run when there is no value.</param>
    /// <returns>A task giving whatever the function that was run returned.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" />, <paramref name="onSome" />, or
    ///     <paramref name="onNone" /> is null.
    /// </exception>
    public static Task<TResult> Match<T, TResult>(
        this Task<Maybe<T>> a,
        Func<T, TResult> onSome,
        Func<TResult> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: onSome, paramName: nameof(onSome));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return MatchCore(a: a, onSome: onSome, onNone: onNone);

        static async Task<TResult> MatchCore(Task<Maybe<T>> a, Func<T, TResult> onSome, Func<TResult> onNone) =>
            (await a.ConfigureAwait(false)).Match(onSome: onSome, onNone: onNone);
    }

    /// <summary>
    ///     Returns the value the task gives if there is one, and the given value
    ///     otherwise.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The task giving the value to read.</param>
    /// <param name="defaultValue">Returned when the awaited value contains none.</param>
    /// <returns>
    ///     A task giving the contained value, or <paramref name="defaultValue" />
    ///     .
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> is null.
    /// </exception>
    public static Task<T> ValueOr<T>(this Task<Maybe<T>> a, T defaultValue)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));

        return ValueOrCore(a: a, defaultValue: defaultValue);

        static async Task<T> ValueOrCore(Task<Maybe<T>> a, T defaultValue) =>
            (await a.ConfigureAwait(false)).ValueOr(defaultValue);
    }

    /// <summary>
    ///     Returns the value the task gives if there is one, and the default for its
    ///     type otherwise.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The task giving the value to read.</param>
    /// <returns>
    ///     A task giving the contained value, or <see langword="default" /> if there
    ///     is none.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> is null.
    /// </exception>
    /// <remarks>
    ///     Carries the caveat on
    ///     <see cref="MaybeExtensionMethods.ValueOrDefault{T}" />: for a type whose
    ///     default is itself a legitimate value, the answer cannot say which case it
    ///     got.
    /// </remarks>
    public static Task<T?> ValueOrDefault<T>(this Task<Maybe<T>> a)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));

        return ValueOrDefaultCore(a: a);

        static async Task<T?> ValueOrDefaultCore(Task<Maybe<T>> a) =>
            (await a.ConfigureAwait(false)).ValueOrDefault();
    }

    /// <summary>
    ///     Returns the value the task gives if there is one, and throws the exception
    ///     produced by the given function otherwise.
    /// </summary>
    /// <typeparam name="T">The type of the value, when there is one.</typeparam>
    /// <param name="a">The task giving the value to read.</param>
    /// <param name="onNone">Run to give the exception to throw when there is no value.</param>
    /// <returns>A task giving the contained value.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="a" /> or <paramref name="onNone" /> is null.
    /// </exception>
    /// <remarks>
    ///     The exception faults the task from this call, and does not come out of this
    ///     call. No code knows if there is a value until the task completes.
    /// </remarks>
    public static Task<T> ValueOrThrow<T>(this Task<Maybe<T>> a, Func<Exception> onNone)
    {
        ThrowHelper.ThrowIfNull(argument: a, paramName: nameof(a));
        ThrowHelper.ThrowIfNull(argument: onNone, paramName: nameof(onNone));

        return ValueOrThrowCore(a: a, onNone: onNone);

        static async Task<T> ValueOrThrowCore(Task<Maybe<T>> a, Func<Exception> onNone) =>
            (await a.ConfigureAwait(false)).ValueOrThrow(onNone);
    }

    private static async Task<Maybe<TResult>> WrapAsync<TResult>(Task<TResult> task) =>
        Maybe.Some(await task.ConfigureAwait(false));

    private static async Task<Maybe<T>> KeepIfAsync<T>(T value, Task<bool> keep) =>
        Maybe.SomeIf(condition: await keep.ConfigureAwait(false), value: value);

    private static Task<Maybe<T>> NoneTask<T>() => CompletedNone<T>.Task;

    /// <summary>
    ///     Holds the one completed task giving no value, per type.
    /// </summary>
    /// <typeparam name="T">The type of the missing value.</typeparam>
    /// <remarks>
    ///     The empty path is the usual one for a lookup that misses, and it always
    ///     gives the same answer. Thus, there is no cause to allocate a new task for
    ///     it at each call.
    /// </remarks>
    private static class CompletedNone<T>
    {
        internal static readonly Task<Maybe<T>> Task = System.Threading.Tasks.Task.FromResult(Maybe<T>.None);
    }
}
