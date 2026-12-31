/// <summary>
///     A counter, in approximately twenty lines of graph.
/// </summary>
/// <remarks>
///     This is the graph of the C# Counter, written in F#. There is no
///     mutable count, no <c>PropertyChanged</c> for the count, and no code that
///     must examine the enabled state of Reset again. The count is a fold across
///     a stream of edits. The label and the enabled state of Reset are functions
///     of the count. Thus, the three values are always in agreement.
/// </remarks>
[<RequireQualifiedAccess>]
module SodaFlow.Samples.FSharpCounter.ViewModels.CounterViewModel

open System.Globalization
open SodaFlow.Bindable.ObjectModel
open SodaFlow.FSharp
open SodaFlow.FSharp.Bindable.ObjectModel

/// <summary>
///     Builds the graph and the bindables of a counter.
/// </summary>
/// <param name="bindableFactory">
///     The factory that makes each bindable. A test gives one with
///     <c>BindingScheduler.Immediate</c>.
/// </param>
/// <remarks>
///     The object expression is the view model. It only holds the finished
///     graph, as the private constructor of a C# view model does.
/// </remarks>
let create (bindableFactory: IBindableFactory) : ICounterViewModel =
    // There is one transaction for the full graph, as in the C# Counter, for the same cause.
    runT (fun () ->
        let incrementStreamSink = sinkS<unit>()
        let decrementStreamSink = sinkS<unit>()
        let resetStreamSink = sinkS<unit>()

        // Each button gives a function of the current count and not a number. Thus, Reset uses the
        // same stream as the other two buttons.
        let editsStream =
            orElseAllS
                [ incrementStreamSink |> mapToS (fun n -> n + 1)
                  decrementStreamSink |> mapToS (fun n -> n - 1)
                  resetStreamSink |> mapToS (fun _ -> 0) ]

        let countCell = editsStream |> accumS 0 (fun edit n -> edit n)

        // The view model must dispose each bindable. The group holds them, and Add gives back the
        // bindable that it takes.
        let disposables = new DisposableGroup()

        let countBindable = disposables.Add(bindableFactory.CreateOneWay countCell)

        let countText =
            disposables.Add(
                bindableFactory.CreateOneWay(countCell |> mapC (fun n -> n.ToString(CultureInfo.CurrentCulture)))
            )

        let incrementAction =
            disposables.Add(bindableFactory.CreateBindableAction incrementStreamSink)

        let decrementAction =
            disposables.Add(bindableFactory.CreateBindableAction decrementStreamSink)

        // The enabled state is one more cell. The command follows the cell, and the cell follows the
        // count.
        let resetAction =
            disposables.Add(
                bindableFactory.CreateBindableAction(
                    resetStreamSink,
                    isEnabledCell = (countCell |> mapC (fun n -> n <> 0))
                )
            )

        { new ICounterViewModel with
            member _.Count = countBindable
            member _.CountText = countText
            member _.Increment = incrementAction
            member _.Decrement = decrementAction
            member _.Reset = resetAction

            member _.Dispose() = disposables.Dispose() })
