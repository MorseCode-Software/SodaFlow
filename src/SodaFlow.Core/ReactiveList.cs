using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

// The constructor is internal, thus only the assemblies of SodaFlow can derive
// from this class. A list control relies on the agreement of the two members,
// and a class of a different assembly cannot break it.
/// <summary>
///     A list that SodaFlow keeps, with its content in a cell and its changes, by
///     position, in a stream. A list control binds to it through a factory.
/// </summary>
/// <remarks>
///     The two agree in each transaction: a change applied to the value of
///     <see cref="ItemsCell" /> from before the transaction gives its value after.
///     Thus, only SodaFlow derives from this class.
/// </remarks>
/// <typeparam name="T">The type of the items.</typeparam>
[PublicAPI]
public abstract class ReactiveList<T>
{
    internal ReactiveList()
    {
    }

    /// <summary>The items, in order.</summary>
    public abstract Cell<IReadOnlyList<T>> ItemsCell { get; }

    /// <summary>The change of the items in each transaction that changes them.</summary>
    /// <remarks>
    ///     <para>
    ///         A plain <c>Listen</c> on this stream runs in the transaction, before
    ///         the commit. Thus, a copy of the list that such a listener keeps can
    ///         get the change of a transaction that then fails.
    ///     </para>
    ///     <para>
    ///         <c>ListenOn</c> with a binding scheduler runs the handler after the
    ///         commit, in the sequence of the transactions. Use it to keep a copy of
    ///         the list out of the graph.
    ///     </para>
    /// </remarks>
    public abstract Stream<ListChange<T>> ListChangesStream { get; }
}
