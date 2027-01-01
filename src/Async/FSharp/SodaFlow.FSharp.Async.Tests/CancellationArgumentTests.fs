module SodaFlow.FSharp.Async.Tests.CancellationArgumentTests

open System
open System.Collections.Concurrent
open System.Collections.Generic
open System.Threading
open System.Threading.Tasks
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Async
open SodaFlow.FSharp.Async
open SodaFlow.FSharp.Async.Tests.TestUtil
open SodaFlow.Tests
open TUnit.Core

// Each mapAsync and listenAsync function gives its cancellation arguments to the core by hand. A
// function that drops one makes a pipeline that a caller cannot cancel, and no other test sees
// that. Each row calls one function with one argument at a value that changes the behavior. Then,
// the row reads which tokens the pipeline canceled. The functions with no comparer take no
// cancelMatchingComparer, thus they have no row for it.

/// The function that a row calls.
type Wrapper =
    | MapAsync = 0
    | MapAsyncWithCancelMatchingComparer = 1
    | MapAsyncWithInputConverter = 2
    | MapAsyncWithInputConverterAndCancelMatchingComparer = 3
    | ListenAsync = 4
    | ListenAsyncWithCancelMatchingComparer = 5
    | ListenAsyncWithInputConverter = 6
    | ListenAsyncWithInputConverterAndCancelMatchingComparer = 7

/// The argument that a row sets, and the event that the row then makes.
type Argument =
    /// A cancelAll stream, and a send on it.
    | CancelAll = 0
    /// A cancelMatching stream, and a send of "a" on it.
    | CancelMatching = 1
    /// A cancelMatching stream and a comparer that ignores case, and a send of "b" on the stream.
    | CancelMatchingComparer = 2
    /// cancelOnDispose true, and a disposal.
    | CancelOnDisposeTrue = 3
    /// cancelOnDispose false, and a disposal.
    | CancelOnDisposeFalse = 4

/// An operation and a handler that record the token of each input. They do not obey the token.
/// They wait for ReleaseAll, thus the tokens stay live while a row reads them.
type private TokenRecorder() =
    let release = TaskCompletionSource<bool>()
    let tokens = ConcurrentDictionary<string, CancellationToken>()

    let sorted (inputs: string seq) =
        inputs |> Seq.sortWith (fun a b -> String.CompareOrdinal(a, b)) |> List.ofSeq

    member _.Handler: string -> CancellationToken -> Task =
        fun input token ->
            tokens[input] <- token
            release.Task :> Task

    member this.Operation: string -> ResultFactory<string> -> CancellationToken -> Task<MapAsyncResult<string>> =
        fun input resultFactory token ->
            task {
                do! this.Handler input token
                return resultFactory.FromValue input
            }

    member _.Started() = tokens.Keys |> sorted

    member _.Canceled() =
        tokens
        |> Seq.filter (fun pair -> pair.Value.IsCancellationRequested)
        |> Seq.map (fun pair -> pair.Key)
        |> sorted

    // The continuations run on this thread, thus each item ends before this call returns.
    member _.ReleaseAll() = release.TrySetResult true |> ignore

// Both strategies start each value at its admission. The strategy of the converter functions puts
// each value in a group of its own.
let private start
    (wrapper: Wrapper)
    (recorder: TokenRecorder)
    (cancelAll: Stream<unit> option)
    (cancelMatching: Stream<IReadOnlyCollection<string>> option)
    (cancelOnDispose: bool)
    (cancelMatchingComparer: IEqualityComparer<string>)
    (source: Stream<string>)
    : IDisposable =
    let resultsStreamSink = sinkS<string>()
    let errorsStreamSink = sinkS<exn>()

    let groupStrategy () =
        queuePerGroupStrategy (fun (c: char) -> c)

    let firstChar (v: string) = v[0]

    match wrapper with
    | Wrapper.MapAsync ->
        source
        |> mapAsync
            resultsStreamSink
            errorsStreamSink
            unexpected
            recorder.Operation
            (parallelStrategy ())
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | Wrapper.MapAsyncWithCancelMatchingComparer ->
        source
        |> mapAsyncWithCancelMatchingComparer
            cancelMatchingComparer
            resultsStreamSink
            errorsStreamSink
            unexpected
            recorder.Operation
            (parallelStrategy ())
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | Wrapper.MapAsyncWithInputConverter ->
        source
        |> mapAsyncWithInputConverter
            resultsStreamSink
            errorsStreamSink
            unexpected
            recorder.Operation
            (groupStrategy ())
            firstChar
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | Wrapper.MapAsyncWithInputConverterAndCancelMatchingComparer ->
        source
        |> mapAsyncWithInputConverterAndCancelMatchingComparer
            cancelMatchingComparer
            resultsStreamSink
            errorsStreamSink
            unexpected
            recorder.Operation
            (groupStrategy ())
            firstChar
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | Wrapper.ListenAsync ->
        source
        |> listenAsync unexpected recorder.Handler (parallelStrategy ()) cancelAll cancelMatching cancelOnDispose
        :> IDisposable
    | Wrapper.ListenAsyncWithCancelMatchingComparer ->
        source
        |> listenAsyncWithCancelMatchingComparer
            cancelMatchingComparer
            unexpected
            recorder.Handler
            (parallelStrategy ())
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | Wrapper.ListenAsyncWithInputConverter ->
        source
        |> listenAsyncWithInputConverter
            unexpected
            recorder.Handler
            (groupStrategy ())
            firstChar
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | Wrapper.ListenAsyncWithInputConverterAndCancelMatchingComparer ->
        source
        |> listenAsyncWithInputConverterAndCancelMatchingComparer
            cancelMatchingComparer
            unexpected
            recorder.Handler
            (groupStrategy ())
            firstChar
            cancelAll
            cancelMatching
            cancelOnDispose
        :> IDisposable
    | _ -> raise (ArgumentOutOfRangeException(nameof wrapper))

type ``Cancellation argument Tests``() =

    // The pipeline cancels a token after the release of the lock, on the thread of the send or of
    // the disposal. Thus, each cancel ran when that call returns, and the row reads the tokens then.
    [<Test>]
    [<Arguments(Wrapper.MapAsync, Argument.CancelAll)>]
    [<Arguments(Wrapper.MapAsync, Argument.CancelMatching)>]
    [<Arguments(Wrapper.MapAsync, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.MapAsync, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.MapAsyncWithCancelMatchingComparer, Argument.CancelAll)>]
    [<Arguments(Wrapper.MapAsyncWithCancelMatchingComparer, Argument.CancelMatching)>]
    [<Arguments(Wrapper.MapAsyncWithCancelMatchingComparer, Argument.CancelMatchingComparer)>]
    [<Arguments(Wrapper.MapAsyncWithCancelMatchingComparer, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.MapAsyncWithCancelMatchingComparer, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverter, Argument.CancelAll)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverter, Argument.CancelMatching)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverter, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverter, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelAll)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelMatching)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelMatchingComparer)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.MapAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.ListenAsync, Argument.CancelAll)>]
    [<Arguments(Wrapper.ListenAsync, Argument.CancelMatching)>]
    [<Arguments(Wrapper.ListenAsync, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.ListenAsync, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.ListenAsyncWithCancelMatchingComparer, Argument.CancelAll)>]
    [<Arguments(Wrapper.ListenAsyncWithCancelMatchingComparer, Argument.CancelMatching)>]
    [<Arguments(Wrapper.ListenAsyncWithCancelMatchingComparer, Argument.CancelMatchingComparer)>]
    [<Arguments(Wrapper.ListenAsyncWithCancelMatchingComparer, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.ListenAsyncWithCancelMatchingComparer, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverter, Argument.CancelAll)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverter, Argument.CancelMatching)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverter, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverter, Argument.CancelOnDisposeFalse)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelAll)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelMatching)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelMatchingComparer)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelOnDisposeTrue)>]
    [<Arguments(Wrapper.ListenAsyncWithInputConverterAndCancelMatchingComparer, Argument.CancelOnDisposeFalse)>]
    member _.``each wrapper gives the cancellation argument to the pipeline``(wrapper: Wrapper, argument: Argument) =
        task {
            let sourceStreamSink = sinkS<string>()
            let cancelAllStreamSink = sinkS<unit>()
            let cancelMatchingStreamSink = sinkS<IReadOnlyCollection<string>>()
            let recorder = TokenRecorder()

            let cancelAll =
                if argument = Argument.CancelAll then
                    Some(cancelAllStreamSink :> Stream<unit>)
                else
                    None

            let cancelMatching =
                if argument = Argument.CancelMatching || argument = Argument.CancelMatchingComparer then
                    Some(cancelMatchingStreamSink :> Stream<IReadOnlyCollection<string>>)
                else
                    None

            let cancelMatchingComparer =
                if argument = Argument.CancelMatchingComparer then
                    StringComparer.OrdinalIgnoreCase :> IEqualityComparer<string>
                else
                    EqualityComparer<string>.Default :> IEqualityComparer<string>

            let status =
                sourceStreamSink
                |> start
                    wrapper
                    recorder
                    cancelAll
                    cancelMatching
                    (argument <> Argument.CancelOnDisposeFalse)
                    cancelMatchingComparer

            sourceStreamSink |> sendS "a"
            sourceStreamSink |> sendS "B"

            do! Expect.Sequence([ "B"; "a" ], recorder.Started())

            match argument with
            | Argument.CancelAll -> cancelAllStreamSink |> sendS ()
            | Argument.CancelMatching -> cancelMatchingStreamSink |> sendS ([| "a" |] :> IReadOnlyCollection<string>)
            | Argument.CancelMatchingComparer ->
                cancelMatchingStreamSink |> sendS ([| "b" |] :> IReadOnlyCollection<string>)
            | _ -> status.Dispose()

            let expected =
                match argument with
                | Argument.CancelAll
                | Argument.CancelOnDisposeTrue -> [ "B"; "a" ]
                | Argument.CancelMatching -> [ "a" ]
                | Argument.CancelMatchingComparer -> [ "B" ]
                | _ -> []

            do! Expect.Sequence(expected, recorder.Canceled(), $"{wrapper} must give {argument} to the pipeline")

            status.Dispose()
            recorder.ReleaseAll()
        }
