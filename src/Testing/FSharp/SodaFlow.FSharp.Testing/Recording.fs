namespace SodaFlow.FSharp.Testing

open System
open System.Collections
open System.Collections.Generic
open SodaFlow

/// <summary>
///     The values of a stream or a cell, in the order that they came, from <c>Stream.record</c> or
///     <c>Cell.record</c>.
/// </summary>
/// <typeparam name="'T">The type of the values.</typeparam>
/// <remarks>
///     The recording holds its listener. Thus, the recording continues while the test keeps the
///     recording, and the test has no listener to keep. A disposal stops the recording. The values that
///     came before it stay.
///
///     The list is the values at the time of the read. A read can occur on a different thread from the
///     values, and an enumeration reads a copy.
/// </remarks>
[<Sealed>]
type Recording<'T> internal (listen: ('T -> unit) -> IListener) =
    let values = List<'T>()
    let mutable isDisposed = false

    // A value can come on a different thread from the disposal. The flag stops it after the disposal.
    let add value =
        lock values (fun () ->
            if not isDisposed then
                values.Add value)

    // The listen of a cell gives the current value before it returns.
    let listener = listen add

    let copy () =
        lock values (fun () -> List.ofSeq values)

    /// <summary>The number of values in the recording.</summary>
    member _.Count = lock values (fun () -> values.Count)

    /// <summary>The value at <paramref name="index" />.</summary>
    /// <param name="index">The position of the value, from zero.</param>
    member _.Item
        with get (index: int) = lock values (fun () -> values[index])

    /// <summary>Gives the values that came, and removes them from the recording.</summary>
    /// <returns>The values that came after the last call, in their order.</returns>
    /// <remarks>
    ///     A test that reads in steps calls this at each step. The values of the step then do not
    ///     include the values of an earlier step.
    /// </remarks>
    member _.TakeAll() : 'T list =
        lock values (fun () ->
            let taken = List.ofSeq values
            values.Clear()
            taken)

    interface IReadOnlyList<'T> with
        member this.Count = this.Count

        member this.Item
            with get index = this[index]

        member _.GetEnumerator() : IEnumerator<'T> = (copy () :> seq<'T>).GetEnumerator()

        member _.GetEnumerator() : IEnumerator =
            (copy () :> IEnumerable).GetEnumerator()

    /// <summary>Stops the recording. The values that came before stay.</summary>
    /// <remarks>A second disposal does nothing.</remarks>
    interface IDisposable with
        member _.Dispose() =
            lock values (fun () -> isDisposed <- true)
            listener.Dispose()
