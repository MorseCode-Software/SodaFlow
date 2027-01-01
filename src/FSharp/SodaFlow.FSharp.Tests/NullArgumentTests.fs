// A null stream, cell, behavior, comparer, or listener makes a function of the package throw at the call.
// F# code can hold such a null, because these types are .NET types: an uninitialized field, or a value
// from C#. CONTRIBUTING.md gives the rule. A function that keeps the argument throws
// ArgumentNullException. A function that uses it in the call can throw NullReferenceException.
module SodaFlow.FSharp.Tests.NullArgumentTests

open System
open System.Collections.Generic
open System.Reflection
open Microsoft.FSharp.Reflection
open SodaFlow
open SodaFlow.FSharp
open SodaFlow.Tests
open TUnit.Core

// Gives values of the types of the parameters, at one type argument.
type Values =
    static member Stream<'a>() : Stream<'a> = Stream.never ()
    static member Cell<'a>() : Cell<'a> = Cell.constant Unchecked.defaultof<'a>

    static member Behavior<'a>() : Behavior<'a> =
        Behavior.constant Unchecked.defaultof<'a>

    static member StreamSink<'a>() : StreamSink<'a> = StreamSink.create ()

    // The check covers the obsolete sink until its removal.
    #nowarn "44"
    static member CellStreamSink<'a>() : CellStreamSink<'a> = CellStreamSink.create ()
    #warnon "44"

    static member CellSink<'a>() : CellSink<'a> = CellSink.create Unchecked.defaultof<'a>

    static member BehaviorSink<'a>() : BehaviorSink<'a> =
        BehaviorSink.create Unchecked.defaultof<'a>

    static member LazySample<'a>() : LazySample<'a> =
        LazySample.defer (fun () -> Unchecked.defaultof<'a>)

    static member IEqualityComparer<'a>() : IEqualityComparer<'a> = EqualityComparer<'a>.Default
    static member FSharpList<'a>() : 'a list = []

    // An optional argument that the caller leaves out.
    static member FSharpOption<'a>() : 'a option = None

    // A clock that does not move.
    static member ITimerSystem<'a when 'a: comparison>() : Time.ITimerSystem<'a> =
        { new Time.ITimerSystem<'a> with
            member _.Time = Behavior.constant Unchecked.defaultof<'a>
            member _.At _ = Stream.never ()
          interface IDisposable with
              member _.Dispose() = () }

let private nameOf (t: Type) = t.Name.Split('`')[0]

let rec private valueOf (t: Type) : obj =
    if t = typeof<IListener> then
        box Listener.empty
    elif t = typeof<unit> then
        null
    elif t = typeof<obj> then
        obj ()
    elif t.IsValueType then
        Activator.CreateInstance t
    elif FSharpType.IsFunction t then
        let _, range = FSharpType.GetFunctionElements t
        FSharpValue.MakeFunction(t, (fun _ -> valueOf range))
    elif t.IsGenericType then
        let argument = t.GetGenericArguments()[0]
        let factory = typeof<Values>.GetMethod(nameOf t)

        if isNull factory then
            box (Array.CreateInstance(argument, 0))
        else
            factory.MakeGenericMethod(argument).Invoke(null, [||])
    else
        failwith $"The test has no value of the type {t}."

// Each type parameter gets obj, or its constraint with obj for each type parameter in it.
let rec private withObj (t: Type) : Type =
    if t.IsGenericParameter then
        match t.GetGenericParameterConstraints() with
        | [| constraintType |] when constraintType <> typeof<ValueType> -> withObj constraintType
        | _ -> typeof<obj>
    elif t.IsGenericType then
        t.GetGenericTypeDefinition().MakeGenericType(t.GetGenericArguments() |> Array.map withObj)
    else
        t

let private closed (method: MethodInfo) =
    if method.IsGenericMethodDefinition then
        method.MakeGenericMethod(method.GetGenericArguments() |> Array.map withObj)
    else
        method

// The types that this rule is about. A function, a list, and unit are F# types, and F# code does not
// give a null for a function or a list.
let private isChecked (t: Type) =
    not t.IsGenericParameter
    && not t.IsValueType
    && (t.Assembly = typeof<IListener>.Assembly
        || nameOf t = "IEqualityComparer"
        || nameOf t = "IEnumerable")

// Each function of the modules. The shorthand functions call these. Cell.asBehavior is only an upcast,
// thus a null gives a null.
let private functions =
    typeof<Time.ITimerHandle>.Assembly.GetExportedTypes()
    |> Seq.filter (fun t -> t.IsAbstract && t.IsSealed && t.Name <> "Shorthand")
    |> Seq.collect (fun t -> t.GetMethods(BindingFlags.Public ||| BindingFlags.Static ||| BindingFlags.DeclaredOnly))
    |> Seq.filter (fun m -> m.Name <> "asBehavior")
    |> Seq.toList

// The platform gives the name "source" to a null sequence.
let private call (method: MethodInfo) (nullIndex: int) =
    let target = closed method
    let nullName = target.GetParameters().[nullIndex].Name

    let arguments =
        target.GetParameters()
        |> Array.mapi (fun i p -> if i = nullIndex then null else valueOf p.ParameterType)

    try
        target.Invoke(null, arguments) |> ignore
        Some "no exception"
    with :? TargetInvocationException as e ->
        match e.InnerException with
        | :? ArgumentNullException as e when e.ParamName = nullName || e.ParamName = "source" -> None
        | :? NullReferenceException -> None
        | e -> Some(string e)

type ``Null Argument Tests``() =
    [<Test>]
    member _.``Each Function Throws At The Call For A Null Argument``() =
        task {
            let results =
                [ for method in functions do
                      for i, p in Seq.indexed (method.GetParameters()) do
                          if isChecked p.ParameterType then
                              method.DeclaringType.Name + "." + method.Name + " " + p.Name, call method i ]

            let failures =
                results
                |> List.choose (fun (name, failure) -> failure |> Option.map (fun f -> name + ": " + f))

            do! Expect.LessThan(results.Length, 100)
            do! Expect.Equal("", String.concat "\n" failures)
        }

    [<Test>]
    member _.``A Function That Keeps The Argument Names It``() =
        task {
            let nullCell: Cell<int> = Unchecked.defaultof<_>
            let nullGate: Cell<bool> = Unchecked.defaultof<_>
            let nullComparer: IEqualityComparer<int> = Unchecked.defaultof<_>
            let stream = neverS<int>()
            let cell = constantC 1

            let nameOfNull (f: unit -> obj) =
                try
                    f () |> ignore
                    "no exception"
                with :? ArgumentNullException as e ->
                    string e.ParamName

            let add a b = a + b
            do! Expect.Equal("cell", nameOfNull (fun () -> stream |> snapshotC nullCell add |> box))
            do! Expect.Equal("cell", nameOfNull (fun () -> stream |> gateC nullGate |> box))
            do! Expect.Equal("cell2", nameOfNull (fun () -> lift2C add (cell, nullCell) |> box))

            do!
                Expect.Equal(
                    "equalityComparer",
                    nameOfNull (fun () -> stream |> calmWithEqualityComparerS nullComparer |> box)
                )
        }

    [<Test>]
    member _.``A Null Listener In A List Throws At The Call``() =
        task {
            let nullListener: IListener = Unchecked.defaultof<_>
            do! Expect.Throws<ArgumentException>(fun () -> Listener.fromList [ Listener.empty; nullListener ] |> ignore)
            do! Expect.Throws<ArgumentException>(fun () -> Listener.append nullListener Listener.empty |> ignore)
        }
