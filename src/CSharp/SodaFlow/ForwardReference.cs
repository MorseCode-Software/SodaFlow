using System;
using JetBrains.Annotations;

namespace SodaFlow;

// Each member closes a cell loop with a constant cell. That is what makes this the loop with
// one value. Without this type, the code must make one object incomplete and complete it after
// the other one. That needs a settable member, which is incorrect after the code builds the
// graph. Each member builds one transaction of its own.
/// <summary>
///     Constructs a value that can refer to itself during its own construction.
/// </summary>
/// <typeparam name="T">The type of the value to make.</typeparam>
/// <remarks>
///     A cell loop gives a reference to a cell before the cell exists. This type
///     does the same for one value. The function gets the reference and gives the
///     value. Then, the reference resolves to that value and never changes.
///     Use this for the cycle between two objects where each one needs the other
///     one at its construction.
///     For example:
///     <code>
///     Node node = ForwardReference&lt;Node&gt;.WithoutCaptures(
///         reference =&gt; new Node(new Child(reference.AsCell())));
///     </code>
///     The child holds a <see cref="Cell{T}" /> with no meaning until the call
///     returns. It holds the finished node after that.
///     Do not read the reference during the construction. A read with
///     <see cref="CellExtensionMethods.Sample{T}" />, or with an operation on the
///     reference, throws an exception.
///     A caller can call these methods in a transaction or out of a transaction.
/// </remarks>
[PublicAPI]
public static class ForwardReference<T>
{
    /// <summary>
    ///     Constructs a value which can refer to itself, along with anything else
    ///     worth keeping from its construction.
    /// </summary>
    /// <typeparam name="TCaptures">The type of the captures to return.</typeparam>
    /// <param name="f">
    ///     A function which takes a forward reference to the value it is producing,
    ///     and returns that value along with the captures.
    /// </param>
    /// <returns>A value tuple containing the constructed value and the captures.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    /// <remarks>
    ///     The captures are for the parts that this code makes with the value, and
    ///     that the value does not give. Examples are a sink that sends to it, and an
    ///     internal cell to monitor. No code can get these after the function returns.
    ///     The function gives <typeparamref name="TCaptures" /> to type inference.
    /// </remarks>
    [Pure]
    public static (T Value, TCaptures Captures) WithCaptures<TCaptures>(
        [InstantHandle] Func<LoopedCell<T>, (T Value, TCaptures Captures)> f)
    {
        // ForwardReference<T> itself names T, which is what leaves TCaptures free. A lambda gives
        // type inference nothing to work from, and C# does not accept only some of the type
        // arguments of a method. Thus, a second name here makes a caller write the two at each
        // call.
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return Cell.Loop<T>()
            .WithCaptures(reference =>
            {
#pragma warning disable SF1003 // The function is the block of the caller, which the analyzer cannot see into.
                (T Value, TCaptures Captures) result = f(reference);
#pragma warning restore SF1003 // The function is the block of the caller, which the analyzer cannot see into.
                return (Cell: Cell.Constant(result.Value), Captures: result);
            })
            .Captures;
    }

    /// <summary>
    ///     Constructs a value which can refer to itself.
    /// </summary>
    /// <param name="f">
    ///     A function which takes a forward reference to the value it is producing,
    ///     and returns that value.
    /// </param>
    /// <returns>The constructed value.</returns>
    /// <exception cref="ArgumentNullException">
    ///     <paramref name="f" /> is null.
    /// </exception>
    [Pure]
    public static T WithoutCaptures([InstantHandle] Func<LoopedCell<T>, T> f)
    {
        // ForwardReference<T> itself names T, because a lambda gives type inference nothing to
        // work from.
        ThrowHelper.ThrowIfNull(argument: f, paramName: nameof(f));

        return Cell.Loop<T>()
            .WithCaptures(reference =>
            {
#pragma warning disable SF1003 // The function is the block of the caller, which the analyzer cannot see into.
                T value = f(reference);
#pragma warning restore SF1003 // The function is the block of the caller, which the analyzer cannot see into.
                return (Cell: Cell.Constant(value), Captures: value);
            })
            .Captures;
    }
}
