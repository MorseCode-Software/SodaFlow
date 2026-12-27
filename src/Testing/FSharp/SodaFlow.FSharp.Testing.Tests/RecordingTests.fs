module SodaFlow.FSharp.Testing.Tests.RecordingTests

open System
open SodaFlow.FSharp
open SodaFlow.FSharp.Testing
open SodaFlow.Tests
open TUnit.Core

type ``Recording Tests``() =

    [<Test>]
    member _.``A recording of a stream holds each value in its order``() =
        task {
            let valuesStreamSink = sinkS<int>()
            use values = valuesStreamSink |> Stream.record

            valuesStreamSink |> sendS 1
            valuesStreamSink |> sendS 2

            do! Expect.Sequence([ 1; 2 ], values)
            do! Expect.Equal(2, values.Count)
            do! Expect.Equal(2, values[1])
        }

    [<Test>]
    member _.``A recording of a cell starts with the current value``() =
        task {
            let nameCellSink = sinkC "a"
            use names = nameCellSink |> Cell.record

            do! Expect.Sequence([ "a" ], names)

            nameCellSink |> sendC "b"

            do! Expect.Sequence([ "a"; "b" ], names)
        }

    [<Test>]
    member _.``TakeAll gives the values and removes them``() =
        task {
            let valuesStreamSink = sinkS<int>()
            use values = valuesStreamSink |> Stream.record

            valuesStreamSink |> sendS 1
            valuesStreamSink |> sendS 2

            do! Expect.Equal([ 1; 2 ], values.TakeAll())
            do! Expect.Equal(0, values.Count)

            valuesStreamSink |> sendS 3

            do! Expect.Equal([ 3 ], values.TakeAll())
        }

    [<Test>]
    member _.``A disposal stops the recording and keeps the values``() =
        task {
            let valuesStreamSink = sinkS<int>()
            let values = valuesStreamSink |> Stream.record

            valuesStreamSink |> sendS 1
            (values :> IDisposable).Dispose()
            valuesStreamSink |> sendS 2
            (values :> IDisposable).Dispose()

            do! Expect.Sequence([ 1 ], values)
        }
