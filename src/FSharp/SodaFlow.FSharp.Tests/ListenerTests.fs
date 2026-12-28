module SodaFlow.FSharp.Tests.ListenerTests

open System
open System.Collections.Generic
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// Two listener types of a user. Each one writes its name at a stop.
type private FirstListener(stops: List<string>) =
    interface IListener with
        member _.Dispose() = stops.Add "first"

type private SecondListener(stops: List<string>) =
    interface IListener with
        member _.Dispose() = stops.Add "second"

type ``Listener Tests``() =

    // The two arguments had one type parameter, thus this call did not compile.
    [<Test>]
    member _.``append takes two listeners of different types``() =
        task {
            let stops = List<string>()

            let both: IListener =
                Listener.append (new FirstListener(stops)) (new SecondListener(stops))

            both.Dispose()

            do! Expect.Sequence([ "first"; "second" ], stops)
        }

    [<Test>]
    member _.``append takes a listener of a user and a listener of the library``() =
        task {
            let stops = List<string>()
            let streamSink = sinkS<int>()
            let values = List<int>()

            let both =
                Listener.append (new FirstListener(stops)) (streamSink |> listenS values.Add)

            streamSink |> sendS 1
            both |> unlistenL
            streamSink |> sendS 2

            do! Expect.Sequence([ 1 ], values)
            do! Expect.Sequence([ "first" ], stops)
        }

    // The shapes that compiled with one type parameter: two listeners of one type, and append as the function of a fold.
    [<Test>]
    member _.``append takes two listeners of one type and goes to a fold``() =
        task {
            let stops = List<string>()

            let both = Listener.append (new FirstListener(stops)) (new FirstListener(stops))

            let listeners: IListener list = [ both; new SecondListener(stops); Listener.empty ]

            (listeners |> List.reduce Listener.append).Dispose()
            (listeners |> List.fold Listener.append Listener.empty).Dispose()

            do! Expect.Sequence([ "first"; "first"; "second"; "first"; "first"; "second" ], stops)
        }
