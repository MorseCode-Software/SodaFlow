6.2.0

Added: MultipleSelection has the values that a user selected in a list or in a collection, and SelectionEdit is a
request to change it. A request selects, deselects, or toggles values, replaces the selection, clears it, or selects
all. (#641)

Added: StreamSink<T>.KeepLatest, a function for StreamSink.Create that keeps the last value where one transaction has
more than one send: StreamSink.Create(StreamSink<int>.KeepLatest). (#560)

Changed: a loop block that returns null throws InvalidOperationException that says so, and not NullReferenceException.
(#531)

Changed: each stream uses 8 bytes less memory. (#546)

Changed: the message of DependencyCycleException names each operator of the cycle, the type of its values, and the
method of the function where the operator has one. It starts with the same sentence as before. (#550)

Changed: ListenOn allocates 72 bytes less for each value. A value now costs the same as a Listen whose handler queues
the work by hand. (#556)

Fixed: an alarm could fire late, or not until another transaction started, when the clock moved. If the clock went back
just after a timer fired, for example at the end of daylight saving time, the alarm waited for a transaction from other
code. Now it fires when the moved clock reaches its time. If the clock jumped forward past a deadline while the timer
thread waited, for example at the start of daylight saving time, the alarm could come up to 1,000 seconds late. While a
timer is set, the timer thread now checks the clock at least every 10 seconds. (#520)

Fixed: a timer system whose clock threw at its first read made the constructor throw, but left a background thread that
read the clock again and again, with hundreds of thousands of calls to the handler each second. The constructor now
stops that thread, and the timer thread waits one second after each exception from the clock. (#520)

Fixed: a switch whose selector builds a cell from a loop that a failed loop block left made each later transaction fail,
until a garbage collection. A read of such a loop in the sample phase now gives no value, as it does in the drain, and
the transaction commits. Each later read of that cell throws the same exception. (#531)

Fixed: where the caller catches the throw of a loop block and the transaction goes on, a Gate, AccumLazy, Lift, Apply,
or SwitchC that the block built no longer fails that transaction. (#531)

Fixed: after a loop block throws, a Lift, a Lift of a list, Merge, a Merge of a list, SnapshotLatest, or Apply that the
block built stayed linked to its inputs. On 6.1.2, a later send into an input no longer throws, but each such send still
ran the operator again, and its read of the loop threw and was caught inside the library. Now the operator stops its
inputs after the first such read, as an operator of one input does, and gives no value after that. (#531)

Fixed: a Listen or ListenOn call whose handler or post function threw at the current value left its link in the graph
until a garbage collection. Each later send then ran the handler again and failed, for every other listener too. The
call now removes its link before it throws. (#532)

Fixed: an alarm from At or Debounce that the program stopped using kept its timer until the deadline, with about 300
bytes. With far deadlines, such as session timeouts or reminders, and alarms that come and go with rows or requests, the
memory grew until those deadlines passed. The timer is now canceled after the garbage collector takes the alarm. A
custom timer implementation can then get Cancel on a thread of the library with no transaction open, so its Cancel must
be safe on any thread. (#535)

Fixed: a stream with no listener whose unlink could not be queued, for example at an out-of-memory error, never unlinked
from its inputs after that. The unlink is now queued before it is marked as queued. (#537)

Fixed: the library kept an internal list as large as the largest transaction for the life of the process, which grew
with the number of listeners that fired in one transaction. (#546)

Fixed: a Map or a Lift of a cell with no listener kept the value from when it stopped following its input, beside its
current value, for the life of the cell. (#546)

Fixed: on a UI thread, a window procedure no longer runs in the middle of a transaction of that thread while SodaFlow
waits for one of its inner locks, for example because a different thread disposes a listener. A Send there joined the
open transaction, or threw InvalidOperationException with a message about a callback. The wait for a transaction of a
different thread still lets the window answer, as before. (#581)

Fixed: after a SwitchS selected a stream below itself while nothing listened, a second Listen on that stream gave a
listener that got nothing, also after the selection was correct. That Listen now throws DependencyCycleException again,
and a Listen after the correction gets each value. (#595)

Fixed: an alarm fired two times when a custom ITimerSystemImplementation ran the callback of its timer two times. The
test clock that the documentation showed before did this where two alarms were due at one advance. The timer system now
ignores each call of a callback after the first. (#607)

Obsolete: CellStreamSink<T>. It does what it did, and the compiler gives warning CS0618. Use a StreamSink<T>:
StreamSink.Create(StreamSink<T>.KeepLatest) keeps the last value of a transaction, as Cell.CreateStreamSink<T>() does. A
build with warnings as errors must change. The next major version removes it. (#560)

6.1.2

Fixed, a regression in 6.1.1: a loop block that samples its loop too early gives its exception again where the block
runs in the function of an operator or in a handler of Listen. An example is a Map that builds a view model. On 6.1.1,
Send did not throw, and the operator or the handler got no value after that.

Fixed: after a loop block throws, a Lift, Merge, SnapshotLatest, Apply, or switch that the block built no longer makes
each later send into its input throw. 6.1.1 fixed this for the operators with one input. The same holds after a block
that returns null. One case is left. When the function of a switch builds a cell from the loop, for example with Map,
each later send into the outer cell of that switch still throws, as long as the switch is in memory.

With SodaFlow or SodaFlow.FSharp 6.1.1 on this version, a send can throw that did not throw before: where code catches
the exception of a loop block in an open transaction, and then sends in that transaction into an operator that reads the
loop. Update SodaFlow or SodaFlow.FSharp to 6.1.2 together with this package.

Fixed: code that runs on a thread while that thread waits for a transaction of a different thread no longer runs in a
transaction that did not start. On a UI thread, Windows can call a window procedure in that wait. A Send there then did
nothing until later, a Sample read with no lock, and a graph that it built could make the Send of the other thread
throw. That code now opens a transaction of its own, as it does at each other time. Thus, if a listener on a different
thread waits for that code, for example because it sets a property of a Windows Forms control, the two threads now wait
for each other forever. Use ListenOn for such a listener, which runs it with no transaction open.

Fixed: Thread.Interrupt of a thread that waits for a transaction of a different thread no longer removes values of that
transaction. The thread that waited still gets its ThreadInterruptedException.

Fixed: two switches that changed places in one transaction, where one of them had no listener, failed when the outer
cell of one switch came after a chain of operations. The transaction did not end and used memory until
OutOfMemoryException, while it held the lock of the transactions, or it threw a false DependencyCycleException. Now each
switch follows its new selection. A selection that makes a real cycle still throws DependencyCycleException.

Fixed: a send from the function of Lift, Apply, Merge, or SnapshotLatest did not throw at the call. The transaction
committed its values, and then threw InvalidOperationException with a message about a last action. Now the send throws
InvalidOperationException at the call, as a send in a listener or in the function of Map does, and the transaction rolls
back. A send from the function that combines two sends to one sink still fires in the same transaction.

6.1.1

Fixed: a cell from AccumLazy, or a stream from CollectLazy, kept its initial LazySample for its life, and the sample
kept the cell, behavior, or function that it read. A fold that started from a sample of the fold before it kept that
fold, so each fold that a switch replaced stayed in memory and linked to its source. Now the fold lets the sample go
after its first commit, and a sample lets its source go when it has its value.

Fixed: a wait for one firing of an alarm completes when a garbage collection runs before the alarm. On 6.1.0, the
collection took the wait, so the Task of ListenOnceAsync on the stream of ITimerSystem.At, or on a Debounce, never
completed, and no exception said so. A timer that is set now holds each wait on its alarm, as it did on 6.0.0.

Fixed: such a wait also lives while no timer is set, as long as the program holds a source of the deadline cell, or of
the stream that Debounce takes. On 6.1.0 and on 6.0.0, a collection before the deadline had a time took the wait.

A stream of At or Debounce that no code uses, and that no code waits on, still leaves memory with its timers, as from
6.1.0.

Fixed: a Cell.Loop, Behavior.Loop, or ForwardReference block that threw left its loop with no definition, and the
operators that it made stayed linked. Each later firing of an operator that read the loop threw "LoopedCell was sampled
before it was looped", and failed its transaction. Now that firing gives no value, as a switch does, and the operator
stops. The other listeners of the stream get each value.

Fixed: two switches that change places in one transaction threw DependencyCycleException. Now one switch can start to
follow a second switch in the same transaction where the second stops following the first. This holds for SwitchC,
SwitchB, SwitchS, OrElseStreams, and MergeStreams, for a SwitchS with a SwitchC, for chains and rings of three or more
switches, and when the selection of one switch comes through a long chain of operations. A selection that makes a real
cycle still throws DependencyCycleException, and each switch keeps what it held before the transaction. A SwitchC still
cannot select a cell that depends on a SwitchS while that SwitchS follows the SwitchC. Move the SwitchS in an earlier
transaction.

Fixed: a SwitchS whose new stream did not link, for example because of a DependencyCycleException, kept its stream but
recorded the new one as its stream. If a later transaction moved that SwitchS and then failed, the SwitchS followed the
wrong stream after the failure.

Fixed: a SwitchC that left a cell in the transaction where that cell got a new value gave that value to the functions
after it, although the switch never held it. For example, a Map after the switch ran its function with that value, and
a function that threw for that value failed the transaction. Now the switch gives only the value of the cell that it
selects.

6.1.0

New: IBehavior<T>, ICell<T>, and IStream<T>, covariant interfaces that Behavior<T>, Cell<T>, and Stream<T> implement. A
cell of values of a reference type is also an ICell of each base type of that type. Code outside SodaFlow cannot
implement them. The Widen operation of SodaFlow takes them, so it needs only the base type as a type argument, and the
compiler checks it.

New: the implementation of OrElseStreams and MergeStreams, which SodaFlow and SodaFlow.FSharp call. Each merges one
stream from each item of the collection that a cell holds. A new collection keeps the link of each stream that stays.
ICell<T> gets an internal member that gives the cell as a cell of its own type. Thus, each method takes a cell of any
collection class with no map. A new collection links its streams when its transaction ends, in the same step as each
SwitchS selection of that transaction. If one of those links throws DependencyCycleException, each one undoes, so every
merge and switch keeps the streams of the value that its cell keeps.

Changed: Operational.Updates of a cell now gives the coalesced updates that the cell keeps, where each call built a new
coalesce of the updates of the behavior. The two fire the same values in the same transactions, so a listener sees no
difference. Each call after the first on one cell allocates nothing, where each call allocated about 530 bytes on .NET
10. Operational.Updates of a behavior that is not a cell is unchanged. The cell keeps the stream, as it does for
Updates(), and two calls on one cell give the same stream. Thus, a cell sink, or a hold directly over a stream sink,
keeps the cost of the coalesce after the last listener goes: a send to it then allocates about 440 bytes, where it
allocated about 288 bytes. Accum, and a Calm of a cell sink, keep it too. A cell from Map or Lift, or a hold of a stream
from Map, Filter, OrElse, or Snapshot, is not changed in this way, because its coalesce runs only while something
listens.

Changed: a large transaction keeps its own queues off the large object heap. A transaction keeps its samples, the
nodes that it activates, and the actions that it runs at its end in lists. Each list doubled as it grew, and after a
few thousand entries each new array went on the large object heap. Each list now stops at 2,048 entries, which is 48 KB
or less, and keeps the entries after that in arrays of 1,024 that it never copies. A transaction with fewer entries
runs as before, and each transaction runs its actions in the same sequence as before. In an application that builds
10,000 bound values in one transaction, the large object heap that the build allocates falls from about 3.5 MB to
0.8 MB, and the build takes about 20% less time. What stays on the large object heap comes from other code.

Changed: a transaction finds the next rank that holds an entry from a bitmap of the ranks, where it looked at each rank
in turn. Thus, a transaction with one entry at a low rank and one at a deep rank costs less. A send to a sink whose
targets are a map and a merge after a chain of 1,000, 10,000, or 100,000 maps takes about 0.36 µs on .NET 10, where it
took 1.4 µs, 11 µs, and 106 µs. On .NET Framework 4.7.2 it takes about 0.92 µs, where it took 2.4 µs, 16 µs, and
155 µs. A transaction with all of its entries at one rank takes the same time as before, within the noise of the runs.

Changed: when a failed transaction built a SwitchS, SwitchB, or SwitchC, and the late first selection of that switch
also throws, the caller now gets an AggregateException that holds the exception that failed the transaction first and
the exception of the selection after it. Before, such a switch did not select at all, and the caller got only the
exception that failed the transaction. This comes from the fix below.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

Changed: SodaFlow 6.0.0 and SodaFlow.FSharp 6.0.0 also run on this version, and their list forms of Lift for cells
and behaviors, and of OrElse for streams, now check the list at the call, as those of 6.1.0 do. A list with a null
element gets ArgumentException, which names the argument and the index of the null. On SodaFlow.Core 6.0.0 the same
call got NullReferenceException from inside SodaFlow, or for OrElse of a list with one null, gave null.

Fixed: a SwitchS, SwitchB, or SwitchC that a transaction built did not follow its first inner stream or behavior when
that transaction failed, so a later firing of that stream, or a change of that behavior, never reached it. Now such a
switch selects from the current value of its outer behavior, and follows that selection from the next transaction.

Fixed: a link that throws DependencyCycleException stayed in the graph, so the cycle it would make was live. A switch
that selected a stream or a cell from its own output, or a loop that read itself with no hold, threw as it must, but one
later send then went around the cycle and gave thousands of values. The rank walk also raised the nodes on the path of
the cycle before it threw, and they kept those ranks, so a node beside the cycle could run before a node it listens to:
a merge then fired two times in one transaction. Now a link that throws leaves no link and puts back each rank that it
raised, and the graph works as if the link did not occur.

Fixed: when two SwitchS selections happened in one transaction and the second threw DependencyCycleException, the
first switch kept its new stream, though the transaction failed and its outer behavior kept the old one. The switch
then followed a stream that nothing selected. Two switches that selected each other's output kept a link each, so each
gave values from the other. Now each selection of a transaction that fails is undone, and each switch follows the
stream of its outer behavior. A SwitchS selection whose link threw also kept the stream that it selected connected to
its inputs, so that stream ran its functions with nothing listening. Now that stream disconnects as any stream with no
listener does.

Fixed: a SwitchB or SwitchC that selected a behavior or a cell made from its own output, after the switch had
disconnected from its inputs, ended the process with a stack overflow, which no catch can stop. A switch disconnects
when an input changes while nothing listens to it, the usual state of a cell that code only samples. Such a switch made
no link for the selection, so the selection did not throw DependencyCycleException as it does on a connected switch.
The next Sample, Listen, or Snapshot of a cell in the cycle or below it then read around the cycle until the stack was
gone. Now that read throws DependencyCycleException, so a Listen, or the send that fires a Snapshot, fails. The
selection itself still commits, so each such read throws until the switch selects a cell that does not depend on it,
and reads then give values as before.

Fixed: an At stream that a failed transaction built never fired. The failure discarded the first deadline of its cell,
and the cell did not change after that, so no timer was set. The At stream and its listeners stay in the graph after
such a failure. Now the At stream reads the deadline of its cell after the failure, and fires at that deadline.

Fixed: an At stream threw InvalidOperationException, "A stream sink takes one send in each transaction", and did not
fire, when two of its timers came due at one time. This occurred when the cell got the same deadline again while the
timer of that deadline fired on its thread. The exception went to the handler of the timer system. Now the At stream
fires one time for that deadline.

Fixed: when the implementation threw from the cancel of a timer, at the commit of a new deadline for an At stream, the
exception left that commit. The At stream then kept a timer that did not commit, and did not follow its cell after
that. A later failed transaction left its timer, and the alarm fired at a deadline that did not commit. Also, where the
cancel threw before it stopped the timer, or the implementation fired the timer after its cancel, the alarm fired at
the deadline that the commit replaced. Now the commit completes, the exception goes to the handler of the timer system,
and a timer that a commit replaced sends no alarm after its cancel.

Fixed: when the implementation threw from the cancel of a timer in a transaction that failed, an At stream stopped
following its cell. The failed transaction had moved the deadline, and its discard took back the timer of that move. The
caller got both exceptions, as it must, but the At stream did not take part in the commit or the discard of any later
transaction. The next move that committed did not cancel the timer of the deadline that it replaced, so the alarm fired
at that deadline too, and a later move that failed left its timer, so the alarm fired at a deadline that did not commit.
Now the At stream follows its cell after such a failure, and the caller still gets both exceptions.

Fixed: an At stream fired at a deadline that a committed transaction had already moved or cleared. This occurred when
the timer of that deadline came due on the timer thread while the transaction was open, so that transaction started
before the deadline. Debounce, which is built on At, then gave its value before the quiet time ended, and sometimes
gave it two times. Now the time of the transaction, which is the value of Time in it, decides, and not which thread is
first. A transaction that moves or clears a deadline after its own time stops that alarm, also when the timer already
fired. A deadline at or before the time of the transaction was due before the change, and its alarm fires with its own
time, whichever thread is first.

Fixed: an At stream that no code used any more stayed in memory while it had a timer that had not fired, and so did
the graph of its deadline cell. A change of the deadline then set a new timer before the last one fired, so an At whose
deadline kept moving ahead of the clock never went. A Debounce on a stream that fires more often than its quiet time is
such a case: on .NET 10, each dropped Debounce kept about 5 KB, and set a timer and allocated about 1 KB at each firing
of its stream, until the stream went quiet. Now a timer does not keep its At stream in memory. The At stream lives while
code holds it, listens to it, or holds a stream made from it, as every other stream does. A timer of an At stream that
is gone stays in the implementation until its time, and then sends nothing.

Fixed: an action that the internal TransactionInternal.AfterLast queued, and that threw, failed its transaction, though
the transaction had committed and each cell kept its new value. The outcome of the transaction then showed a failure,
the actions after it in the queue ran only their discard, and the actions that the transaction posted did not run. The
send of a batch by the binding scheduler of SodaFlow.Core.Bindable.ObjectModel is such an action. Now the transaction
stays committed: each action in the queue runs, then the posted actions, and then the caller gets the exception, or an
AggregateException when two or more threw.

Fixed: a Once whose first firing was in a transaction that failed never fired again. Once stopped its link at that
firing, and the failed transaction did not start it again, so a Hold or a Listen of the output of Once got no value. Now
Once stops its link only when the transaction of its first firing commits. After a transaction that fails, the next
firing of the input goes through Once.

Changed: each count that this package keeps throws OverflowException when it passes the largest value of a long,
where some went back to the smallest value. After that wrap, a timer or an event at the same time as an older one came
first. The count of transaction ids already stopped there, and it now throws OverflowException where it threw
InvalidOperationException. No process gets near these limits.

Fixed: a last action whose commit threw failed its transaction, though part of the transaction had committed. The last
actions before it kept their new state, the one that threw stayed as the throw left it, and the ones after it ran their
discard, so the state after the failure depended on the order of the queue. The outcome showed a failure, and the
after-last actions and the posted actions of the transaction did not run. Now each last action commits and the
transaction stays committed: the after-last actions and the posted actions run, and then the caller gets the exception,
or an AggregateException when two or more threw. A commit must not throw, and one that does must not leave its own state
half done. The link actions still run first, and a link action that throws still fails the transaction with nothing
committed. A bindable value that updates from such a transaction reads its cell again, because the value that it carried
out of the transaction can be out of date where a commit threw.

Fixed: when a transaction failed and one of its discard actions threw, the discards after it did not run. A discard
resets the state that queued its action, so a hold whose discard did not run kept its old value for good, and a
prioritized action that was not discarded ran in the next transaction. When a listener or a posted action failed the
transaction, the caller also got only the exception of the discard, and lost the exception that failed it. Now each
discard runs, also after one throws. The caller gets the exception that failed the transaction first, then the exception
of each discard, in an AggregateException. The binding scheduler of SodaFlow.Core.Bindable.ObjectModel sends its batch
in a discard, and a SynchronizationContext whose Post throws, as a WinForms control does after its handle is gone, made
such a discard throw.

Fixed: a cell that starts from a lazy sample could hold a value other than the one that a read of it gave in the
transaction that made the sample. A read of such a cell in that transaction, from the body or from a listener, gave the
value of the sample at that time. At the end of the transaction, SodaFlow read the sample again, so a send after the
first read changed the value that the cells kept. Now SodaFlow reads the sample one time in that transaction, and each
read and each cell that starts from it gets that value.

Fixed: a cell that a failed transaction built with HoldLazy, AccumLazy, CollectLazy, ConstantLazy, or a cell loop
started from the value that its source had at the first read of the cell after the failure, and not from the value at
the build, as a cell built with Hold from Sample does. The failure made the lazy sample forget its value, so a send
between the failure and that read changed the start value. Now a lazy sample keeps its value through a failure, and
SodaFlow reads each sample that the failed transaction did not read before a different transaction runs. If that read
throws, the caller gets its exception after the exception that failed the transaction, in one AggregateException. A
read of a loop that the failed transaction did not define gives no exception, and the cell has no value, as before.

Changed: SampleLazy of a cell or a behavior gives its committed value, which is the value that Sample gives. Thus,
HoldLazy works as Hold does with Sample, and it also works with a loop that is open. Before, a lazy sample gave the
value at its read, which held the sends of the transaction up to that time. A hold from SampleLazy, built in the
transaction of a send, now starts from the value before the send, as a hold from Sample does. The send reaches the hold
only when the stream of the hold fires.

Changed: a Map or a switch built in a transaction starts from the committed values of its inputs, and the
updates of that transaction then reach it as they reach one built before. Before, a Snapshot of such a map in the
transaction of a send could read the value after the send, where a Snapshot of its input read the value before.

Fixed: a Merge of a list of streams whose function threw could fold values of the failed transaction into the next one.
The merge folds the values of its streams in sequence, and clears each slot as it reads it. A throw from the function
stopped the fold, so the slots after that point kept their values. The next transaction that fired the merge then folded
them in. Now a throw from the function clears each slot.

No change to the public API of this package from ListenOn. It holds the code behind ListenOn of SodaFlow 6.1.0 and
listenOn of SodaFlow.FSharp 6.1.0, which require this version.

6.0.0

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: SampleLazy returns a LazySample<T>, and HoldLazy, AccumLazy, CollectLazy, and ConstantLazy take one, where
each used a Lazy<T>. Only SodaFlow reads a LazySample, at the end of the transaction that asked for it, so a transaction
that fails can forget the value the sample took. A Lazy<T> keeps the first value it gives, and that was the defect
below. Map transforms a LazySample, Lift combines two to eight, and LazySample.Defer makes one from a function, for an
initial value that is not a sample of the graph. A function given to any of them runs once for each value, however many
cells start from the sample, and runs again after a transaction that failed, so it must be pure and must not send. A
sample that forces itself, which a loop that is not closed can cause, now throws an InvalidOperationException whose
message says so; before, Lazy<T> reported a ValueFactory that accessed its own Value.

BREAKING: GetListenerWithWeakReference is gone from IListener, and the IListenerWithWeakReference that it returned is
internal. The weak view is the library's own work, and a caller that implemented IListener had to write a method whose
contract was the library's. Every listener the library makes still has its weak view.

BREAKING: the strong listener is removed, and one kind of listener is left. IStrongListener and IWeakListener are gone,
and IListener is an IDisposable. Its Unlisten is gone, because Dispose did the same thing. Thus, a call to Unlisten
changes to Dispose, and a type that implements IListener renames its Unlisten to Dispose. A listener listens while a
caller holds it, it keeps the stream that it monitors in memory, and the garbage collector removes it after no caller
holds it. ListenStrongImpl and ListenOnceStrongImpl, which the language packages gave as ListenStrong and
ListenOnceStrong, are removed with the strong and weak composite and empty listeners. A strong listener that a caller
dropped continued for as long as a source of its stream lived, and nothing could stop it. A caller that used one must
keep its listener, in a field or in a using statement. The keep-alive sets stay for the one-shot listener of
ListenOnceAsync, because an await has no place to keep a listener.

BREAKING: MutableListener is internal, and Cleanup is removed. Nothing outside the library needed a MutableListener; its
ClearListener, which only callers outside the library used, is removed with it. Nothing in the library used Cleanup,
which ran an action when the garbage collector removed it, at a time the collector chose; its own documentation advised
IDisposable for a release at a known time.

BREAKING: Cell<T> derives from Behavior<T>. A cell is now the behavior that it held, so a cell goes wherever a behavior
is expected. A behavior that an operation derives is still not a cell, even when a cell feeds it, so a cast cannot
recover the steps of a value whose type says it is continuous. LoopedCell<T> is a Cell<T> and no longer holds a
LoopedBehavior<T>. Behavior<T> loses three protected members, ValueProperty, UsingInitialValue, and
NotUsingInitialValue, which nothing outside the library could reach, because its constructors are internal.

Changed: a derived stream or cell that nothing observes disconnects from its inputs, so a send no longer reaches it. On
streams, this covers Map, Filter, FilterSome, Choose, Snapshot, and the merges. It also covers maps and lifts of cells
and behaviors, the switches, and the stream that Listen on a cell uses. A node with no listener disconnects at the end
of the first transaction in which one of its inputs fires, and the nodes below it that it was the last listener of
disconnect with it. A listener that comes back before then finds it connected, and a later listener connects it again in
the transaction of the listen, with the value of that moment. While a derived cell is disconnected, a sample computes
its value from its inputs, once for each change of those inputs. So the function given to Map, Lift, or a switch on a
cell that nothing observes runs when the value is read, and not on each update. A function that throws for some input
then throws from the read or the listen, and not from the send that changed the input, and that send commits; give such
a function a result for every input, such as a Maybe. Hold, Accum, Collect, Once, SnapshotLatest, and the updates of a
sink stay connected. On .NET 10, a send into a cell with a hundred maps that were listened to and released went from
25.6 µs and 56,288 bytes to 175 ns and 536 bytes. The case that disconnects a map and connects it again each time, a
send into its source before each bind and unbind, went from 731 to 910 ns.

Changed: a looped behavior sampled before its loop closes throws an InvalidOperationException whose message names
LoopedBehavior, where it named BehaviorLoop, which the C# package removes in this release.

Changed: a looped cell sampled before its loop closes throws an InvalidOperationException whose message names
LoopedCell, where it named LoopedBehavior.

Fixed: the wait of ListenOnceAsync on a stream with more than one input is held by every root of that stream, so it
lives while any of them does. Before, Lift, Apply, Merge, OrElse, MergeMaybes, SwitchB, SwitchC, and SwitchS took the
keep-alive set of their first input only. A wait on a lift whose first cell the application dropped, while it kept
sending into the second, was collected, and its task did not complete. A wait on a switch over a constant cell had no
root from the start. A wait that passes a switch now lives while the outer cell or the selected inner lives. A
cancellation still releases the wait from every root, also where a switch is in a loop, as in a view model that a
ForwardReference builds and that switches onto its own output.

Changed: the keep-alive set of a loop goes to the roots of the stream that closes the loop at the first wait in the set,
where it went there at the close of the loop. A set with no wait keeps nothing alive. Thus, a graph with no wait from
ListenOnceAsync gives no set to a root, and its switches walk nothing, where each move of a switch that fed a loop
walked from the loop two times. A set stays in the roots after its last wait leaves. On .NET 10, on a blotter of 10,000
orders, a reverse of the sort took 2,250 µs and takes 2,020 µs.

Changed: a throw from the body of Transaction.Run or RunVoid fails the transaction that the call opened. Before, the
transaction still closed: the sends made before the throw ran, every cell they reached took its new value, and the
exception was thrown after that. Now no send made before the throw reaches the graph, each cell keeps its previous
value, a Post with a release queued before the throw gets its release with the exception as the cause, and the throw
continues to the caller. A throw from a nested Run reaches the body of the root transaction and gives the same result. A
throw from a listener during propagation already did this, and "atomic" promises it; code that relied on the partial
commit has to send before the code that can throw, in a transaction of its own.

Fixed: a stream or a cell that a failed transaction built works in the transactions after it. With the change above
alone, a map, a hold, or a listener built in a body that threw never fired, and neither did an object that is built at
its first use and then kept, such as the updates stream of a cell. A failed transaction now discards its sends and keeps
the graph it built. No released version had this defect.

Fixed: a listener disposed during a transaction no longer gets the firing that the transaction had already queued for
it. Dispose only removed the listener from the stream, so a firing already in the queue still ran the handler: a
listener that disposed another listener on the same stream, or on a stream further along, still saw that listener run
once more, and a Dispose from another thread could return before the handler ran. Dispose now stops the handler
immediately, as lifetimes.md says, also for the replay of earlier firings that a new listener gets.

Fixed: the updates of a switch no longer fire for its initial value. The first selection of a SwitchC or a SwitchB sent
the current value of the selected behavior on the output, in the transaction that built the switch. So Updates() of a
SwitchC, and Operational.Updates of a SwitchB, gave that value to a listener in the same transaction, where the updates
of each other cell give nothing for its initial value: a graph built in one transaction saw one extra event, for example
in a Merge or an Accum over those updates. An update in that transaction, of the outer behavior or of the selected one,
still fires, and so does each later selection. Values() of a SwitchC, and Operational.Value of a SwitchB, still give the
initial value one time.

Added: DependencyCycleException, an InvalidOperationException, is what a loop that closes on itself without a delay
throws, where before it threw a bare System.Exception with the same message, which a caller could not catch apart from
anything else. The message is unchanged. Nothing in the library throws a bare Exception any more.

Building a graph costs less. A node in a chain, a link, a hold, a map or a lift of a cell, a switch, and a constant each
take fewer objects, and a stream with no attached listener takes no weak handle and no registry slot. Each step was
measured against the code just before it, per thousand built, on .NET 10. A chain of maps went from 1.57 ms and 909 KB
to 1.06 ms and 488 KB. A switch of a constant cell went from 27.9 ms and 7,491 KB to 11.9 ms and 3,756 KB. The garbage
collector has less to do: a full collection over 100,000 live maps went from 25.6 ms to 19.2 ms, and the registry sweep
after a young collection no longer walks the live graph.

A send costs less. A firing reads the listeners of each stream it reaches without the lock that the whole process
shared, and a transaction that commits gives its queues to the next transaction. With that reuse alone, on .NET 10, a
send to a sink with one listener went from 245 to 190 ns and 536 to 288 bytes, and through a chain of 32 maps from 2,618
to 2,077 ns and 6,072 to 2,848 bytes. A send whose only listener is at a deep rank no longer walks every empty bucket
below that rank: with the chain at 1000 maps, 4965 ns to 352 ns. FilterSome and Choose map and filter in one node, and a
firing of FilterSome no longer allocates 96 bytes on .NET 10.

Lifts and merges cost less. Lift, Apply, SnapshotLatest, MergeMaybes, and each Merge and OrElse go through one node,
where an update crossed three nodes, six for Apply, or a balanced tree of pairwise merges for a list of streams. Nothing
a caller can see changes. On .NET 10, a send to one input went from 627 to 430 ns and 1,304 to 928 bytes for a Lift of
two, and from 760 to 442 ns on the argument of an Apply. A send that switches the outer cell of a switch went from 3.03
µs and 3,260 B to 1.16 µs and 1,858 B.

Transactions cost less. Transaction.Run and Transaction.RunVoid allocate nothing of their own: on .NET 10, an empty
RunVoid inside an open transaction went from 27 ns and 176 bytes to 6 ns and nothing. Transaction.Post allocates nothing
of its own when no transaction is open, and Sample from outside a transaction allocates no delegate. Cell.Calm opens one
transaction when called outside one, where it opened four, so a calm built from outside is now atomic with respect to a
send from another thread. The start hook of a timer system no longer allocates 56 bytes at the start of every
transaction in the process. Some of the changes below cost time, on .NET Framework 4.7.2 only: an empty transaction went
from 92.1 to 100.0 ns, and a send to one input of a lift of two cells from 1,241 to 1,265 ns. The README of the
benchmarks project in the repository gives every measurement behind these paragraphs.

Fixed: a transaction that fails no longer moves an alarm. At canceled the timer of the old deadline and set one for the
new deadline while the transaction was still open. When something later in that transaction threw, the cell kept its old
deadline, but the alarm fired at the deadline that never committed, and never at the one the cell held. Debounce is
built on At, so a failed transaction could make a debounce fire early, late, or not at all. The old timer is now
canceled only when the transaction commits, and a transaction that fails revokes the timer it set, which then sends no
alarm.

Fixed: a deadline that the clock cannot subtract no longer fails every transaction. The start hook of each transaction
found the timers that are due by subtracting the current time from the earliest deadline. For SecondsTimerSystem, a
deadline at infinity, at double.MaxValue, or more than about 29,000 years ahead has no interval in a TimeSpan, so that
subtraction threw and failed each transaction in the process before its body ran, the one that would clear the deadline
included; only disposing the timer system recovered. The hook now compares the times, which cannot throw, and the
seconds clock gives a far interval as TimeSpan.MaxValue. A custom clock whose subtraction throws leaves the transactions
working too; its timer thread still reports each throw to the handler.

Changed: a NaN deadline is refused. Comparer<double>.Default puts NaN before all other times, so it was always the
earliest timer and was always due. At now throws ArgumentOutOfRangeException in the transaction that gives a NaN, for
any timer system whose time is a double or a float, so that transaction fails and the cell keeps its deadline.

Fixed: a deadline more than about 24.8 days ahead no longer makes the timer thread spin. Its wait threw above
int.MaxValue milliseconds; the thread gave each throw to the handler and tried again at once, which used a core and
called the handler about 220,000 times a second until the deadline was cleared. A deadline at DateTime.MaxValue, a
natural spelling of "never", did it. The wait was also cut to whole milliseconds, so under a clock resolution a deadline
less than a millisecond past a step made waits of no time until the clock reached its next step. The wait is now rounded
up to whole milliseconds and kept between one millisecond and 1,000 seconds; the worst case under a resolution is a wake
each millisecond for one step.

Fixed: a listener of an alarm, or of the updates of Time, that throws no longer fails an unrelated transaction. The
start hook delivers a due alarm in a transaction of its own, at the start of whichever transaction comes first after the
deadline, on any thread. A throw there failed that transaction before its body ran and never reached the handler, and a
listener of Time that always threw failed every transaction. The hook now gives each such exception to the handler of
the timer system. The failed alarm is dropped, as the sends of any failed transaction are; a failed send of Time leaves
Time as it was, and the next transaction sends the time again.

Fixed: disposing a timer system inside a transaction no longer deadlocks while an alarm fires. The disposal waited for
the timer thread to end, and the thread, having fired an alarm, waited for the transaction lock, which the disposing
thread held. Dispose now removes the start hook at once and stops the timer thread after the transaction releases its
lock; with no transaction open it stops it at once, as before. No alarm reaches the graph after Dispose returns in
either case. A clock's Stop, which the disposal calls, therefore runs after a transaction that disposes it, and not
inside it.

Fixed: a posted action that throws delivers none of its sends. A posted action runs in a transaction of its own after
the transaction that posted it closes, and a throw from it now fails that transaction, as a throw from the body of a
transaction does: the sends it made before the throw do not reach the graph, and a cell it sent into keeps its value.
Before, the sends propagated and the cells changed. The exception continues to the code that ran the transaction that
posted the action, as before, and a release given with the action still runs.

Fixed: a posted action, or an element of a split, whose transaction fails no longer leaves behind the work it deferred.
Each runs in a child transaction of the transaction that deferred it. When the child failed, by a throw from the action
or from a listener while it propagated, the actions it had posted ran, their releases did not, and the values it had
sent through Defer or Split arrived in later transactions, although the transaction that produced them was discarded. A
child that fails now takes back what it deferred, and the release of each post that goes runs with the child's exception
as its cause. A release that throws comes out after that exception, in one AggregateException, as it does for the first
transaction.

Changed: the release of a Post, the action that runs where the posted action does not complete, now runs after the
transaction lock is free, on the same thread, with no transaction open, before the call that opened the transaction
returns. Before, it ran in place: in a transaction that had already sent its values, or in the one that was failing, so
a send from a release went nowhere, and a Post from it ran only where that transaction still drained. Now a send or a
Post from a release opens a transaction of its own and arrives. A release no longer runs before the posted actions
queued after it, and its place among them is not something to rely on. A transaction on another thread can now run
between the release of the lock and the release: a release that reads cells can see that transaction's values, and a
release that undoes state outside the graph can find that state already changed. A release should therefore do one job:
free the code that waits. A throw from a release still comes after the exception that caused it, in one
AggregateException, and that order is the part to rely on. Where two or more posted actions fail in one transaction,
each release no longer comes right after its own posted action in one flat list, and code that read that list by
position has to look for the order instead.

Changed: a chain of releases has a limit. A release can post, and the release of that post can post again; before, such
a chain with no end never returned. A transaction that a release opens now runs its own releases before it returns, so
each step of such a chain is one level deeper on the thread. At 32 levels, a new transaction or Post on that thread
throws DeferredChainLimitException before it starts. A Post refused there runs neither its action nor its release, and
the exception comes out of the call that started the first transaction. Every release that is already waiting still
runs.

Changed: a chain of deferred work that has no end throws DeferredChainLimitException, an InvalidOperationException,
where before it ran forever. A value that finds its way back to its own source through Defer, Split, or a posted action
that posts again, made a new transaction for every lap: the call that started it never returned, with no exception. The
drain of a transaction now counts the rounds of splits that it runs, and the generations of posts that it runs after the
last round, and stops when either count is at 100,000. The exception comes out of the call that started the first
transaction, after any other deferred failure. Every transaction before the limit has committed and its values stay; the
work that was still waiting does not run, and a post that was waiting gets its release with the exception as the cause.
A chain that does end, but only after more than 100,000 laps, throws as well, and there is no setting for the limit. The
count is of depth and not of volume, so one split of a million elements is one round. The count of generations starts
again after each round, so a chain of posts inside each lap of a chain of splits is held to the limit once for each
kind.

Fixed: no transaction gets the id zero, which also marks an input slot of a merge, lift, apply, or snapshot that holds
no value for the current transaction. The 64-bit count of ids wrapped without an exception, so after 2^64 transactions
a root transaction or an element of a split took zero and read every empty slot as filled: a merge of two types reported
a default value for the input that did not fire. Ids now start at one and are never zero. The count stops at
long.MaxValue, about 292 years at one id per nanosecond, and a transaction after that throws InvalidOperationException.
It stops rather than wraps because a disconnected derived cell compares ids by size, as the versions of the values it
keeps, and a count that went back to a small id would keep stale values with no error.

Added, for the two language packages: a one-shot listener that gives the outcome of the transaction of its firing, which
ListenOnceAsync and listenOnceAsync now use. It gives the value once that transaction has committed, and the exception
of a transaction that fails after the stream fired, also where the transaction fails before the listener runs. Nothing
changes for any other listener.

Changed: a posted action that throws no longer stops the posted actions behind it, and the transaction that posted them
no longer reads as failed. A throw from one used to discard the transaction that posted it, although everything that
transaction sent had already reached the graph: the actions still queued were dropped and their releases ran with the
other action's exception, and the transaction's recorded outcome flipped from committed to failed. Each posted action
now runs whatever the others do, and the elements of Operational.Split, which go through the same queue, follow the same
rule. When the queue is done, one exception comes out as it is, and several come out together in an AggregateException,
in the order the actions were posted, each followed by any throw from its own release. With BindingScheduler.Immediate,
a bindable value whose refresh was queued behind such an action never refreshed again, which
SodaFlow.Bindable.ObjectModel.Core 5.0.0 fixes on its side as well.

Fixed: a cell with a lazy initial value, a looped cell, the state of AccumLazy or CollectLazy, and the first value of a
bindable no longer keep a value from a transaction that failed after its sample phase. A lazy initial value was forced
in the sample phase, and a transaction can still fail after that, when a lazy initial value throws. The forced value
stayed: a cell started from a value its source never took, and a per-key cell of a collection, which its cache keeps,
showed an item from a snapshot the failure had discarded. Each of them now forgets what the failed transaction gave it
and reads the committed state at the next use.

Fixed: a transaction that fails no longer leaves state behind that breaks the graph after it. A transaction fails when
something throws while it runs: a listener, a function given to an operation such as Map, or a loop that was never
looped. Sending twice in one transaction to a sink that has no combining function fails it too. Several operations keep
state that only the end of a successful transaction reset. A failure left that state set, and from then on:

- A stream that fired in the failed transaction kept the firing. Each listener added after that got it, along with every
  later firing of the stream.
- A cell, whether a sink, a Hold, a Map, or a Lift, kept the update that the failed transaction was about to apply, and
  never updated again. Sample went on giving the value from before the failure, whatever was sent to it afterward.
- Accum, Collect, and Calm stopped committing their state, so each later firing started from the state they had before
  the failure.
- A stream sink, and each operation that combines the firings of one transaction into one, such as Merge or Updates,
  went on treating the failed transaction's value as one it was still combining, and fired nothing more. A sink that had
  been sent to twice threw "Send was called more than once in a transaction" on every send after that.

Each of these now discards what the failed transaction left, and the next transaction starts from what the last
successful one committed. A transaction that succeeds does exactly what it did before.

Not changed: a listener that ran before the throw has already seen the failed transaction's values, and nothing takes
them back.

Fixed: Lift, Apply, SnapshotLatest, and the Merge of two streams of different types no longer use a value from a
transaction that failed. Each kept the value that an input took in a transaction that failed before the inputs were put
together, and the next update of another input used it: a lift of 1 and 10 that saw 100 arrive in a failed transaction
gave 120 at the next update of its other input, not 21, and an apply gave the function from the failed transaction to
every later value until the function cell updated again. A snapshot of the latest values also kept the firing of its own
stream from the failed transaction and sent it at the next update of a cell alone. Each now reads the committed value of
the behavior instead.

Fixed: SwitchB and SwitchC no longer keep a switch that a failed transaction made. A transaction that failed after the
switch moved to a new behavior discarded the outer behavior's update but not the move, so the switched value went on
following a behavior the outer one did not hold: with the outer cell still holding c1, an update of c2 reached the
output and an update of c1 did not. The move now commits with the transaction, as the SwitchS move always did: the new
behavior's value still reaches the output in that transaction, and a failure leaves the old listener in place.

Fixed: a step of the graph that threw could run again in a later transaction. The next time the rank of its node
changed, in any later transaction, the step went back in the queue and ran there, and it could throw again and fail a
transaction that had nothing to do with it. A node's rank changes when it gets a link from a node of higher rank, which
a switch or the close of a loop can make.

The same change removes a wasted step. When a SwitchC or a SwitchB switched to an inner cell of higher rank than its
output, a Map on the switched cell called its function twice, with the same value both times. A listener on the cell
still saw one update, so only a function with side effects could tell.

Fixed: ListenOnce, and the one-shot listener under ListenOnceAsync, could call the handler twice when the stream fired
on another thread. A firing on another thread, just after the transaction that attached the listener released the lock,
ran the handler but could leave the listener attached, and the next firing ran the handler again. Nothing can fire in
that gap now.

Fixed: a long chain of operations could crash the process with a stack overflow. The engine raised the rank of every
node downstream of a new link with a recursive call per node. Closing a loop onto a stream of higher rank does this for
the whole loop, and a loop over a chain of 10,000 maps overflowed the stack, which .NET cannot catch. The walk now keeps
its own stack on the heap and gives each node the same rank as before, and a cycle still throws the same exception. A
loop over 50,000 maps now closes, and a value sent through it arrives.

Fixed: a start hook can now register a start hook. Before, the registration threw "Collection was modified". A hook
registered from inside a hook runs from the next transaction on.

Fixed: work queued from a last action no longer leaks into the next transaction. Before, a step queued there ran at the
start of the next transaction, and a send or a sample was silently dropped. The transaction now fails with an
InvalidOperationException that says so. Nothing in this library's own last actions does this.

Fixed: a send no longer throws NullReferenceException when the cleanup thread releases a merge or a lift that nothing
holds while the send unlinks it. An input of such a stream that fires unlinks it at the end of the transaction, and the
unlink read the list of its links two times while the release set that list to null. The unlink now reads each link
once, and the release no longer clears the links, which the collector removes with the node.

Fixed: a long chain of derived streams or cells, such as a left fold of Map, Lift, or SwitchC, no longer ends the
process with a stack overflow when it disconnects, connects again, or is read. Each of those walks went one call deeper
for each node, so a chain of about 2,000 nodes overflowed the stack on the first send after it was built. The reads
include a lazy sample of a disconnected chain, and a sample of a chain in the transaction that builds it. Each walk now
runs in a loop past a fixed depth, and a chain of 20,000 nodes works on a thread with 256 KB of stack. A read of a
disconnected cell also visits each node once, where layers that share their inputs made it visit every path.

Added: a net8.0 build, beside the net472, net6.0, and netstandard2.0 builds. A project on .NET 8 or later now takes it
in place of the net6.0 build, and a project on .NET 6 or .NET 7 still takes the net6.0 build.

Added: the net8.0 build is marked as compatible with trimming and native AOT, with the metadata IsTrimmable and
IsAotCompatible, so an app that trims only the assemblies so marked, with TrimMode partial, now trims this one too. The
net472, net6.0, and netstandard2.0 builds are not marked, because the SDK has no trim, AOT, or single-file analyzers for
them. A native AOT publish that roots the assembly reports IL3054 on generic expansions that the compiler stopped,
because MaybeInternal<T> nests inside itself with no limit that the compiler can prove, and the code of an expansion
that stopped throws if it runs. A root makes the compiler follow each method of each expansion, and an app does not: the
publish of an app that uses Gate, Calm, Snapshot, Accum, Collect, OrElse, Merge, Hold, Lift, Updates, and Listen
reported none.

Added: each assembly in the package carries its PDB, with Source Link to the commit on GitHub. A debugger can step into
the source with no symbol server, and a stack trace on .NET shows line numbers. The package has a readme, and its
metadata gives the URL of the repository.

5.0.0

Adds StreamExtensionMethodsInternal.DebounceImpl, which each language surface gives as a debounce of a stream. It fires
the last value after a time with no other value, and each firing moves the alarm out. The method takes the clock, a
function that makes an alarm from a cell, a function that arms a deadline, and the value for no deadline. Thus, it holds
no optional type, as FilterSomeImpl does not.

PostImpl takes one more argument, for the packages that reach these internals and for the public Post that SodaFlow and
SodaFlow.FSharp give: the action to run where the posted action does not run or does not complete. A transaction that
fails while it propagates discards each action that Post holds. Code that gives a value to something which waits, and
gives that value from a posted action, had no way to release it, thus the waiting code waited forever.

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

Adds SnapshotLatestImpl, for the SnapshotLatest that SodaFlow and SodaFlow.FSharp give. It samples a behavior when a
stream fires, as SnapshotImpl does. SnapshotImpl gives the value from before the transaction. SnapshotLatestImpl gives
the value at the end of the transaction.

It uses the mechanism of LiftImpl. The stream and the updates of the behavior send into one pulse. A coalesce operation
that ranks above both reads the captured update. Thus, the behavior can update before the output fires. A stream that
fires more than once in a transaction gives one output firing for each, as SnapshotImpl does.

SnapshotLatestImpl takes up to eight behaviors or cells. All of its forms use one private method. Each form gives a
capture for each behavior, a function that reads the captured values, and the function that puts them together. The
captures are StreamInternal.Pulse on the updates of each behavior. The reads are Behavior.Take, which LiftImpl also
uses, and which is internal now and not private.

Adds MergeMaybesImpl, for the Merge of streams of different types that SodaFlow and SodaFlow.FSharp give. It takes two
to eight streams and a function that gets one MaybeInternal for each stream. The mechanism is the one of LiftImpl, with
streams in place of the updates of behaviors. Each stream captures its firing and sends into one pulse. A coalesce
operation that ranks above the pulse makes one output firing from the captured values. This is less expensive than a
merge of mapped streams, and no stream has priority.

LiftImpl takes up to eight behaviors or cells, where it took up to six, and SnapshotImpl takes up to eight, where it
took up to four. They are for the wider Lift and Snapshot that SodaFlow gives. Each new form is the form before it with
one more input.

The name is not MergeImpl. With that name, the F# type inference at the call in mergeOptions2 also uses the MergeImpl
for streams of one type. Thus, mergeOptions2 accepts only two streams of one type. The F# package builds without an
error, and a call with two types fails only in the code that calls it.

StreamInternal.Pulse is new. It connects a stream to a pulse, and it takes the place of the private Behavior.Pulse,
which connected only the updates of a behavior. LiftImpl, SnapshotLatestImpl, and MergeMaybesImpl call it, and give it
the updates of a behavior where the input is a behavior.

BREAKING for the packages that reach these internals: AttachListenerImpl is named AttachListenerInternal. The Impl
suffix here marks a method that a public extension forwards to, and the extension that forwarded to this one is gone
from SodaFlow and SodaFlow.FSharp, so the name follows the one HoldInternal and HoldLazyInternal use for a method with
no public counterpart. Only those two packages called it, and both move with this release.

BREAKING for the packages that reach these internals, though this assembly has no public API of its own to move:
ListenOnceImpl returns IWeakListener, where it returned IStrongListener, and ListenOnceStrongImpl is new and returns
what ListenOnceImpl used to. Internal is not private here - this assembly grants InternalsVisibleTo to the shipping
packages around it - so a SodaFlow or a SodaFlow.FSharp built against 4.x names a method whose return type has changed
and cannot bind to it at run time. Both of those packages carry 5.0.0 as their floor. No other package calls either
method.

The two one-shot listeners are one generic method now rather than two copies of the same thirty lines, which is what the
split would otherwise have created. Nothing about the sequence changed: the listener stops itself at the first value, a
value that the call to listen sends again unlistens early, and the caller gets a listener that does nothing in that
case.

This is the last of the rename that 2.0.0 began. That release swapped ListenImpl to the weak listener and removed
ListenWeakImpl; ListenOnceImpl kept the old meaning until now, and was the one name left where the short form rooted the
stream.

4.0.2

Adds the package icon that nuget.org shows beside this package. No source file changed since 4.0.1.

4.0.1

Grants InternalsVisibleTo to the three collections assemblies:
SodaFlow.Core.Collections, SodaFlow.Collections and SodaFlow.FSharp.Collections.

Required rather than cosmetic, for the reason 2.1.0 was. The CLR checks the friend-assembly attribute on the assembly
that declares the internals, so those three throw MethodAccessException at run time against a 4.0.0 core, even though
they build cleanly from source, where the grants are present. Anything depending on SodaFlow.Collections or
SodaFlow.FSharp.Collections needs this version, and both carry it as their floor.

No other change, public or internal.

4.0.0

BREAKING: internal members are gone or changed shape. Internal is not private here - this assembly grants
InternalsVisibleTo to the shipping packages around it, so what it declares internal is API to them, and removing any of
it is a break they have to be rebuilt against.

Gone: TransactionInternal.IsActiveImpl, its parameterless constructor, Close and the Post overload; the Utilities class
and its Yield; MaybeInternal's NoneType, the None field and the implicit conversion from it; the three Lazy overloads of
LazyExtensionMethodsInternal.LiftImpl; LazyBehavior's LazyInitialValue; TransactionInternal's ActionEntry and its
Entry.IsRemoved. TransactionInternal.Split returns void where it returned UnitInternal, which is a different method to a
compiler and to the runtime.

Added: the NoListener type, and an Equals overload on MaybeInternal taking its own type rather than object.

The public surface is unchanged. Every type this package exposes - Stream, Cell, Behavior, their sinks and loops - has
the same members it had in 3.0.0, so code which only uses the published API needs nothing but the recompile a new major
asks for.

A major rather than a 3.x, and the version is doing real work. Published SodaFlow.FSharp 3.1.0 calls
TransactionInternal.IsActiveImpl and depends on this package as [3.0.0, 4.0.0). Shipped as 3.0.1 or 3.1.0 this would
resolve against that package and fail when the call was made; shipped as 4.0.0 it falls outside the range and NuGet
declines the pairing instead. That is the whole reason the ranges carry an upper bound.

Requires System.ValueTuple 4.6.2, where it required 4.4.0. Nothing here uses it differently: this repository named two
versions of it, one in the shipping projects and one in the test projects, and now names a single version in both. A
consumer does nothing about this; NuGet resolves the higher floor.

3.0.0

BREAKING: FilterMaybeImpl and FilterMaybeInternal are renamed to FilterSomeImpl and FilterSomeInternal, following the
rename in SodaFlow and SodaFlow.FSharp.

These are declared internal, but internal is not private here. This assembly grants InternalsVisibleTo to eight shipping
packages - SodaFlow, SodaFlow.FSharp, SodaFlow.Core.Async, SodaFlow.Async, SodaFlow.FSharp.Async and the three bindable
object model packages - so anything internal is API as far as they are concerned, and renaming one breaks them exactly
as renaming a public member would. A wrapper compiled against the old names throws MissingMethodException against this
version.

That is why this is a major version even though nothing changed for a caller outside those eight.

No one has to remember that. Every package here now declares the range of this one it was built against, bounded at the
next major, so NuGet refuses a pairing that would fail rather than resolving it and leaving the failure until someone
runs the code. SodaFlow and SodaFlow.FSharp ship alongside this release; the async and bindable object model packages
follow with compatibility releases, each of which moves a dependency range and nothing else.

2.1.1

Adds the release notes below. 2.1.0 shipped with the repository-wide notes instead, which described the 2.0.0 listen
rename and said nothing about what 2.1.0 actually changed. No code change since 2.1.0.

2.1.0

Grants InternalsVisibleTo to the three bindable object model assemblies:
SodaFlow.Core.Bindable.ObjectModel, SodaFlow.Bindable.ObjectModel and SodaFlow.FSharp.Bindable.ObjectModel.

Required rather than cosmetic. The CLR checks the friend-assembly attribute on the assembly that declares the internals,
so those three throw MethodAccessException at run time against a 2.0.0 core - even though they build cleanly from
source, where the grants are present. Anything depending on SodaFlow.Bindable.ObjectModel needs this version.

No API change otherwise.

2.0.0

Fixed: Cell.updates is volatile, so its lazily created stream is published safely on weak memory models. It was read
outside the transaction lock with nothing ordering the write, letting a reader observe a partly constructed object on
arm64.

Calm is expressed over CarryState rather than duplicating its state protocol, and a throwing transaction now releases
all five of its queues rather than three.

Breaking for the packages that reach these internals, though no public API moved: ListenImpl kept its name and swapped
from the strong listener to the weak one, and ListenWeakImpl is gone.

---

About this package

The engine: Stream<T>, Cell<T>, Behavior<T>, Transaction, the listener interfaces, and the dependency graph that makes
updates atomic. Language neutral, and not installed directly - take SodaFlow for C# or SodaFlow.FSharp for F#, both of
which bring it with them and expose its operations.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
