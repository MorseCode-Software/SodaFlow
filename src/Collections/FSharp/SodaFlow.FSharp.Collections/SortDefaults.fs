/// <summary>
///     The comparer of a sort whose caller gives none.
/// </summary>
module internal SodaFlow.FSharp.SortDefaults

open System
open System.Collections.Generic
open SodaFlow.Collections

/// <summary>
///     True for a tuple and for a struct tuple. One of eight elements or more keeps the elements after
///     the seventh in a tuple of its own, which can have one element.
/// </summary>
let private isTuple (sortType: Type) =
    sortType.IsGenericType
    && (sortType.FullName.StartsWith("System.ValueTuple`", StringComparison.Ordinal)
        || sortType.FullName.StartsWith("System.Tuple`", StringComparison.Ordinal))

/// <summary>
///     True when the default comparer of a type has the order of <c>compare</c>. It does not have that
///     order for a string, which it compares by the culture of the thread, and for a tuple with a
///     string in it. It throws for a type that is not <c>IComparable</c>, such as an array. The values
///     of an interface can be of each of these types.
/// </summary>
let rec private hasTheOrderOfCompare (sortType: Type) =
    if isTuple sortType then
        sortType.GetGenericArguments() |> Array.forall hasTheOrderOfCompare
    else
        sortType <> typeof<string>
        && not sortType.IsInterface
        && typeof<IComparable>.IsAssignableFrom sortType

/// <summary>
///     The comparer of an order whose caller gives none. It compares two values as <c>compare</c>
///     does. One type has one instance, because two orders are equal only when they hold the same
///     comparer instance.
/// </summary>
// FastGenericComparer has that order for each type, but it puts each value of most value types, such as a DateTime, a
// Guid, or an enum, into an object at each compare. Thus, it is only for the types that need it. A tuple with a string in
// it needs it, and is the usual sort value with two levels. Thus, a tuple compares each element with the comparer of its
// own type, and makes no object.
type DefaultOrder<'T when 'T: comparison> private () =
    static member val Comparer: IComparer<'T> =
        let sortType = typeof<'T>

        if sortType = typeof<string> || hasTheOrderOfCompare sortType then
            DefaultOrderComparer<'T>.Instance
        elif isTuple sortType then
            let elements = sortType.GetGenericArguments()

            let definition =
                match elements.Length, sortType.IsValueType with
                | 1, true -> typedefof<StructTuple1Comparer<_>>
                | 2, true -> typedefof<StructTuple2Comparer<_, _>>
                | 3, true -> typedefof<StructTuple3Comparer<_, _, _>>
                | 4, true -> typedefof<StructTuple4Comparer<_, _, _, _>>
                | 5, true -> typedefof<StructTuple5Comparer<_, _, _, _, _>>
                | 6, true -> typedefof<StructTuple6Comparer<_, _, _, _, _, _>>
                | 7, true -> typedefof<StructTuple7Comparer<_, _, _, _, _, _, _>>
                | _, true -> typedefof<StructTuple8Comparer<_, _, _, _, _, _, _, ValueTuple<_>>>
                | 1, false -> typedefof<Tuple1Comparer<_>>
                | 2, false -> typedefof<Tuple2Comparer<_, _>>
                | 3, false -> typedefof<Tuple3Comparer<_, _, _>>
                | 4, false -> typedefof<Tuple4Comparer<_, _, _, _>>
                | 5, false -> typedefof<Tuple5Comparer<_, _, _, _, _>>
                | 6, false -> typedefof<Tuple6Comparer<_, _, _, _, _, _>>
                | 7, false -> typedefof<Tuple7Comparer<_, _, _, _, _, _, _>>
                | _, false -> typedefof<Tuple8Comparer<_, _, _, _, _, _, _, _>>

            // Native AOT can refuse a generic type that its compiler did not see. FastGenericComparer has the same order.
            try
                Activator.CreateInstance(definition.MakeGenericType elements) :?> IComparer<'T>
            with _ ->
                LanguagePrimitives.FastGenericComparer<'T>
        else
            LanguagePrimitives.FastGenericComparer<'T>

and [<Sealed>] StructTuple1Comparer<'T1 when 'T1: comparison>() =
    let first = DefaultOrder<'T1>.Comparer

    interface IComparer<ValueTuple<'T1>> with
        member _.Compare(x, y) = first.Compare(x.Item1, y.Item1)

and [<Sealed>] StructTuple2Comparer<'T1, 'T2 when 'T1: comparison and 'T2: comparison>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer

    interface IComparer<struct ('T1 * 'T2)> with
        member _.Compare(struct (x1, x2), struct (y1, y2)) =
            let mutable order = first.Compare(x1, y1)

            if order = 0 then
                order <- second.Compare(x2, y2)

            order

and [<Sealed>] StructTuple3Comparer<'T1, 'T2, 'T3 when 'T1: comparison and 'T2: comparison and 'T3: comparison>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer
    let third = DefaultOrder<'T3>.Comparer

    interface IComparer<struct ('T1 * 'T2 * 'T3)> with
        member _.Compare(struct (x1, x2, x3), struct (y1, y2, y3)) =
            let mutable order = first.Compare(x1, y1)

            if order = 0 then
                order <- second.Compare(x2, y2)

            if order = 0 then
                order <- third.Compare(x3, y3)

            order

and [<Sealed>] StructTuple4Comparer<'T1, 'T2, 'T3, 'T4
    when 'T1: comparison and 'T2: comparison and 'T3: comparison and 'T4: comparison>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer
    let third = DefaultOrder<'T3>.Comparer
    let fourth = DefaultOrder<'T4>.Comparer

    interface IComparer<struct ('T1 * 'T2 * 'T3 * 'T4)> with
        member _.Compare(struct (x1, x2, x3, x4), struct (y1, y2, y3, y4)) =
            let mutable order = first.Compare(x1, y1)

            if order = 0 then
                order <- second.Compare(x2, y2)

            if order = 0 then
                order <- third.Compare(x3, y3)

            if order = 0 then
                order <- fourth.Compare(x4, y4)

            order

and [<Sealed>] StructTuple5Comparer<'T1, 'T2, 'T3, 'T4, 'T5
    when 'T1: comparison and 'T2: comparison and 'T3: comparison and 'T4: comparison and 'T5: comparison>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer
    let third = DefaultOrder<'T3>.Comparer
    let fourth = DefaultOrder<'T4>.Comparer
    let fifth = DefaultOrder<'T5>.Comparer

    interface IComparer<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5)> with
        member _.Compare(struct (x1, x2, x3, x4, x5), struct (y1, y2, y3, y4, y5)) =
            let mutable order = first.Compare(x1, y1)

            if order = 0 then
                order <- second.Compare(x2, y2)

            if order = 0 then
                order <- third.Compare(x3, y3)

            if order = 0 then
                order <- fourth.Compare(x4, y4)

            if order = 0 then
                order <- fifth.Compare(x5, y5)

            order

and [<Sealed>] StructTuple6Comparer<'T1, 'T2, 'T3, 'T4, 'T5, 'T6
    when 'T1: comparison
    and 'T2: comparison
    and 'T3: comparison
    and 'T4: comparison
    and 'T5: comparison
    and 'T6: comparison>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer
    let third = DefaultOrder<'T3>.Comparer
    let fourth = DefaultOrder<'T4>.Comparer
    let fifth = DefaultOrder<'T5>.Comparer
    let sixth = DefaultOrder<'T6>.Comparer

    interface IComparer<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6)> with
        member _.Compare(struct (x1, x2, x3, x4, x5, x6), struct (y1, y2, y3, y4, y5, y6)) =
            let mutable order = first.Compare(x1, y1)

            if order = 0 then
                order <- second.Compare(x2, y2)

            if order = 0 then
                order <- third.Compare(x3, y3)

            if order = 0 then
                order <- fourth.Compare(x4, y4)

            if order = 0 then
                order <- fifth.Compare(x5, y5)

            if order = 0 then
                order <- sixth.Compare(x6, y6)

            order

and [<Sealed>] StructTuple7Comparer<'T1, 'T2, 'T3, 'T4, 'T5, 'T6, 'T7
    when 'T1: comparison
    and 'T2: comparison
    and 'T3: comparison
    and 'T4: comparison
    and 'T5: comparison
    and 'T6: comparison
    and 'T7: comparison>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer
    let third = DefaultOrder<'T3>.Comparer
    let fourth = DefaultOrder<'T4>.Comparer
    let fifth = DefaultOrder<'T5>.Comparer
    let sixth = DefaultOrder<'T6>.Comparer
    let seventh = DefaultOrder<'T7>.Comparer

    interface IComparer<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6 * 'T7)> with
        member _.Compare(struct (x1, x2, x3, x4, x5, x6, x7), struct (y1, y2, y3, y4, y5, y6, y7)) =
            let mutable order = first.Compare(x1, y1)

            if order = 0 then
                order <- second.Compare(x2, y2)

            if order = 0 then
                order <- third.Compare(x3, y3)

            if order = 0 then
                order <- fourth.Compare(x4, y4)

            if order = 0 then
                order <- fifth.Compare(x5, y5)

            if order = 0 then
                order <- sixth.Compare(x6, y6)

            if order = 0 then
                order <- seventh.Compare(x7, y7)

            order

and [<Sealed>] StructTuple8Comparer<'T1, 'T2, 'T3, 'T4, 'T5, 'T6, 'T7, 'TRest
    when 'T1: comparison
    and 'T2: comparison
    and 'T3: comparison
    and 'T4: comparison
    and 'T5: comparison
    and 'T6: comparison
    and 'T7: comparison
    and 'TRest: comparison
    and 'TRest: struct
    and 'TRest: (new: unit -> 'TRest)
    and 'TRest :> ValueType>() =
    let first = DefaultOrder<'T1>.Comparer
    let second = DefaultOrder<'T2>.Comparer
    let third = DefaultOrder<'T3>.Comparer
    let fourth = DefaultOrder<'T4>.Comparer
    let fifth = DefaultOrder<'T5>.Comparer
    let sixth = DefaultOrder<'T6>.Comparer
    let seventh = DefaultOrder<'T7>.Comparer
    let rest = DefaultOrder<'TRest>.Comparer

    interface IComparer<ValueTuple<'T1, 'T2, 'T3, 'T4, 'T5, 'T6, 'T7, 'TRest>> with
        member _.Compare(x, y) =
            let mutable order = first.Compare(x.Item1, y.Item1)

            if order = 0 then
                order <- second.Compare(x.Item2, y.Item2)

            if order = 0 then
                order <- third.Compare(x.Item3, y.Item3)

            if order = 0 then
                order <- fourth.Compare(x.Item4, y.Item4)

            if order = 0 then
                order <- fifth.Compare(x.Item5, y.Item5)

            if order = 0 then
                order <- sixth.Compare(x.Item6, y.Item6)

            if order = 0 then
                order <- seventh.Compare(x.Item7, y.Item7)

            if order = 0 then
                order <- rest.Compare(x.Rest, y.Rest)

            order

and [<Sealed>] Tuple1Comparer<'T1 when 'T1: comparison>() =
    let first = DefaultOrder<'T1>.Comparer

    interface IComparer<Tuple<'T1>> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then 0
            elif isNull (box x) then -1
            elif isNull (box y) then 1
            else first.Compare(x.Item1, y.Item1)

and [<Sealed>] Tuple2Comparer<'T1, 'T2 when 'T1: comparison and 'T2: comparison>() =
    let elements = DefaultOrder<struct ('T1 * 'T2)>.Comparer

    interface IComparer<'T1 * 'T2> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let x1, x2 = x
                let y1, y2 = y
                elements.Compare(struct (x1, x2), struct (y1, y2))

and [<Sealed>] Tuple3Comparer<'T1, 'T2, 'T3 when 'T1: comparison and 'T2: comparison and 'T3: comparison>() =
    let elements = DefaultOrder<struct ('T1 * 'T2 * 'T3)>.Comparer

    interface IComparer<'T1 * 'T2 * 'T3> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let x1, x2, x3 = x
                let y1, y2, y3 = y
                elements.Compare(struct (x1, x2, x3), struct (y1, y2, y3))

and [<Sealed>] Tuple4Comparer<'T1, 'T2, 'T3, 'T4
    when 'T1: comparison and 'T2: comparison and 'T3: comparison and 'T4: comparison>() =
    let elements = DefaultOrder<struct ('T1 * 'T2 * 'T3 * 'T4)>.Comparer

    interface IComparer<'T1 * 'T2 * 'T3 * 'T4> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let x1, x2, x3, x4 = x
                let y1, y2, y3, y4 = y
                elements.Compare(struct (x1, x2, x3, x4), struct (y1, y2, y3, y4))

and [<Sealed>] Tuple5Comparer<'T1, 'T2, 'T3, 'T4, 'T5
    when 'T1: comparison and 'T2: comparison and 'T3: comparison and 'T4: comparison and 'T5: comparison>() =
    let elements = DefaultOrder<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5)>.Comparer

    interface IComparer<'T1 * 'T2 * 'T3 * 'T4 * 'T5> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let x1, x2, x3, x4, x5 = x
                let y1, y2, y3, y4, y5 = y
                elements.Compare(struct (x1, x2, x3, x4, x5), struct (y1, y2, y3, y4, y5))

and [<Sealed>] Tuple6Comparer<'T1, 'T2, 'T3, 'T4, 'T5, 'T6
    when 'T1: comparison
    and 'T2: comparison
    and 'T3: comparison
    and 'T4: comparison
    and 'T5: comparison
    and 'T6: comparison>() =
    let elements = DefaultOrder<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6)>.Comparer

    interface IComparer<'T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let x1, x2, x3, x4, x5, x6 = x
                let y1, y2, y3, y4, y5, y6 = y
                elements.Compare(struct (x1, x2, x3, x4, x5, x6), struct (y1, y2, y3, y4, y5, y6))

and [<Sealed>] Tuple7Comparer<'T1, 'T2, 'T3, 'T4, 'T5, 'T6, 'T7
    when 'T1: comparison
    and 'T2: comparison
    and 'T3: comparison
    and 'T4: comparison
    and 'T5: comparison
    and 'T6: comparison
    and 'T7: comparison>() =
    let elements =
        DefaultOrder<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6 * 'T7)>.Comparer

    interface IComparer<'T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6 * 'T7> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let x1, x2, x3, x4, x5, x6, x7 = x
                let y1, y2, y3, y4, y5, y6, y7 = y
                elements.Compare(struct (x1, x2, x3, x4, x5, x6, x7), struct (y1, y2, y3, y4, y5, y6, y7))

and [<Sealed>] Tuple8Comparer<'T1, 'T2, 'T3, 'T4, 'T5, 'T6, 'T7, 'TRest
    when 'T1: comparison
    and 'T2: comparison
    and 'T3: comparison
    and 'T4: comparison
    and 'T5: comparison
    and 'T6: comparison
    and 'T7: comparison
    and 'TRest: comparison>() =
    let elements =
        DefaultOrder<struct ('T1 * 'T2 * 'T3 * 'T4 * 'T5 * 'T6 * 'T7)>.Comparer

    let rest = DefaultOrder<'TRest>.Comparer

    interface IComparer<Tuple<'T1, 'T2, 'T3, 'T4, 'T5, 'T6, 'T7, 'TRest>> with
        member _.Compare(x, y) =
            if Object.ReferenceEquals(x, y) then
                0
            elif isNull (box x) then
                -1
            elif isNull (box y) then
                1
            else
                let order =
                    elements.Compare(
                        struct (x.Item1, x.Item2, x.Item3, x.Item4, x.Item5, x.Item6, x.Item7),
                        struct (y.Item1, y.Item2, y.Item3, y.Item4, y.Item5, y.Item6, y.Item7)
                    )

                if order = 0 then rest.Compare(x.Rest, y.Rest) else order
