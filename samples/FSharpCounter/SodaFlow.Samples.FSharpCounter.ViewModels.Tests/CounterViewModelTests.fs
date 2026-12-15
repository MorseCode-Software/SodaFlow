module SodaFlow.Samples.FSharpCounter.ViewModels.Tests.CounterViewModelTests

open System.Windows.Input
open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp.Bindable.ObjectModel
open SodaFlow.Samples.FSharpCounter.ViewModels
open TUnit.Assertions
open TUnit.Assertions.Extensions
open TUnit.Core

// The tests give the view model a factory with the immediate scheduler. Thus, each bindable has
// its new value when the command returns, and no test waits for a UI thread.
let private create () =
    CounterViewModel.create (BindableFactory.create BindingScheduler.Immediate)

let private click (action: IBindableAction) = (action :> ICommand).Execute null

let private canClick (action: IBindableAction) = (action :> ICommand).CanExecute null

type ``Counter view model``() =

    [<Test>]
    member _.``starts at zero with Reset disabled``() =
        task {
            use viewModel = create ()
            let! _ = Assert.That(viewModel.Count.Value).IsEqualTo 0
            let! _ = Assert.That(viewModel.CountText.Value).IsEqualTo "0"
            let! _ = Assert.That(canClick viewModel.Reset).IsFalse()
            ()
        }

    [<Test>]
    member _.``counts each click and enables Reset``() =
        task {
            use viewModel = create ()
            click viewModel.Increment
            click viewModel.Increment
            click viewModel.Increment
            click viewModel.Decrement
            let! _ = Assert.That(viewModel.Count.Value).IsEqualTo 2
            let! _ = Assert.That(viewModel.CountText.Value).IsEqualTo "2"
            let! _ = Assert.That(canClick viewModel.Reset).IsTrue()
            ()
        }

    [<Test>]
    member _.``enables Reset below zero too``() =
        task {
            use viewModel = create ()
            click viewModel.Decrement
            let! _ = Assert.That(viewModel.Count.Value).IsEqualTo -1
            let! _ = Assert.That(canClick viewModel.Reset).IsTrue()
            ()
        }

    [<Test>]
    member _.``Reset goes to zero and disables itself``() =
        task {
            use viewModel = create ()
            click viewModel.Increment
            click viewModel.Increment
            click viewModel.Reset
            let! _ = Assert.That(viewModel.Count.Value).IsEqualTo 0
            let! _ = Assert.That(viewModel.CountText.Value).IsEqualTo "0"
            let! _ = Assert.That(canClick viewModel.Reset).IsFalse()
            ()
        }

    // A bindable that was disposed keeps its last value, and a command that was disposed sends
    // nothing and cannot execute. Thus, a click after Dispose changes nothing.
    [<Test>]
    member _.``does nothing after Dispose``() =
        task {
            let viewModel = create ()
            click viewModel.Increment
            viewModel.Dispose()
            click viewModel.Increment
            let! _ = Assert.That(viewModel.Count.Value).IsEqualTo 1
            let! _ = Assert.That(canClick viewModel.Reset).IsFalse()
            ()
        }
