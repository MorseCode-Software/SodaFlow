module SodaFlow.FSharp.Bindable.ObjectModel.Tests.ObjectModelTests

open System.Collections.Generic
open System.Windows.Input
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Bindable.ObjectModel
open SodaFlow.Collections
open SodaFlow.FSharp.Bindable.ObjectModel
open SodaFlow.Tests
open TUnit.Core

// Covers the F# surface rather than the behavior underneath it, which the Core tests already
// pin. What is worth checking here is that each member of the factory reaches the implementation
// it names and carries its scheduler, because the factory is the only way to build a bindable.

let private immediate =
    BindableFactory(BindingScheduler.Immediate) :> IBindableFactory

/// Records that it was asked, then behaves like the immediate scheduler.
type private RecordingScheduler() =
    let mutable posts = 0
    member _.Posts = posts

    interface IBindingScheduler with
        member _.Post action =
            posts <- posts + 1
            BindingScheduler.Immediate.Post action

        /// True throughout, as for the immediate scheduler this delegates to: it runs work on
        /// whichever thread hands it over, so every thread is its binding thread.
        member _.CheckAccess() = true

/// Calls the command and makes the cell false in one transaction. The send runs after that
/// transaction closes, thus it finds the cell false.
let private executeThenDisable (command: ICommand) (parameter: obj) (enabledCellSink: CellSink<bool>) =
    Transaction.run (fun () ->
        command.Execute parameter
        enabledCellSink |> sendC false)

/// Calls CreateBindableAction from a function that is generic in 'T, as a helper of an application
/// does. The compiler selects the general overload here for each 'T.
let private fromAGenericFunction<'T> (streamSink: StreamSink<'T>) : IBindableAction<'T> =
    immediate.CreateBindableAction streamSink

/// A rule of the graph, which gives a new array at each call.
let private validate (text: string) : IReadOnlyList<string> =
    if text.Length < 3 then [| "Too short." |] else [||]

/// The errors of a value, as a binding reads them.
let private errorsOf (value: IValidatedBindableValue<string>) =
    value.GetErrors "Value" |> Seq.cast<string> |> String.concat ","

/// Makes the cell true, and then calls the command.
let private enableThenExecute (command: ICommand) (parameter: obj) (enabledCellSink: CellSink<bool>) =
    enabledCellSink |> sendC true
    command.Execute parameter

type ``Object Model Tests``() =

    [<Test>]
    member _.``one way follows its cell``() =
        task {
            let cellSink = sinkC 0
            use b = immediate.CreateOneWay cellSink
            cellSink |> sendC 7
            do! Expect.Equal(7, b.Value)
        }

    [<Test>]
    member _.``two way pushes writes into the graph``() =
        task {
            let cellSink = sinkC 0
            use b = immediate.CreateTwoWay cellSink
            b.Value <- 5
            do! Expect.Equal(5, cellSink |> sampleC)
            do! Expect.Equal(5, b.Value)
        }

    [<Test>]
    member _.``a parameterless action fires unit and ignores its parameter``() =
        task {
            let streamSink = sinkS<unit>()
            let fired = List<unit>()
            use a = immediate.CreateBindableAction streamSink
            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute "whatever the XAML author bound"
            do! Expect.Equal(1, fired.Count)
        }

    [<Test>]
    member _.``an action with a value carries its parameter``() =
        task {
            let streamSink = sinkS<int>()
            let fired = List<int>()

            use a = immediate.CreateBindableAction streamSink

            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute 42
            do! Expect.Sequence([ 42 ], fired)
        }

    [<Test>]
    member _.``the factory carries its scheduler into a command``() =
        task {
            let scheduler = RecordingScheduler()
            let enabledCellSink = sinkC false
            let factory = BindableFactory(scheduler) :> IBindableFactory
            use a = factory.CreateBindableAction(sinkS<int>(), enabledCellSink)
            enabledCellSink |> sendC true
            do! Expect.True(a.CanExecute null)
            do! Expect.Equal(1, scheduler.Posts)
        }

    [<Test>]
    member _.``the factory carries its scheduler into a value``() =
        task {
            let scheduler = RecordingScheduler()
            let cellSink = sinkC 0
            let factory = BindableFactory(scheduler) :> IBindableFactory
            use b = factory.CreateOneWay cellSink
            cellSink |> sendC 1
            do! Expect.Equal(1, b.Value)
            do! Expect.Equal(1, scheduler.Posts)
        }

    [<Test>]
    member _.``an option action takes a value, an option, or null``() =
        task {
            let streamSink = sinkS<int option>()
            let fired = List<int option>()
            use a = immediate.CreateBindableOptionAction streamSink
            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute 1
            a.Execute(Some 2)
            a.Execute null
            do! Expect.Sequence([ Some 1; Some 2; None ], fired)
        }

    [<Test>]
    member _.``an option action names the type of an incorrect parameter``() =
        task {
            use a = immediate.CreateBindableOptionAction(sinkS<int option>())

            let message =
                try
                    a.Execute "not an int"
                    None
                with :? System.InvalidOperationException as thrown ->
                    Some thrown.Message

            do!
                Expect.Equal(
                    Some(
                        "The command parameter must be of type System.Int32, "
                        + typeof<int option>.FullName
                        + ", or null, but it is System.String."
                    ),
                    message
                )
        }

    // Each type of command from the factory gets Execute from the core command. That Execute
    // reads the enablement cell when it sends. The three tests below show that each type sends
    // nothing when the cell is false at the send. Each type sends its parameter when the cell is
    // true.
    [<Test>]
    member _.``a parameterless action sends nothing when its cell is false at the send``() =
        task {
            let enabledCellSink = sinkC true
            let fired = List<unit>()
            use a = immediate.CreateBindableAction(sinkS<unit>(), enabledCellSink)
            use _ = a.FiringsStream |> listenS fired.Add
            executeThenDisable a null enabledCellSink
            enableThenExecute a null enabledCellSink
            do! Expect.Equal(1, fired.Count)
        }

    [<Test>]
    member _.``an action with a value sends nothing when its cell is false at the send``() =
        task {
            let enabledCellSink = sinkC true
            let fired = List<int>()
            use a = immediate.CreateBindableAction(sinkS<int>(), enabledCellSink)
            use _ = a.FiringsStream |> listenS fired.Add
            executeThenDisable a 1 enabledCellSink
            enableThenExecute a 2 enabledCellSink
            do! Expect.Sequence([ 2 ], fired)
        }

    [<Test>]
    member _.``an option action sends nothing when its cell is false at the send``() =
        task {
            let enabledCellSink = sinkC true
            let fired = List<int option>()
            use a = immediate.CreateBindableOptionAction(sinkS<int option>(), enabledCellSink)
            use _ = a.FiringsStream |> listenS fired.Add
            executeThenDisable a null enabledCellSink
            enableThenExecute a 2 enabledCellSink
            do! Expect.Sequence([ Some 2 ], fired)
        }

    // The general CreateBindableAction compiles for an option sink, and builds the command of
    // CreateBindableOptionAction for it. Before, it built a command that threw for a null parameter
    // and for a value of the inner type.
    [<Test>]
    member _.``the general action on an option sink is the option command``() =
        task {
            let streamSink = sinkS<int option>()
            let fired = List<int option>()
            use a = immediate.CreateBindableAction streamSink
            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute 1
            a.Execute(Some 2)
            a.Execute null
            do! Expect.Sequence([ Some 1; Some 2; None ], fired)
        }

    // A function that is generic in 'T calls the general member for each type of sink. The type
    // of the sink selects the command when the call runs. Before, such a function built a command
    // that threw for a null parameter. For unit, a view could not run the command at all.
    [<Test>]
    member _.``a generic function gets the option command for an option sink``() =
        task {
            let streamSink = sinkS<int option>()
            let fired = List<int option>()
            use a = fromAGenericFunction streamSink
            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute 1
            a.Execute(Some 2)
            a.Execute null
            do! Expect.Sequence([ Some 1; Some 2; None ], fired)
        }

    [<Test>]
    member _.``a generic function gets a command that ignores its parameter for a unit sink``() =
        task {
            let streamSink = sinkS<unit>()
            let fired = List<unit>()
            use a = fromAGenericFunction streamSink
            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute null
            a.Execute 5
            do! Expect.Equal(2, fired.Count)
        }

    [<Test>]
    member _.``a generic function gets a command that carries its parameter for each other sink``() =
        task {
            let streamSink = sinkS<int>()
            let fired = List<int>()
            use a = fromAGenericFunction streamSink
            use _ = a.FiringsStream |> listenS fired.Add
            a.Execute 1
            do! Expect.Sequence([ 1 ], fired)
        }

    [<Test>]
    member _.``each two way value gets the handler of failed writes of the factory``() =
        task {
            let defect = System.InvalidOperationException("The graph refused the value.")
            let failures = List<BindableWriteFailure>()

            let factory =
                BindableFactory(BindingScheduler.Immediate, failures.Add) :> IBindableFactory

            let editsStreamSink = sinkS<int>()

            let acceptedCell =
                editsStreamSink |> mapS (fun v -> if v < 0 then raise defect else v) |> holdS 0

            use fromEdits = factory.CreateTwoWay(acceptedCell, editsStreamSink)
            let cellSink = sinkC 0

            // The listener keeps the map linked, thus a send into the sink runs it.
            use _ =
                cellSink |> mapC (fun v -> if v < 0 then raise defect else v) |> listenC ignore

            use fromSink = factory.CreateTwoWay cellSink
            fromEdits.Value <- -1
            fromSink.Value <- -2
            do! Expect.Sequence([ box -1; box -2 ], failures |> Seq.map (fun failure -> failure.Value))
            do! Expect.Same(defect, failures[0].Exception)
            do! Expect.Equal(0, fromEdits.Value)
        }

    [<Test>]
    member _.``the factory rejects a null handler of failed writes``() =
        task {
            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    BindableFactory(BindingScheduler.Immediate, Unchecked.defaultof<BindableWriteFailure -> unit>)
                    |> ignore)
        }

    [<Test>]
    member _.``the factory rejects a null scheduler``() =
        task {
            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    BindableFactory(Unchecked.defaultof<IBindingScheduler>) |> ignore)
        }

    // The function gives the interface, thus its result has the members of the factory with no cast.
    // The scheduler that it takes is the one that each bindable posts to.
    [<Test>]
    member _.``create gives a factory that carries its scheduler``() =
        task {
            let scheduler = RecordingScheduler()
            let factory = BindableFactory.create scheduler
            let cellSink = sinkC 0
            use b = factory.CreateOneWay cellSink
            cellSink |> sendC 3
            do! Expect.Equal(3, b.Value)
            do! Expect.Equal(1, scheduler.Posts)
        }

    [<Test>]
    member _.``create rejects a null scheduler``() =
        task {
            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    BindableFactory.create (Unchecked.defaultof<IBindingScheduler>) |> ignore)
        }

    // The function gives the handler to the factory that it makes. A factory without it throws each
    // write that failed on the binding thread.
    [<Test>]
    member _.``create with a write failure handler gives a factory that carries its handler``() =
        task {
            let defect = System.InvalidOperationException("The graph refused the value.")
            let failures = List<BindableWriteFailure>()

            let factory =
                BindableFactory.createWithWriteFailureHandler BindingScheduler.Immediate failures.Add

            let cellSink = sinkC 0

            use _ =
                cellSink |> mapC (fun v -> if v < 0 then raise defect else v) |> listenC ignore

            use b = factory.CreateTwoWay cellSink
            b.Value <- -1
            do! Expect.Sequence([ box -1 ], failures |> Seq.map (fun failure -> failure.Value))
            do! Expect.Same(defect, failures[0].Exception)
        }

    [<Test>]
    member _.``create with a write failure handler rejects a null handler``() =
        task {
            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    BindableFactory.createWithWriteFailureHandler
                        BindingScheduler.Immediate
                        (Unchecked.defaultof<BindableWriteFailure -> unit>)
                    |> ignore)
        }

    [<Test>]
    member _.``create with a write failure handler rejects a null scheduler``() =
        task {
            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    BindableFactory.createWithWriteFailureHandler (Unchecked.defaultof<IBindingScheduler>) ignore
                    |> ignore)
        }

    // The list posts each change through the scheduler of the factory. The control gets one event for
    // each operation.
    [<Test>]
    member _.``create list follows the rows of a map through the scheduler of the factory``() =
        task {
            let scheduler = RecordingScheduler()
            let factory = BindableFactory.create scheduler
            let editsStreamSink = sinkS<CollectionEdit<int, int, string>>()

            use rowsList =
                SodaFlow.FSharp.Collections.create id [ Item(1, "a") ] [ editsStreamSink ]
                |> SodaFlow.FSharp.Collections.map (fun key -> sprintf "row %d" key)

            use rows = factory.CreateList rowsList
            let events = List<string>()
            rows.CollectionChanged.Add(fun e -> events.Add(sprintf "%O %d" e.Action e.NewStartingIndex))
            editsStreamSink |> sendS (CollectionEdit<int, int, string>.Add(Item(2, "b")))
            do! Expect.Equal(1, scheduler.Posts)
            do! Expect.Sequence([ "Add 1" ], events)
            do! Expect.Sequence([ "row 1"; "row 2" ], rows)
        }

    [<Test>]
    member _.``create list rejects a null list``() =
        task {
            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    immediate.CreateList(Unchecked.defaultof<ReactiveList<string>>) |> ignore)
        }

    // Each member with an errors cell gives the errors of the graph through the scheduler of the factory,
    // in a job after the job of the value. A wrong value from the view stays.
    [<Test>]
    member _.``two way with an errors cell shows the errors after the value``() =
        task {
            let scheduler = RecordingScheduler()
            let factory = BindableFactory.create scheduler
            let editsStreamSink = sinkS<string>()
            let nameCell = editsStreamSink |> holdS "Alice"
            let cellSink = sinkC "Bob"

            use fromEdits =
                factory.CreateTwoWay(nameCell, editsStreamSink, nameCell |> mapC validate)

            use fromSink = factory.CreateTwoWay(cellSink, cellSink |> mapC validate)
            let log = List<string>()

            for value in [ fromEdits; fromSink ] do
                value.PropertyChanged.Add(fun e -> log.Add(sprintf "%s %s" e.PropertyName value.Value))
                value.ErrorsChanged.Add(fun _ -> log.Add(sprintf "Errors %s %b" (errorsOf value) value.HasErrors))

            fromEdits.Value <- "Al"
            fromSink.Value <- "Bo"
            do! Expect.Equal("Al", nameCell |> sampleC)

            do! Expect.Sequence([ "Value Al"; "Errors Too short. true"; "Value Bo"; "Errors Too short. true" ], log)

            do! Expect.True(scheduler.Posts >= 4)
        }

    // The two members with a comparer give it to the value.
    [<Test>]
    member _.``two way with a comparer and an errors cell uses the comparer``() =
        task {
            let mutable calls = 0

            let comparer =
                { new IEqualityComparer<string> with
                    member _.Equals(x, y) =
                        calls <- calls + 1
                        System.String.Equals(x, y)

                    member _.GetHashCode value = value.GetHashCode() }

            let editsStreamSink = sinkS<string>()
            let nameCell = editsStreamSink |> holdS "Alice"
            let cellSink = sinkC "Bob"

            use fromEdits =
                immediate.CreateTwoWay(nameCell, editsStreamSink, comparer, nameCell |> mapC validate)

            use fromSink = immediate.CreateTwoWay(cellSink, comparer, cellSink |> mapC validate)
            editsStreamSink |> sendS "Al"
            let afterTheEdit = calls
            cellSink |> sendC "Bo"
            do! Expect.True(afterTheEdit > 0)
            do! Expect.True(calls > afterTheEdit)
            do! Expect.Equal("Too short.", errorsOf fromEdits)
            do! Expect.True(fromSink.HasErrors)
        }

    // The implementation checks the errors cell of each member.
    [<Test>]
    member _.``two way rejects a null errors cell``() =
        task {
            let noErrorsCell = Unchecked.defaultof<Cell<IReadOnlyList<string>>>
            let comparer = EqualityComparer<int>.Default

            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    immediate.CreateTwoWay(sinkC 0, noErrorsCell) |> ignore)

            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    immediate.CreateTwoWay(sinkC 0, comparer, noErrorsCell) |> ignore)

            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    immediate.CreateTwoWay(sinkC 0, sinkS<int>(), noErrorsCell) |> ignore)

            do!
                Expect.Throws<System.ArgumentNullException>(fun () ->
                    immediate.CreateTwoWay(sinkC 0, sinkS<int>(), comparer, noErrorsCell) |> ignore)
        }

    // A test replaces the interface, and not the class. Thus, no code derives from the factory.
    [<Test>]
    member _.``the factory is sealed``() =
        task { do! Expect.Equal(true, typeof<BindableFactory>.IsSealed) }
