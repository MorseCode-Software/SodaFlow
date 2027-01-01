6.2.0

Requires SodaFlow.Core 6.2.0 or later, which ships in the same release. Stream.now, Stream.mergeToList, SingleSelection,
and MultipleSelection.Create call members that it adds.

Added: switchWithC, switchWithS, and switchWithB take a selector and a cell, and switchWithCB, switchWithSB, and
switchWithBB take a selector and a behavior. cell |> switchWithC f gives what cell |> mapC f |> switchC gives. In the
modules, they are Cell.switchWithC and Behavior.switchWithC, and the same for S and B. (#524)

Added: accumAllS initialState streams folds the events of any number of streams into one cell. onS f stream makes each
of those streams from a stream of events and its function. accumAllLazyS takes a LazySample as the initial state. In the
module, they are Stream.accumAll, Stream.onState, and Stream.accumAllLazy. (#526)

Added: nowS (Stream.now) and mergeToListS (Stream.mergeToList), the F# forms of Stream.Now and MergeToList of the C#
package. (#539)

Added: orElseStreamsC, mergeStreamsC, and postWithFailureHandlerT are the short names of Cell.orElseStreams,
Cell.mergeStreams, and Transaction.postWithFailureHandler. (#548)

Added: TimerSystem has the members Time and At. Thus, code that holds a SecondsTimerSystem or a SystemClockTimerSystem
needs no upcast to ITimerSystem to use them. (#548)

Added: Time.debounceFor, which takes a TimeSpan for a timer system of DateTime, and Time.debounceForSeconds, which takes
seconds for SecondsTimerSystem. Time.debounce with a function of the deadline stays. (#553)

Added: the cell expression combines cells, as the lift functions do: cell { let! width = widthCell and! height =
heightCell in return width * height }. It has no let! that depends on the value of an earlier let!. That is a switch,
and the compiler refuses it with FS0708. The name cell is new in the module that an open of SodaFlow.FSharp opens.
(#617)

Added: SingleSelection.Create(itemsCell, initialSelection, ?selectionsStream, ?chooseSelection, ?comparer) gives a
list and its selection in the graph. Its SelectedCell is a Cell<'T option> that is always an item of the list, or None.
SelectionFallback<'T> is the record that the callback gets. See the page "Lists and their selection". (#639)

Added: MultipleSelection.Create does the same as MultipleSelection.Create of SodaFlow. (#645)

Added: StreamSink.keepLatest, a function for StreamSink.createWithCoalesce and sinkWithCoalesceS that keeps the last
value where one transaction has more than one send. (#560)

Fixed: snapshot and its forms, snapshotLatest and its forms, gate, gateB, calmWithEqualityComparer, holdLazy,
constantLazy, lift2 to lift8, and the lifts of LazySample throw ArgumentNullException at the call for a null cell,
behavior, lazy sample, or comparer that they keep. Before, the call returned, and a NullReferenceException with no name
came later. A null listener in Listener.fromList, fromSeq, or append throws ArgumentException. Before, the new listener
skipped it. (#547)

Obsolete: the module CellStreamSink, sinkCS, and sinkWithCoalesceCS. Use sinkWithCoalesceS StreamSink.keepLatest for
sinkCS (), and sinkWithCoalesceS f for sinkWithCoalesceCS f. The compiler gives warning FS0044. The next major version
removes them. (#560)

Obsolete: the two constructors of SystemClockTimerSystem that take no clock. They read DateTime.Now, which moves by an
hour at a change of daylight saving time, thus a wait across that change is an hour wrong. Use UtcClockTimerSystem for a
wait or a deadline. For local time, give the clock: (fun () -> DateTime.Now). They do what they did, and the compiler
gives warning FS0044. The next major version removes them. (#586)

6.1.2

Requires SodaFlow.Core 6.1.2 or later, which ships in the same release.

Fixed, a regression in 6.1.1: a Cell.loop, Behavior.loop, or ForwardReference function that samples its loop too early
gives its exception again where it runs in the function of an operator or in a handler of listen. On 6.1.1, send did not
throw, and the operator or the handler got no value after that. The notes of SodaFlow.Core 6.1.2 have the rest.

6.1.1

Requires SodaFlow.Core 6.1.1 or later, which ships in the same release.

Fixed, by SodaFlow.Core 6.1.1: Stream.listenOnceAsync on the stream of ITimerSystem.At, or on a Time.debounce,
completes when a garbage collection runs before the alarm. On 6.1.0, the async never completed.

Corrected: the documentation of CellStreamSink.create and sinkCS said that a second send in one transaction throws an
exception. Such a sink keeps the last value, as it always did. The documentation of the CellStreamSink module also said
that a hold of a plain stream sink is not possible, and it is.

6.1.0

Requires SodaFlow.Core 6.1.0 or later, which ships in the same release. orElseStreams, mergeStreams, and listenOn call
members that it adds, and so do liftAll, mergeAll, and orElseAll for their check of the elements.

New: Cell.orElseStreams selector items and Cell.mergeStreams selector items merge one stream from each item of the
collection that a cell holds. orElseStreams gives the first firing of each transaction, from the earliest item that
fires, as items |> Cell.map (Seq.map selector >> Stream.orElseAll) |> Cell.switchS does. mergeStreams gives each firing
of the transaction in one IReadOnlyCollection. Each keeps the link of each stream that stays when the collection
changes, where the switch links each item again. Each takes, with no map, a cell of any type that implements the
interface, such as an F# list, a Set, a ResizeArray, or an ImmutableArray.

New: Stream.listenOn and Cell.listenOn, with the shorthands listenOnS and listenOnC, run the handler outside the
transaction lock. They take a post function, such as the Post of a dispatcher or of an IBindingScheduler, and call it
inside the transaction with each value; the handler runs wherever that queue runs it. Use them for a handler that has to
wait for another thread, such as one that must run on the UI thread: a listen handler runs inside the transaction, which
holds a lock for the whole process, so that wait deadlocks with any transaction the other thread opens. They call the
post function only when the transaction commits, so a value from a transaction that fails never reaches the queue. A
post function that throws does not undo the transaction, which has committed: the other listeners and the posted actions
still run, and then the exception reaches the code that ended the transaction. The queue gets the values in transaction
order, even from several threads, and a value still queued when the listener is disposed does not reach the handler.

Changed: code that gives a list whose only element is null to Stream.mergeAll or Stream.orElseAll ran on 6.0.0, and
now gets ArgumentException at the call. On 6.0.0, the result was null. Code that gives a list with a null element to
Cell.liftAll or Behavior.liftAll, or a longer such list to Stream.mergeAll or Stream.orElseAll, got
NullReferenceException from inside SodaFlow, and now gets ArgumentException at the call. The aliases, such as liftAllC,
mergeAllS, and orElseAllS, do the same. The exception names the argument and the index of the null. A list that is a
sequence and not a collection is still read once.

Fixed: a Stream.listenOnceAsync that never runs no longer leaves a faulted task that no code observes when the stream
fires in a transaction that fails. Such a task raised TaskScheduler.UnobservedTaskException when the garbage collector
finalized it. An async that runs and awaits that firing still gets the exception of the transaction.

Fixed: a cell that a failed transaction built with holdLazy, accumLazy, collectLazy, constantLazy, or Cell.loop now
starts from the value at the build, as a cell built with hold from sample does, and not from the value at its first read
after the failure. This comes from SodaFlow.Core 6.1.0, whose notes describe it, including the exception of a sample
whose read throws after the failure. The documentation of sampleLazy and the LazySample module no longer says that a
transaction that fails forgets the value of a lazy sample.

6.0.0

Requires SodaFlow.Core 6.x, which ships in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: the modules move from the namespace SodaFlow to SodaFlow.FSharp, the name of this package, so open
SodaFlow.FSharp to call Stream.map, Cell.listen, the aliases such as mapS, and the rest. The types that they work on,
such as Stream<'T>, Cell<'T>, and StreamSink<'T>, stay in SodaFlow, so a file that names one of them opens both. The
Time module is now SodaFlow.FSharp.Time. With this, a C# project that sees this package and SodaFlow, as a C# project
that references an F# library does, no longer finds two types named SodaFlow.Stream, SodaFlow.Cell,
SodaFlow.Transaction, and the rest, or a type with the name of the namespace SodaFlow.Time. An F# assembly built on 5.x
must be built again.

BREAKING: sampleLazy returns a LazySample<'T>, and holdLazy, accumLazy, collectLazy, and constantLazy take one, where
each used a Lazy<'T>, so a lazy expression no longer fits. Only SodaFlow reads a LazySample, which is what lets a
transaction that fails forget its value; the core notes say why. New: the LazySample module, with defer for one from a
function, map, and lift2 to lift8, which take their samples as one tuple, as Cell.lift2 takes its cells, so lift2 f
(sample, sample2), and the lazySample alias for defer in Shorthand. A function given to any of them can run again after
a failed transaction, so it must be pure and must not send.

BREAKING: Stream.listenStrong, Stream.listenOnceStrong, and Cell.listenStrong are removed, with their aliases
listenStrongS, listenOnceStrongS, and listenStrongC. listen and listenOnce answer with an IListener, which is now an
IDisposable, so use can keep it and stop it. The WeakListener and StrongListener modules are removed, with
Listener.fromWeakList, fromStrongList, fromWeakSeq, fromStrongSeq, and the aliases unlistenWeakL and unlistenStrongL:
use the Listener module and unlistenL. A handler runs while the caller holds its listener, and stops when the garbage
collector removes a listener that no caller holds. A strong listener that a caller dropped continued for as long as a
source of its stream lived, and nothing could stop it after that. Each use of a removed name stops compiling, which
marks the places to change. Keep the listener there. A call that changes to listen and discards the result compiles, and
its handler stops at a garbage collection with no message. listenOnceAsync does not change. Listener.fromList takes an
F# list, where it took any IReadOnlyList, so an array or a ResizeArray gives FS0001; pass those to Listener.fromSeq.

BREAKING: getListenerWithWeakReference in the Listener, WeakListener, StrongListener, and MutableListener modules, and
Listener.unlistenWeak, are removed, and IListenerWithWeakReference is internal. The MutableListener module is removed
with the type, which is internal, and the Cleanup module with Cleanup, which is removed; the core notes say why. F#
never had the explicit loop types that the C# package removes in this release, so loops in F# do not change.
IListener has no Unlisten method, because Dispose does the same thing. Listener.unlisten and unlistenL stay, and call
Dispose, so a call of the method changes to Dispose or to Listener.unlisten.

BREAKING: Cell<'T> derives from Behavior<'T>, so the functions of the Behavior module take a cell without asBehavior,
and lift2 to lift8 take cells and behaviors together and give a behavior. asBehavior stays, as an upcast.

BREAKING: ITimerSystem<'T> inherits IDisposable, ITimerSystemImplementation<'T> has a Stop, and Transaction.onStart
and onStartT return the registration of the action as an IDisposable, so a call that ignored the result now needs an
ignore. A timer system's constructor installs a hook that runs at the start of every transaction in the process, and a
real clock starts a thread; before this release nothing could remove either, so each timer system made, for example
one per test, taxed every later transaction for the life of the process. Disposing the timer system removes the hook
and ends the thread, and after that Time does not move and no alarm fires. A custom ITimerSystemImplementation<'T>
needs a Stop, which can be empty for a clock a test moves by hand.

BREAKING: ITimer is ITimerHandle, as in the C# package. A clock that implements ITimerSystemImplementation<'T> renames
the return type of SetTimer, in the same change as its Stop. A clock derived from TimerSystemImplementationBase<'T>
changes only where it names the handle, and a caller that only uses ITimerSystem<'T> never sees the type.

BREAKING: Time updates when the clock moves and holds its value otherwise. The hook that runs at the start of each
transaction sent the clock's reading to Time every time, so a listener on Operational.updates on Time ran once per
transaction in the process, with the value Time already held whenever the clock had not moved, which a clock a test
moves by hand never does between transactions. The hook now sends only a reading that differs from the last one, and an
alarm's event at the time Time holds sends nothing either. That is what a behavior's updates mean everywhere else in the
library. A listener on the updates of Time fires fewer times, which is the breaking part; a sample of Time, which is how
a behavior is meant to be read, sees no change, and neither does At. The C# package makes the same change in its 6.0.0,
and its notes have the figures.

BREAKING: a stopped TimerSystemImplementationBase<'T> throws ObjectDisposedException from SetTimer, and so At on a
disposed timer system throws it from the transaction that gives the alarm a time, whether that is the construction
or a later send. Before, the timer was accepted and never fired, and the caller held a handle for an alarm that
could not come. A cell with no time sets nothing and passes as before. A custom ITimerSystemImplementation<'T>
should do the same after its Stop.

BREAKING: SimpleTimer<'T> is no longer public. It is the handle that TimerSystemImplementationBase<'T> gives from
SetTimer, and every caller already reached it as an ITimerHandle. Its documentation said not to make one, and nothing
outside the package could make one that fires. The C# package's equivalent was always private.

BREAKING: a throw from the body of Transaction.run or Transaction.runVoid fails the transaction that the call opened, so
the sends made before the throw are discarded. Before, they committed: a cell sink sent 5 in the body and then a throw
held 5; now it keeps its value from before the call. Code that relied on that has to send before the code that can
throw, in a transaction of its own.

BREAKING: BehaviorSink.createWithCoalesce and sinkWithCoalesceB take the coalesce as an F# function, 'a -> 'a -> 'a, as
StreamSink.createWithCoalesce, CellStreamSink.createWithCoalesce, CellSink.createWithCoalesce, and their shorthands
already did. Before, they took a System.Func<'a, 'a, 'a>, so the call that the other three teach,
BehaviorSink.createWithCoalesce 0 (fun a b -> a + b), did not compile, and F# gave error FS0002, which does not name the
cause. A caller that passed a Func now passes the function itself: write (fun a b -> a + b) in place of
Func<int, int, int>(fun a b -> a + b), or (fun a b -> f.Invoke(a, b)) where f is a Func that you already hold.

BREAKING: SecondsTimerSystem is sealed, and so is the new UtcClockTimerSystem, as in the C# package. A type that
inherits SecondsTimerSystem no longer compiles. For a clock of your own, derive from TimerSystemImplementationBase and
give it to TimerSystem, as the page on time shows. SystemClockTimerSystem stays open, because UtcClockTimerSystem
derives from it.

Added: a constructor on SecondsTimerSystem, SystemClockTimerSystem, and UtcClockTimerSystem that takes a TimeSpan
resolution, as in the C# package. The clock rounds every reading down to a multiple of it, so a reading inside the step
of the last one leaves Time as it is and the transaction skips the update and its listeners. An alarm fires in the first
transaction whose rounded reading reaches it, up to one resolution late, and At still fires with the alarm's own time.
TimeSpan.Zero, which the constructors without a resolution use, reads the clock as it is; a negative resolution raises
ArgumentOutOfRangeException. The C# notes have the figures.

The timer system's hook also allocates nothing in a transaction with no alarm due while the clock has not moved, where
before it allocated a list and an enumerator on every transaction in the process, and it no longer takes the
implementation's lock when no timer is set. A clock that moved makes the hook send the new time, and that send
allocates. The C# notes have the measurement; the F# hook has the same shape.

The timer system is now the one in SodaFlow.Core, which the C# package uses too: TimerSystem, the scheduling in
TimerSystemImplementationBase, and the three clocks. Before, this package had its own copy of each, and the two copies
drifted; a change to the C# hook earlier in this release reached F# only in a second change, after a test caught it.
Every other public type keeps its signature and its behavior. The one difference is a clock that reads NaN: compare
treats NaN as equal to itself where = does not, so Time no longer updates on every transaction for such a clock. No
clock in the package gives NaN.

Transaction.run no longer allocates a closure and a delegate of its own. With SodaFlow.Core 6.0.0, a run that returns
a value from outside a transaction measures 42 ns and 200 bytes to 35 ns and 112 bytes on .NET 10; the core notes have
the rest.

Operational.defer and Operational.split allocate less with SodaFlow.Core 6.0.0, which keeps the splits of a transaction
in a list where it kept a dictionary. On .NET 10 a defer measures 1,376 bytes to 1,208, and a defer from each of 8 split
elements 8,720 to 7,208; the core notes have the rest.

Added: UtcClockTimerSystem, a timer system over DateTime.UtcNow, and a constructor on SystemClockTimerSystem that takes
the clock as a unit -> DateTime; the existing constructor still reads DateTime.Now. The notes of SodaFlow, the C#
package, say why: local time moves with the machine's clock at a daylight saving change, and a wait across that change
waits for the wrong time, so a wait or a deadline belongs on the UTC one and the local one is for a time a screen shows.
The clock constructor is also the shortest way to put a clock a test moves by hand under a real TimerSystem<DateTime>.

With SodaFlow.Core 6.0.0, a derived stream or cell that nothing observes disconnects from its inputs, so a send no
longer reaches it, and a sample computes its value from its inputs when asked. The function given to map, lift, or a
switch on a cell that nothing observes then runs when the value is read, once for each change of its inputs, and not on
each update. A function that throws for some input then throws from the read or the listen, and not from the send that
changed the input, and that send commits; give such a function a result for every input, such as a Maybe. A send into a
cell with a hundred such maps measures 25.6 µs and 56,288 bytes to 175 ns and 536 bytes on .NET 10; the core notes have
the rest.

SodaFlow.Core 6.0.0 has fixes that reach this package, and its notes have the details of each:

- A cell with a lazy initial value, a looped cell, the state of a lazy fold, and the first value of a bindable no
  longer keep a value from a transaction that failed after its sample phase.

- A transaction that fails no longer leaves state behind that breaks the graph after it. Before, a cell could stop
  updating, a sink could throw on every later send, and a stream could replay old firings to each new listener.
- lift, apply, snapshotLatest, and the merge of two streams of different types no longer use a value that an input
  sent in a transaction that failed. Before, the next update of another input combined it with the uncommitted value,
  and the result was wrong until the first input updated again.
- switchB and switchC no longer keep a switch that a failed transaction made. Before, the output went on following the
  behavior the transaction had switched to, although the outer cell still held the one from before the failure.
- Cell.updates of a switchC, and Operational.updates of a switchB, no longer fire for the initial value of the switch in
  the transaction that builds it. Before, a listener in that transaction got the current value of the selected cell or
  behavior, as no other cell's updates do. Cell.values still gives the initial value.
- listenOnce no longer calls the handler twice when the stream fires on another thread at the moment the listener is
  attached.
- A step of the graph that threw in a failed transaction no longer runs again in a later one. The same fix stops a
  map of a cell from switchC or switchB from running its function a wasted second time when the switch moves to an inner
  cell of higher rank than its output.
- A long chain of operations no longer crashes the process with a stack overflow when a link raises the rank of every
  node in it, as closing a loop over a chain of 10,000 maps did.
- A posted action that throws delivers none of its sends.
- A posted action that throws no longer stops the posted actions behind it. When more than one throws, the exceptions
  come out together in one AggregateException.
- A listener disposed during a transaction no longer gets the firing that the transaction had already queued for it.
- A posted action, or an element of Operational.split, whose transaction fails no longer leaves behind what it deferred.
  The actions it posted do not run, the release of each one does, and the values it sent through defer or split do not
  arrive.
- The onFailure of postWithFailureHandler runs after the transaction lock is free, with no transaction open, so a send
  or a post from it opens a transaction of its own and arrives; before, a send from it went nowhere. Its place among the
  other posted actions of that transaction is not fixed, a transaction on another thread can run before it, and the core
  notes say which order of the exceptions holds.
- An onFailure of postWithFailureHandler that posts again on each failure makes a chain with a limit: at 32 levels on
  one thread, the post throws DeferredChainLimitException at once and runs neither its action nor its onFailure. The
  core notes have the details.
- A chain of deferred work that has no end throws DeferredChainLimitException, where before the call that started it
  never returned. A value that finds its way back to its own source through Operational.defer, Operational.split, or a
  posted action that posts again made a new transaction for every lap, forever. The chain is cut when it is 100,000
  laps deep, and the laps before that have committed. The core notes have the rest.

NuGet resolves the lowest version a range allows, so a fresh install of SodaFlow.FSharp 5.0.1, the release before
this one, goes on resolving SodaFlow.Core 5.0.0. This release also calls a member that SodaFlow.Core 6.0.0 adds, so
it cannot run against 5.0.0, and the floor is what keeps a consumer from pairing them.

Changed: listenOnceAsync is now built on the one-shot listener of the core, so it gets the same fix. It used to carry its own copy of
that logic, with the same gap. The result still arrived only once, but the listener could stay attached until the
stream fired again.

Fixed: listenOnceAsync no longer keeps the stream alive through its cancellation token. It registered with the token
of the async and never removed the registration, which held the listener, and through it the stream. With a token
that outlived the stream, the stream could not be collected even after the async had completed. An async started
without a token of its own gets Async.DefaultCancellationToken, which lives as long as the process, so in that common
case every stream that listenOnceAsync was used on stayed in memory for good. The registration now goes when the async
completes, and a check with that default token found the stream collected on the first collection after the result
arrived. The result is unchanged.

Changed: when its token is canceled before the stream fires, listenOnceAsync now cancels, as its documentation has
always said. Before, it failed with a TaskCanceledException instead, because Async.AwaitTask turns a canceled task
into an exception. Async.StartAsTask gave a faulted task rather than a canceled one, and a try ... with around the
call caught the exception. Now the async ends the way any canceled async does: Async.StartAsTask gives a canceled
task, a try ... with does not see it, and a try ... finally or a use still runs. Code that caught TaskCanceledException
from listenOnceAsync to notice the cancellation no longer gets it, and the cancellation reaches whatever started the
async, as it does for any other async.

Fixed: listenOnceAsync no longer gives a value from a transaction that failed. Its listener completed the result as soon
as the stream fired, inside the transaction. When something later in that transaction threw, the async already had a
value that no stream committed, and the listener was spent, so the next firing did not reach it. The value now arrives
when the transaction commits. When the stream fires in a transaction that then fails, the async raises the exception of
that transaction, the exception itself and not an AggregateException around it. That holds whether the failure comes
after the listener ran, as when a second listener throws or the first value of a cell built in the same transaction
throws, or before it ran, as when an operator below the stream or an earlier listener throws. A transaction that fails
before the stream fires gives the stream no firing, as before: the async waits, and the next firing gives its value. A
throw from the body of the transaction and a throw from an operator above the stream are of that kind.

Fixed: a listenOnceAsync that never runs no longer leaves its listener on the stream. The listener attaches when you
call listenOnceAsync, and only the running async removed it. An async can be stopped before it runs: started with a
token that was already canceled, or reached by a let! after a cancellation, which the let! checks before it starts the
next async. In those cases the listener stayed on the stream until the stream fired, which for a stream that seldom
fires was a leak with no end. Now the listener is weak, and held only by the async, until the async runs; when it
runs, the stream holds it until the first firing or a cancellation, as before. A firing between the call and the start
of the async still reaches the result, as long as you hold the async.

Changed: choose builds one node instead of a map followed by a filter. It fires the same values in the same transactions
and costs about half as much to build.

Changed: filterSome and choose allocate 96 bytes less per firing. They gave SodaFlow.Core a match delegate, and each
firing built a closure and a delegate to send the value, even for a firing of None. They now go through one node of
SodaFlow.Core that reads the option with no callback, so a filterSome or a choose allocates per send what a filter or a
map of the same shape allocates; the C# notes have the measurement, which is the same node.

Fixed: TimerSystem could send its Time behavior backward. Timers fire on more than one thread, the implementation's
own and any thread whose transaction start runs the timers that are due, and each one queues its event after it lets
go of the implementation's lock. The events then reached a first-in, first-out queue out of order, so alarms at 10 and
11 could arrive as 11 then 10, with Time sent 11 then 10. And a transaction that started between a timer's removal and
its event sent the current time first, so the event, for an earlier time, then sent Time back. Events are now taken in
order of time, and an event that arrives after a later Time was sent still fires its alarm, with its own time and in
its own transaction, but leaves Time where it is. This holds for any implementation, including one you write.

Not changed: Time still follows the clock. If the clock itself goes back, as DateTime.Now does when daylight saving
time ends, Time goes back with it, as before.

Fixed: a transaction that fails no longer moves an alarm. When the cell given to the At member of a timer system
changes, At cancels the timer of the old deadline and sets one for the new deadline, and it did both while the
transaction was still open. If something later in that transaction threw, the cell kept its old deadline, but the timers
had already changed: the alarm fired at a deadline the cell never held, and never at the one it did. debounce is built
on At, so a failed transaction could make it fire early, late, or not at all. The old timer is now canceled only when
the transaction commits, and a transaction that fails takes back the timer it set, even one that had already fired on
the timer thread. A disposed timer system still refuses a new deadline by failing the transaction that sends it, as
before. The fix is in SodaFlow.Core, so it reaches an implementation you write as well.

Fixed: a deadline at infinity, at double.MaxValue, or more than about 29,000 years ahead no longer makes every
transaction in the process throw, and a NaN deadline is now refused with ArgumentOutOfRangeException in the
transaction that gives it. Such a deadline, or one at DateTime.MaxValue, also no longer makes the timer thread spin and
flood the handler. A listener of an alarm, or of Time, that throws no longer fails whichever unrelated
transaction delivered the alarm; the exception goes to the handler of the timer system. The fixes are in SodaFlow.Core,
so they reach an implementation you write as well.

Fixed: disposing a timer system inside a transaction, from a listener or a Transaction.run block, no longer deadlocks while
the timer thread fires an alarm. The timer thread now stops when that transaction ends, and no alarm reaches the graph
after Dispose returns. The fix is in SodaFlow.Core.

Fixed: SecondsTimerSystem counted its seconds as DateTime.Now minus the DateTime.Now at construction, so the count
jumped by an hour when daylight saving time began or ended, and moved with any correction of the system clock. It now
counts with a Stopwatch, which only measures time going by.

Changed: the timer thread reads the next timer due with the set's own Min rather than LINQ's First, which allocated an
enumerator every time the thread woke to see what was due. Which timer it finds, and when it fires, are unchanged.

Changed: Stream.calm and Cell.calm, with calmS and calmC, no longer box a struct record or a struct union at each
comparison. They passed F#'s generic = as a value from a function that was not inline, and for such a type FSharp.Core
boxes both values of each comparison. They are now inline over calmWithCompare, so each caller compares with the = of
its own type. The equality is the same, so NaN still never equals NaN and a NaN always gets through. On .NET 10, a send
through calm of a struct record of two ints measures 416 to 368 bytes on a stream and 872 to 824 on a cell, the same as
calmWithEqualityComparer with EqualityComparer.Default.

Changed: a function of this package carries [<MethodImpl(MethodImplOptions.NoInlining)>] only when it reaches an
internal member of SodaFlow.Core, or another member that your code cannot see. The F# compiler can inline a short
function into the code that calls it, and code in your assembly cannot reach such a member. Cell.asBehavior and
ForwardReference.create reach only public members and no longer carry the attribute, so the F# compiler and the JIT can
inline them. Stream.listenOnceAsync reaches an internal member and now carries it, where before it did not. The F#
compiler does inline a small function that reaches a member its caller cannot see, and the caller then throws
MethodAccessException; listenOnceAsync worked without the attribute only because it is too large to inline. The
attribute is what prevents that. The behavior of each function does not change.

Added: a net8.0 build, beside the net472, net6.0, and netstandard2.0 builds. It compiles the same source. A project on
.NET 8 or later now takes it in place of the net6.0 build, and a project on .NET 6 or .NET 7 still takes the net6.0
build. Unlike the net8.0 builds of the C# packages, it is not marked as compatible with trimming and native AOT. The
analyzers that check that mark do not run on F#, and a native AOT publish that roots the F# packages reports warnings
inside FSharp.Core.

Added: each assembly in the package carries its PDB, with Source Link to the commit on GitHub. A debugger can step into
the source with no symbol server, and a stack trace on .NET shows line numbers. The package has a readme, and its
metadata gives the URL of the repository.

Changed: the package requires FSharp.Core 8.0.100 or later, where it required 11.0.100. An F# project references the
FSharp.Core of its own SDK, so on an SDK before .NET 11 the older requirement was a downgrade: NuGet reported NU1605 as
a warning, the app built, and the first function that needs FSharp.Core threw FileNotFoundException at run time. A
project that added a PackageReference Update for FSharp.Core 11.0.100 to get around that can remove it.

Fixed: each dependency on a package of this repository now ends its range before the prereleases of the next major, as
in [6.0.0, 7.0.0-0.0), where it ended at the next major, as in [6.0.0, 7.0.0). NuGet sorts a prerelease such as 7.0.0-rc.1
before 7.0.0, so the old range let a restore take a prerelease of the next major with no warning. Such a restore now
gives NU1608, as a restore of the next major itself does. The bound is a SemVer 2.0.0 version, thus the package needs
NuGet 4.3.0 or later.

5.0.1

lift7, lift8, and snapshot5 to snapshot8, with their B forms, now call the Core form for their count, as lift6 and
snapshot4 do. Before, each one put together narrower lifts or snapshots through a struct tuple, which made more streams
and a tuple each time one of them fired. The values that they give do not change.

No public signature changes, and no dependency version changes.

5.0.0

Adds Time.debounce, and debounceS in the shorthand module, which fires the last value of a stream after a time with no
other value. Each firing moves the alarm out, thus a sequence of firings with no space between them gives one value. A
search box is the usual position for it: the text of each keystroke goes in, and one search comes out.

let searches = query |> updatesC |> Time.debounce timers (fun now -> now + 0.3)

It is in the Time module and not in the Stream module, because it reads an ITimerSystem, and F# compiles Stream.fs
before Time.fs. The second argument reads the time of a firing and gives the time to fire at. It must give a time after
the time that it reads.

The result is in a transaction of the alarm and never in the transaction of a firing. It cancels no work that started:
give a strategy to mapAsync that cancels the operation it replaces for that, and debounce the input also.

Adds postWithFailureHandler, a second form of post, which takes the action to run where the posted action does not run
or does not complete. A transaction that fails while it propagates discards each action that post holds. Code that gives
a value to something which waits, and gives that value from a posted action, had no way to release it, thus the waiting
code waited forever.

The release runs one time, and only where the posted action does not complete. Two conditions give that: the transaction
fails before it runs the action, and the action itself throws. The argument is the exception of the transaction in the
first condition, and the exception of the action in the second. An action that completes runs no release.

A throw from a release does not stop the release of another posted action, and it does not replace the exception that
caused it. The caller gets an AggregateException with that exception first and the throw from the release after it, thus
no code loses a failure.

The release belongs to one posted action, at the call that posts it, and not to a transaction. Thus, no code can ask for
a release with nothing to release, and none must find the transaction that is open to ask.

SodaFlow.Core.Async is the first caller. Its Execute gives a Task to code that waits, and it gives the value of that
Task from a posted action.

F# has no optional parameter on a let-bound function, thus the two forms are two names here, as mapAsync and
mapAsyncWithInputConverter are.

Adds snapshotLatest, snapshotLatestB, snapshotLatestAndTake, and snapshotLatestAndTakeB. The shorthand is
snapshotLatestC, snapshotLatestB, snapshotLatestAndTakeC, and snapshotLatestAndTakeB. snapshot gives the value from
before the transaction. Thus, a stream that fires in the transaction that updates the cell sees the previous value. A
loop must read its own last state, thus that is correct there. It is wrong where a change of one cell must read the
value that another cell has after the same change.

snapshotLatest gives the new value where the transaction updates the cell, and the current value where it does not. Only
the stream causes a firing, as with snapshot. Thus, c1 |> Cell.values |> Stream.snapshotLatest c2 f fires when c1
changes, and not when only c2 changes.

It cannot close a loop. Do not give it a cell that the result updates in the same transaction.

snapshotLatest2 to snapshotLatest8 and snapshotLatest2B to snapshotLatest8B take two to eight cells or behaviors, with
the shorthand snapshotLatest2C to snapshotLatest8C and snapshotLatest2B to snapshotLatest8B. Each one gives the new
value of each cell that the transaction updates, and the current value of each cell that it does not update. For more
cells, give it a cell from lift2 or from one of the other lift functions. In a transaction, a lifted cell has the new
value.

Adds mergeOptions2 to mergeOptions8, with the shorthand mergeOptions2S to mergeOptions8S. Each one merges two to eight
streams of different types. The result is a stream of struct tuples with one option for each stream, in the sequence of
the arguments. It fires in each transaction in which one or more of the streams fire. Each element is Some with the
value of its stream if that stream fired, and None if it did not. Thus, one or more elements are Some. merge must have
streams of one type, and it must put simultaneous values into one value of that type. mergeOptions keeps each value, and
no stream has priority.

The result is a struct tuple, as the state and the output of collect are. A merged stream can fire in a large number of
transactions, and a struct tuple does not allocate a tuple for each firing.

Fixed: the At member of the timer system no longer holds an alarm alive through the cell it reads. It listened to that
cell with a strong listener, which the keep-alive set of the cell's graph roots, and that listener holds the alarm sink.
So every call to At on a long-lived cell left an alarm and a listener that nothing could collect, however long ago the
caller let go of the stream. The listener is weak now and the alarm holds it, which is the arrangement every other
derived stream in this library uses, and it gives the same lifetime from the other side: the alarm keeps its listener
while a caller keeps the alarm, and both go when the caller does.

BREAKING: Stream.attachListener and its alias attachListenerS are gone. They tied a listener's lifetime to a chosen
stream, which is how a combinator keeps its own wiring alive, and every combinator in this library does that through an
internal method rather than through these. Nothing outside the library called them, and nothing outside could: building
a primitive that way also needs the weak listen overload taking a node, which is internal, and a handler that sends,
which throws. They named a part of how the graph is assembled that the rest of this API keeps behind the primitives it
gives you.

If a call to either exists, the listener it attached was already tied to the stream by the function that made it. Keep
the listener for as long as the subscription should live, or use listenStrong, which roots it for you.

BREAKING: Stream.listenOnce answers with a weak listener, where it answered with a strong one, and
Stream.listenOnceStrong is new and answers with what listenOnce used to. The aliases follow: listenOnceS is the weak one
and listenOnceStrongS is new. The one-shot listeners now divide the way listen and listenStrong have divided since
4.0.0.

This one breaks quietly. A binding annotated as a strong listener stops compiling and is easy to find. A call that
ignores the listener - which a one-shot subscription invites - keeps compiling and becomes a subscription that fires
only where no collection happens first. Rename every existing listenOnce call to listenOnceStrong, then decide which of
them want to be weak.

Where a call keeps the weak listener, keep it until the firing arrives: nothing else holds the handler, because the node
reaches it through a weak reference.

Stream.listenOnceAsync is unchanged and stays strong. It answers with an async rather than a listener, so there is no
handle a caller could hold.

BREAKING: requires SodaFlow.Core 5.x, where it required 2.0.0 or newer. That package changed the return type of an
internal method this one is built against, so the two move together. Nothing it changed is in its public surface.

4.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 4.0.0.

Every package here ships this release together, so the dependency versions move with it.

4.0.0

No API change of its own. This release moves to SodaFlow.Core 4.x, and is a major because taking it obliges a consumer
to take that.

It could not have stayed on 3.x. Transaction.isActive in 3.1.0 called TransactionInternal.IsActiveImpl, which
SodaFlow.Core 4.0.0 removes; it calls HasCurrentTransaction now, which is what the C# side already called and what
IsActiveImpl forwarded to. Same answer, one less hop, and nothing about isActive's own signature or behavior changes.

BREAKING: requires FSharp.Core 11.0.100, where it required 4.5.2. A consumer still on FSharp.Core 4.x cannot take this
release. Nothing in this package's own code turns on anything that changed between those versions - it compiles against
11.0.100 unaltered - but the floor is written into the package, so the requirement is real whether or not the code
exercises it. It moves because the shipping projects and the test projects now compile against one version of
FSharp.Core instead of disagreeing about it.

3.1.0

New: ForwardReference.create and ForwardReference.createWithNoCaptures build a value which can refer to itself while it
is being constructed, with forwardReference and forwardReferenceWithNoCaptures as the shorthand aliases. This is the F#
counterpart of the type SodaFlow 3.0.0 added, which shipped without one.

    let node = forwardReferenceWithNoCaptures (fun reference -> Node (Child reference))

It is the single-valued case of a cell loop. A loop lets a cell be referred to before it exists and is closed with the
cell the reference turned out to mean; this produces one value rather than a series of them, and closes the loop with a
constant cell, so the reference resolves to that value and never changes.

The naming follows the loops already here rather than the C# type: create and createWithNoCaptures, as Cell.loop pairs
with Cell.loopWithNoCaptures, taking and returning struct tuples the same way.

Where C# has to be told the value type, because a lambda gives inference nothing to work from and only some of a
method's type arguments cannot be given, F# infers both the value and the capture types from the function. Neither is
ever written.

Reading the reference before the constructing function returns throws, as it does for any looped cell.

3.0.0

BREAKING: Stream.filterOption is renamed to Stream.filterSome, and the filterOptionS shorthand to filterSomeS. Nothing
about the behavior changed.

The old name described the type it consumed; the new one describes the case it keeps. Some names that case in F# as much
as it does in C#, so the two APIs now agree, and the C# counterpart is FilterSome rather than FilterMaybe.

New: Stream.choose, with the chooseS shorthand, transforms firings with a function returning an option and fires only
the values it produced. It is map f >> filterSome in one step, takes the stream last like everything else here, and is
the counterpart of List.choose.

Requires SodaFlow.Core 3.x. The internal helper this calls was renamed in step, so a 2.x core resolved against this
package would throw MissingMethodException. This package's dependency on SodaFlow.Core is declared as a range bounded at
the next major, so that pairing is refused at restore rather than discovered at runtime.

2.0.1

Adds the release notes below. 2.0.0 shipped without any, because the mechanism that reads them from a file landed after
that version was tagged. No code change since 2.0.0.

2.0.0

BREAKING: the two listen functions swapped names, as in the C# package. Stream.listen and Cell.listen are now the weak
ones, listenStrong the strong ones, and the listenS and listenC shorthand aliases follow.

Same quiet breakage: a call that ignores the returned handle keeps compiling and becomes a weak subscription, which
fails later as listeners that stop firing. Rename every existing listen call to listenStrong first, then decide which of
them wanted to be weak.

Fixed: alarms were never delivered while the thread pool was saturated. The timer loop ran with Async.Start on the pool,
so under pool pressure it was never scheduled and no alarm fired. It now waits on a dedicated background thread. The
per-iteration CancellationTokenSource, allocated on every pass and never disposed, is gone, and SetTimer no longer
cancels while holding the timer lock.

Every module, type and function is now documented. Previously this assembly shipped an empty XML documentation file
despite having generation enabled, so IntelliSense had nothing to show for any of it. FS3390 is enabled, so the comments
are checked at build time.

Requires SodaFlow.Core 2.0.0 or newer.

---

About this package

The F# surface over SodaFlow.Core: modules of curried, pipeline-friendly functions over streams, cells and behaviors,
plus an AutoOpen module of suffixed aliases so open SodaFlow alone gives you mapS, listenC, sendS and the rest. Install
this to use SodaFlow from F#; it brings the core with it.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
