namespace SodaFlow.FSharp

open System
open System.ComponentModel
open System.Runtime.CompilerServices
open SodaFlow

/// <summary>
///     The builder of the <c>cell</c> expression, which combines cells as the <c>lift</c> functions do.
/// </summary>
/// <remarks>
///     Use the value <c>cell</c>, and not the members of this type. The compiler calls them.
/// </remarks>
// There is no Bind, and that is deliberate. A let! that depends on the value of an earlier let! is a switch, and code
// that switches must show it. Thus, the compiler refuses such a let! with FS0708.
//
// Each member with a number in its name takes that number of sources in one lift. Thus, an expression has the nodes of
// the lift that it is equal to. MergeSources is for a ninth source and each one after it. The compiler puts it on top
// of the members with a number.
[<Sealed>]
type CellBuilder internal () =
    /// <summary>Transforms one cell, as <c>Cell.map</c> does.</summary>
    /// <param name="cell">The cell of the <c>let!</c>.</param>
    /// <param name="f">The code after the <c>let!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never)>]
    member _.BindReturn(cell: Cell<'T1>, f: 'T1 -> 'TResult) : Cell<'TResult> = cell |> Cell.map f

    /// <summary>Combines two cells, as <c>Cell.lift2</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind2Return(cell: Cell<'T1>, cell2: Cell<'T2>, f: struct ('T1 * 'T2) -> 'TResult) : Cell<'TResult> =
        cell.LiftImpl(cell2, Func<_, _, _>(fun value1 value2 -> f (struct (value1, value2))))

    /// <summary>Combines three cells, as <c>Cell.lift3</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="cell3">The third cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind3Return
        (cell: Cell<'T1>, cell2: Cell<'T2>, cell3: Cell<'T3>, f: struct ('T1 * 'T2 * 'T3) -> 'TResult)
        : Cell<'TResult> =
        cell.LiftImpl(cell2, cell3, Func<_, _, _, _>(fun value1 value2 value3 -> f (struct (value1, value2, value3))))

    /// <summary>Combines four cells, as <c>Cell.lift4</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="cell3">The third cell.</param>
    /// <param name="cell4">The fourth cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind4Return
        (
            cell: Cell<'T1>,
            cell2: Cell<'T2>,
            cell3: Cell<'T3>,
            cell4: Cell<'T4>,
            f: struct ('T1 * 'T2 * 'T3 * 'T4) -> 'TResult
        ) : Cell<'TResult> =
        cell.LiftImpl(
            cell2,
            cell3,
            cell4,
            Func<_, _, _, _, _>(fun value1 value2 value3 value4 -> f (struct (value1, value2, value3, value4)))
        )

    /// <summary>Combines five cells, as <c>Cell.lift5</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="cell3">The third cell.</param>
    /// <param name="cell4">The fourth cell.</param>
    /// <param name="cell5">The fifth cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind5Return
        (
            cell: Cell<'T1>,
            cell2: Cell<'T2>,
            cell3: Cell<'T3>,
            cell4: Cell<'T4>,
            cell5: Cell<'T5>,
            f: struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5) -> 'TResult
        ) : Cell<'TResult> =
        cell.LiftImpl(
            cell2,
            cell3,
            cell4,
            cell5,
            Func<_, _, _, _, _, _>(fun value1 value2 value3 value4 value5 ->
                f (struct (value1, value2, value3, value4, value5)))
        )

    /// <summary>Combines six cells, as <c>Cell.lift6</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="cell3">The third cell.</param>
    /// <param name="cell4">The fourth cell.</param>
    /// <param name="cell5">The fifth cell.</param>
    /// <param name="cell6">The sixth cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind6Return
        (
            cell: Cell<'T1>,
            cell2: Cell<'T2>,
            cell3: Cell<'T3>,
            cell4: Cell<'T4>,
            cell5: Cell<'T5>,
            cell6: Cell<'T6>,
            f: struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6) -> 'TResult
        ) : Cell<'TResult> =
        cell.LiftImpl(
            cell2,
            cell3,
            cell4,
            cell5,
            cell6,
            Func<_, _, _, _, _, _, _>(fun value1 value2 value3 value4 value5 value6 ->
                f (struct (value1, value2, value3, value4, value5, value6)))
        )

    /// <summary>Combines seven cells, as <c>Cell.lift7</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="cell3">The third cell.</param>
    /// <param name="cell4">The fourth cell.</param>
    /// <param name="cell5">The fifth cell.</param>
    /// <param name="cell6">The sixth cell.</param>
    /// <param name="cell7">The seventh cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind7Return
        (
            cell: Cell<'T1>,
            cell2: Cell<'T2>,
            cell3: Cell<'T3>,
            cell4: Cell<'T4>,
            cell5: Cell<'T5>,
            cell6: Cell<'T6>,
            cell7: Cell<'T7>,
            f: struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6 * 'T7) -> 'TResult
        ) : Cell<'TResult> =
        cell.LiftImpl(
            cell2,
            cell3,
            cell4,
            cell5,
            cell6,
            cell7,
            Func<_, _, _, _, _, _, _, _>(fun value1 value2 value3 value4 value5 value6 value7 ->
                f (struct (value1, value2, value3, value4, value5, value6, value7)))
        )

    /// <summary>Combines eight cells, as <c>Cell.lift8</c> does.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <param name="cell3">The third cell.</param>
    /// <param name="cell4">The fourth cell.</param>
    /// <param name="cell5">The fifth cell.</param>
    /// <param name="cell6">The sixth cell.</param>
    /// <param name="cell7">The seventh cell.</param>
    /// <param name="cell8">The eighth cell.</param>
    /// <param name="f">The code after the <c>let!</c> and each <c>and!</c>.</param>
    /// <returns>The cell of the result.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never); MethodImpl(MethodImplOptions.NoInlining)>]
    member _.Bind8Return
        (
            cell: Cell<'T1>,
            cell2: Cell<'T2>,
            cell3: Cell<'T3>,
            cell4: Cell<'T4>,
            cell5: Cell<'T5>,
            cell6: Cell<'T6>,
            cell7: Cell<'T7>,
            cell8: Cell<'T8>,
            f: struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6 * 'T7 * 'T8) -> 'TResult
        ) : Cell<'TResult> =
        cell.LiftImpl(
            cell2,
            cell3,
            cell4,
            cell5,
            cell6,
            cell7,
            cell8,
            Func<_, _, _, _, _, _, _, _, _>(fun value1 value2 value3 value4 value5 value6 value7 value8 ->
                f (struct (value1, value2, value3, value4, value5, value6, value7, value8)))
        )

    /// <summary>Puts two cells together into a cell of their two values.</summary>
    /// <param name="cell">The first cell.</param>
    /// <param name="cell2">The second cell.</param>
    /// <returns>The cell of the two values.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never)>]
    member _.MergeSources(cell: Cell<'T1>, cell2: Cell<'T2>) : Cell<struct ('T1 * 'T2)> =
        (cell, cell2) |> Cell.lift2 (fun value1 value2 -> struct (value1, value2))

    /// <summary>Makes a cell that does not change, as <c>Cell.constant</c> does.</summary>
    /// <param name="value">The value of the cell.</param>
    /// <returns>The cell.</returns>
    [<EditorBrowsable(EditorBrowsableState.Never)>]
    member _.Return(value: 'T) : Cell<'T> = Cell.constant value

/// <summary>
///     The <c>cell</c> expression, opened automatically.
/// </summary>
[<AutoOpen>]
module CellExpression =
    /// <summary>
    ///     Combines cells into one cell whose value is a function of all of theirs.
    /// </summary>
    /// <remarks>
    ///     Write <c>let!</c> for the first cell and <c>and!</c> for each cell after it, and end with
    ///     <c>return</c>. The expression is the same as the <c>lift</c> function with the same cells.
    ///     Thus, when some of the cells change in one transaction, the result updates one time, with
    ///     each new value.
    ///
    ///     The code after the cells is the function of the <c>lift</c>, and the rules of that function
    ///     apply to it. It must be pure, and it can run more than one time for one input.
    ///
    ///     A <c>let!</c> after a different <c>let!</c> does not compile, because the second cell could
    ///     then depend on the value of the first. Use <c>Cell.switchC</c> for a cell that a value
    ///     selects.
    /// </remarks>
    let cell = CellBuilder()
