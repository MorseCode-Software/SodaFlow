using System;
using System.Collections.Generic;
using JetBrains.Annotations;

namespace SodaFlow;

/// <summary>
///     The operations available on a <see cref="Cell{T}" />.
/// </summary>
/// <remarks>
///     A cell is a behavior that also gives the stream of its own changes. Thus,
///     it has everything in <see cref="BehaviorExtensionMethods" />, and the
///     operations that use those updates. Build the graph in a
///     <see cref="Transaction.Run{T}(System.Func{T})" />, thus the listener gets
///     the first firing. That is most important with <see cref="Values{T}" />,
///     which always fires immediately.
/// </remarks>
[PublicAPI]
public static class CellExtensionMethods
{
    /// <summary>
    ///     Sample the current value of the cell.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>The current value of the cell.</returns>
    /// <remarks>
    ///     <para>
    ///         The functions that the primitives give to a stream can call this
    ///         method. Those primitives are
    ///         <see
    ///             cref="StreamExtensionMethods.Map{T, TResult}(Stream{T}, Func{T,TResult})" />
    ///         , where a call here is the same as a snapshot of the cell,
    ///         <see
    ///             cref=" StreamExtensionMethods.Snapshot{T, T2, TResult}(Stream{T}, Cell{T2}, Func{T, T2, TResult})" />
    ///         ,
    ///         <see cref="StreamExtensionMethods.Filter{T}(Stream{T}, Func{T, bool})" />
    ///         , and
    ///         <see
    ///             cref="StreamExtensionMethods.Merge{T}(Stream{T}, Stream{T}, Func{T, T, T})" />
    ///         .
    ///     </para>
    ///     <para>
    ///         Usually, use <see cref="Listen{T}(Cell{T}, Action{T})" /> as a
    ///         replacement, thus the code keeps each update. But this method is
    ///         correct in many conditions.
    ///     </para>
    ///     <para>
    ///         It can be best to use this method in an explicit transaction (using
    ///         <see cref="Transaction.Run{T}(Func{T})" /> or
    ///         <see cref="Transaction.RunVoid(Action)" />). For example, a c.Sample()
    ///         in an explicit transaction, with a c.Updates().Listen(...),
    ///         captures the current value and each update. The code keeps each value
    ///         between the two.
    ///     </para>
    /// </remarks>
    public static T Sample<T>(this Cell<T> c) => c.SampleImpl();

    /// <summary>
    ///     Sample the current value of the cell lazily.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>
    ///     A lazy sample of the current value of the cell. Only SodaFlow reads it,
    ///     at the end of the transaction, and a transaction that fails forgets it.
    /// </returns>
    /// <remarks>
    ///     This is a variant of <see cref="Sample{T}" /> that works with a
    ///     <see cref="LoopedCell{T}" /> before its loop closes. Use it in code that
    ///     can get a <see cref="LoopedCell{T}" /> argument. See
    ///     <see
    ///         cref="StreamExtensionMethods.HoldLazy{T}(Stream{T}, LazySample{T})" />.
    /// </remarks>
    public static LazySample<T> SampleLazy<T>(this Cell<T> c) => c.SampleLazyImpl();

    /// <summary>
    ///     Gets the stream of discrete updates to this cell.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>
    ///     The stream of discrete updates to this cell.
    /// </returns>
    public static Stream<T> Updates<T>(this Cell<T> c) => c.UpdatesImpl;

    /// <summary>
    ///     Gets the stream of values of this cell.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>
    ///     The stream of values of this cell.
    /// </returns>
    /// <remarks>
    ///     This stream is the same as the stream from
    ///     <see cref="Updates{T}(Cell{T})" />, but it also fires during the
    ///     transaction that gave it.
    ///     To see the first value, call this method and listen to its stream in the
    ///     same explicit transaction.
    /// </remarks>
    public static Stream<T> Values<T>(this Cell<T> c) => c.ValuesImpl;

    /// <summary>
    ///     Return a reference to this <see cref="Cell{T}" /> as a
    ///     <see cref="Behavior{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>
    ///     A reference to this <see cref="Cell{T}" /> as a
    ///     <see cref="Behavior{T}" />.
    /// </returns>
    public static Behavior<T> AsBehavior<T>(this Cell<T> c) => c;

    /// <summary>
    ///     Return a reference to this <see cref="Cell{T}" /> as a
    ///     <see cref="Cell{T}" />.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>This cell.</returns>
    /// <remarks>
    ///     This does nothing at run time. In a loop block, it marks a value that comes
    ///     from the placeholder as one that no callee reads before the loop closes.
    ///     Write it at the argument that the promise is about. A static analyzer reads
    ///     the mark, and the compiler does not.
    /// </remarks>
    public static Cell<T> AsCell<T>(this Cell<T> c) => c;

    /// <summary>
    ///     Listen to the value of this cell. The handler runs one time with the current
    ///     value, in the transaction of this call, before this method returns. Then it
    ///     runs for each update. The listener from this call listens while the caller
    ///     keeps it. A call to
    ///     <see cref="IDisposable.Dispose" /> stops the listener, and the
    ///     listener also stops when a GC collects it. This is an OPERATIONAL mechanism
    ///     for interfacing between the world of I/O and FRP.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="handler">The handler to run with each value.</param>
    /// <returns>
    ///     An <see cref="IListener" />. Keep it for as long as the handler must run.
    ///     A call to its <see cref="IDisposable.Dispose" /> stops the listener.
    /// </returns>
    /// <remarks>
    ///     <para>
    ///         Make no assumption about the thread that calls the handler, and the
    ///         handler must not block. The handler must not call
    ///         <see cref="StreamSinkExtensionMethods.Send{T}" /> or
    ///         <see cref="CellSinkExtensionMethods.Send{T}" />. They throw an
    ///         exception, because this method is not for the definition of a new
    ///         primitive.
    ///     </para>
    ///     <para>
    ///         The listener from this call keeps the cell and the graph behind it in
    ///         memory. Only the caller keeps the listener in memory. Thus, keep the
    ///         listener in a field or in a <c>using</c> statement for as long as the
    ///         handler must run. Code that discards the listener compiles, and the
    ///         handler then stops with no message when a GC collects the listener.
    ///     </para>
    /// </remarks>
    public static IListener Listen<T>(this Cell<T> c, Action<T> handler) => c.ListenImpl(handler);

    /// <summary>
    ///     Transforms the values of a cell with the given function. The cell from this
    ///     call has the value of that function on the value of the input cell.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="TResult">The type of values fired by the returned cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="f">
    ///     Function to apply to change the values.  It must be a pure function.
    /// </param>
    /// <returns>
    ///     A cell which fires values transformed by <paramref name="f" /> for each
    ///     value fired by this cell.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Map<T, TResult>(this Cell<T> c, Func<T, TResult> f) => c.MapImpl(f);

    /// <summary>
    ///     Lift a binary function into cells, so the returned cell always reflects the
    ///     specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="T2">The type of second cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the binary function applied to the
    ///     input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, TResult>(this Cell<T> c, Cell<T2> c2, Func<T, T2, TResult> f) =>
        c.LiftImpl(b2: c2, f: f);

    /// <summary>
    ///     Lift a ternary function into cells, so the returned cell always reflects
    ///     the specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="T2">The type of second cell.</typeparam>
    /// <typeparam name="T3">The type of third cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="c3">The third cell.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the ternary function applied to the
    ///     input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, T3, TResult>(
        this Cell<T> c,
        Cell<T2> c2,
        Cell<T3> c3,
        Func<T, T2, T3, TResult> f) =>
        c.LiftImpl(b2: c2, b3: c3, f: f);

    /// <summary>
    ///     Lift a quaternary function into cells, so the returned cell always reflects
    ///     the specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="T2">The type of second cell.</typeparam>
    /// <typeparam name="T3">The type of third cell.</typeparam>
    /// <typeparam name="T4">The type of fourth cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="c3">The third cell.</param>
    /// <param name="c4">The fourth cell.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the quaternary function applied to
    ///     the input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, T3, T4, TResult>(
        this Cell<T> c,
        Cell<T2> c2,
        Cell<T3> c3,
        Cell<T4> c4,
        Func<T, T2, T3, T4, TResult> f) =>
        c.LiftImpl(b2: c2, b3: c3, b4: c4, f: f);

    /// <summary>
    ///     Lift a 5-argument function into cells, so the returned cell always reflects
    ///     the specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="T2">The type of second cell.</typeparam>
    /// <typeparam name="T3">The type of third cell.</typeparam>
    /// <typeparam name="T4">The type of fourth cell.</typeparam>
    /// <typeparam name="T5">The type of fifth cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="c3">The third cell.</param>
    /// <param name="c4">The fourth cell.</param>
    /// <param name="c5">The fifth cell.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the 5-argument function applied to
    ///     the input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, T3, T4, T5, TResult>(
        this Cell<T> c,
        Cell<T2> c2,
        Cell<T3> c3,
        Cell<T4> c4,
        Cell<T5> c5,
        Func<T, T2, T3, T4, T5, TResult> f) =>
        c.LiftImpl(b2: c2, b3: c3, b4: c4, b5: c5, f: f);

    /// <summary>
    ///     Lift a 6-argument function into cells, so the returned cell always reflects
    ///     the specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="T2">The type of second cell.</typeparam>
    /// <typeparam name="T3">The type of third cell.</typeparam>
    /// <typeparam name="T4">The type of fourth cell.</typeparam>
    /// <typeparam name="T5">The type of fifth cell.</typeparam>
    /// <typeparam name="T6">The type of sixth cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="c3">The third cell.</param>
    /// <param name="c4">The fourth cell.</param>
    /// <param name="c5">The fifth cell.</param>
    /// <param name="c6">The sixth cell.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the 6-argument function applied to
    ///     the input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, T3, T4, T5, T6, TResult>(
        this Cell<T> c,
        Cell<T2> c2,
        Cell<T3> c3,
        Cell<T4> c4,
        Cell<T5> c5,
        Cell<T6> c6,
        Func<T, T2, T3, T4, T5, T6, TResult> f) =>
        c.LiftImpl(b2: c2, b3: c3, b4: c4, b5: c5, b6: c6, f: f);

    /// <summary>
    ///     Lifts a function of seven arguments into cells. The cell from this call
    ///     always has the value of that function on the values of the input cells.
    /// </summary>
    /// <typeparam name="T">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="T7">The type of the seventh cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The first cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="c3">The third cell.</param>
    /// <param name="c4">The fourth cell.</param>
    /// <param name="c5">The fifth cell.</param>
    /// <param name="c6">The sixth cell.</param>
    /// <param name="c7">The seventh cell.</param>
    /// <param name="f">
    ///     The function to lift into the cells. It must be a pure
    ///     function.
    /// </param>
    /// <returns>
    ///     A cell with the value of <paramref name="f" /> on the values of the input
    ///     cells.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, T3, T4, T5, T6, T7, TResult>(
        this Cell<T> c,
        Cell<T2> c2,
        Cell<T3> c3,
        Cell<T4> c4,
        Cell<T5> c5,
        Cell<T6> c6,
        Cell<T7> c7,
        Func<T, T2, T3, T4, T5, T6, T7, TResult> f) =>
        c.LiftImpl(b2: c2, b3: c3, b4: c4, b5: c5, b6: c6, b7: c7, f: f);

    /// <summary>
    ///     Lifts a function of eight arguments into cells. The cell from this call
    ///     always has the value of that function on the values of the input cells.
    /// </summary>
    /// <typeparam name="T">The type of the first cell.</typeparam>
    /// <typeparam name="T2">The type of the second cell.</typeparam>
    /// <typeparam name="T3">The type of the third cell.</typeparam>
    /// <typeparam name="T4">The type of the fourth cell.</typeparam>
    /// <typeparam name="T5">The type of the fifth cell.</typeparam>
    /// <typeparam name="T6">The type of the sixth cell.</typeparam>
    /// <typeparam name="T7">The type of the seventh cell.</typeparam>
    /// <typeparam name="T8">The type of the eighth cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The first cell.</param>
    /// <param name="c2">The second cell.</param>
    /// <param name="c3">The third cell.</param>
    /// <param name="c4">The fourth cell.</param>
    /// <param name="c5">The fifth cell.</param>
    /// <param name="c6">The sixth cell.</param>
    /// <param name="c7">The seventh cell.</param>
    /// <param name="c8">The eighth cell.</param>
    /// <param name="f">
    ///     The function to lift into the cells. It must be a pure
    ///     function.
    /// </param>
    /// <returns>
    ///     A cell with the value of <paramref name="f" /> on the values of the input
    ///     cells.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, T2, T3, T4, T5, T6, T7, T8, TResult>(
        this Cell<T> c,
        Cell<T2> c2,
        Cell<T3> c3,
        Cell<T4> c4,
        Cell<T5> c5,
        Cell<T6> c6,
        Cell<T7> c7,
        Cell<T8> c8,
        Func<T, T2, T3, T4, T5, T6, T7, T8, TResult> f) =>
        c.LiftImpl(b2: c2, b3: c3, b4: c4, b5: c5, b6: c6, b7: c7, b8: c8, f: f);

    /// <summary>
    ///     Apply a value in a cell to a function in a cell.  This is the primitive for
    ///     all function lifting.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="cf">The cell containing the function to apply the value to.</param>
    /// <returns>
    ///     A cell whose value is the result of applying the current function in cell
    ///     <paramref name="cf" /> to this cell's current value.
    /// </returns>
    public static Cell<TResult> Apply<T, TResult>(this Cell<T> c, Cell<Func<T, TResult>> cf) => c.ApplyImpl(cf);

    /// <summary>
    ///     Return a cell that updates only to a value that is different from the
    ///     last value that it sent.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <returns>
    ///     A cell that updates only to a value that is different from the last value
    ///     that it sent.
    /// </returns>
    public static Cell<T> Calm<T>(this Cell<T> c) => c.CalmImpl(EqualityComparer<T>.Default.Equals);

    /// <summary>
    ///     Return a cell that updates only to a value that is different from the
    ///     last value that it sent.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="comparer">
    ///     The equality comparer that gives true when two items are
    ///     equal.
    /// </param>
    /// <returns>
    ///     A cell that updates only to a value that is different from the last value
    ///     that it sent.
    /// </returns>
    public static Cell<T> Calm<T>(this Cell<T> c, IEqualityComparer<T> comparer) => c.CalmImpl(comparer.Equals);

    /// <summary>
    ///     Return a cell that updates only to a value that is different from the
    ///     last value that it sent.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="c">The cell.</param>
    /// <param name="areEqual">The function that gives true when two items are equal.</param>
    /// <returns>
    ///     A cell that updates only to a value that is different from the last value
    ///     that it sent.
    /// </returns>
    public static Cell<T> Calm<T>(this Cell<T> c, Func<T, T, bool> areEqual) => c.CalmImpl(areEqual);

    /// <summary>
    ///     Unwrap a behavior in a cell to give a time-varying behavior implementation.
    /// </summary>
    /// <typeparam name="T">The type of the behavior.</typeparam>
    /// <param name="cba">The cell containing a behavior.</param>
    /// <returns>The unwrapped behavior.</returns>
    public static Behavior<T> SwitchB<T>(this Cell<Behavior<T>> cba) => cba.SwitchBImpl<T, Behavior<T>>();

    /// <summary>
    ///     Unwrap a cell in a second cell to give a time-varying cell implementation.
    /// </summary>
    /// <typeparam name="T">The type of the cell.</typeparam>
    /// <param name="cca">The cell that holds a second cell.</param>
    /// <returns>The unwrapped cell.</returns>
    public static Cell<T> SwitchC<T>(this Cell<Cell<T>> cca) => cca.SwitchCImpl<T, Cell<T>>();

    /// <summary>
    ///     Unwrap a stream in a cell to give a time-varying stream implementation. At
    ///     a change to the cell, the output stream fires the simultaneous firing, if
    ///     there is one. That firing comes from the stream that the cell held at the
    ///     start of the transaction.
    /// </summary>
    /// <typeparam name="T">The type of the stream.</typeparam>
    /// <param name="csa">The cell containing the stream.</param>
    /// <returns>The unwrapped stream.</returns>
    public static Stream<T> SwitchS<T>(this Cell<Stream<T>> csa) => csa.SwitchSImpl<T, Stream<T>>();

    /// <summary>
    ///     Lift a function into a collection of cells, so the returned cell always
    ///     reflects the specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cells.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The collection of cells.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the function applied to the
    ///     input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, TResult>(
        this IEnumerable<Cell<T>> c,
        Func<IReadOnlyList<T>, TResult> f) =>
        c.LiftCellsImpl(f);

    /// <summary>
    ///     Lift a function into a collection of cells, so the returned cell always
    ///     reflects the specified function applied to the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cells.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="c">The collection of cells.</param>
    /// <param name="f">The binary function to lift into the cells.</param>
    /// <returns>
    ///     A cell containing values resulting from the function applied to the
    ///     input cells' values.
    /// </returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<TResult> Lift<T, TResult>(
        this IReadOnlyCollection<Cell<T>> c,
        Func<IReadOnlyList<T>, TResult> f) =>
        c.LiftCellsImpl(f);

    /// <summary>
    ///     Lift into a collection of cells, so the returned cell always reflects a
    ///     list of the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cells.</typeparam>
    /// <param name="c">The collection of cells.</param>
    /// <returns>A cell containing a list of the input cells' values.</returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<IReadOnlyList<T>> Lift<T>(this IEnumerable<Cell<T>> c) =>
        c.LiftCellsImpl<T, Cell<T>, IReadOnlyList<T>>(static v => v);

    /// <summary>
    ///     Lift into a collection of cells, so the returned cell always reflects a
    ///     list of the input cells' values.
    /// </summary>
    /// <typeparam name="T">The type of the cells.</typeparam>
    /// <param name="c">The collection of cells.</param>
    /// <returns>A cell containing a list of the input cells' values.</returns>
    /// <remarks>
    ///     When nothing listens to the result, the function runs only when a read
    ///     or a listen needs the value. Thus, a throw from the function comes from
    ///     that read or that listen, and the send that changed the input commits.
    ///     Give the function a result for each input.
    /// </remarks>
    public static Cell<IReadOnlyList<T>> Lift<T>(this IReadOnlyCollection<Cell<T>> c) =>
        c.LiftCellsImpl<T, Cell<T>, IReadOnlyList<T>>(static v => v);
}
