/// <summary>
///     Creating cell stream sinks - stream sinks that a caller can hold to make a cell.
/// </summary>
/// <remarks>
///     A cell stream sink keeps the last value when it gets more than one <c>StreamSink.send</c> in
///     one transaction, as a cell sink does. A plain stream sink throws an exception at the second
///     send. A hold of the two kinds of sink is the same, and gives the initial value of the cell.
/// </remarks>
module SodaFlow.FSharp.CellStreamSink

open System
open System.Runtime.CompilerServices
open SodaFlow

// The functions are obsolete, and they call the obsolete members of the core that they wrap.
#nowarn "44"

/// <summary>
/// Creates a cell stream sink. It keeps the last value of more than one <c>StreamSink.send</c> in
/// one transaction.
/// </summary>
/// <typeparam name="'a">The type of the values the cell stream sink fires.</typeparam>
/// <returns>A new cell stream sink.</returns>
[<Obsolete("Use StreamSink.createWithCoalesce StreamSink.keepLatest. The next major version removes this function.")>]
[<MethodImpl(MethodImplOptions.NoInlining)>]
let create<'a> () = CellInternal.CreateStreamSinkImpl<'a>()

/// <summary>
///     Creates a cell stream sink that combines the values of more than one
///     <c>StreamSink.send</c> in one transaction.
/// </summary>
/// <param name="coalesce">
///     Puts two values from the same transaction together. It receives the value from before this
///     send and the new value, in that sequence.
/// </param>
/// <returns>A new cell stream sink.</returns>
[<Obsolete("Use StreamSink.createWithCoalesce. The next major version removes this function.")>]
[<MethodImpl(MethodImplOptions.NoInlining)>]
let createWithCoalesce coalesce =
    CellInternal.CreateStreamSinkImpl(Func<_, _, _> coalesce)
