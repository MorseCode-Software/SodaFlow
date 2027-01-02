6.2.0

Requires SodaFlow.Core 6.2.0 or later, which ships in the same release, and SodaFlow.Functional 4.x. Stream.Now,
MergeToList, the Split that infers its type argument, SingleSelection, and MultipleSelection.Create call members that
SodaFlow.Core 6.2.0 adds.

Added: SwitchS, SwitchC, and SwitchB take a selector. cell.SwitchC(static vm => vm.BusyCell) gives what cell.Map(static
vm => vm.BusyCell).SwitchC() gives. The three are on Behavior, thus they take a cell and a behavior. The loop analyzer
reads each one as the map and then the switch. (#524)

Added: SwitchS, SwitchC, and SwitchB take a cell or a behavior of sinks, and SwitchB takes a cell of cells. Before, the
compiler gave CS0411 for them. (#524)

Added: Cell.AccumFrom(initialState) starts the accumulation of a state that events of more than one type change. Give
each stream and its function to On, and get the cell from ToCell. Where two or more of the streams fire in one
transaction, each event changes the state, in the order of the calls to On, and the cell updates one time. An Accum over
an OrElse of the streams keeps only one of those events. Cell.AccumFromLazy takes a LazySample as the initial state.
(#526)

Added: Operational.Split(stream) infers the type of the elements, for a stream of each class of collection. Before, a
call had to give the two type arguments, as in Split<int, List<int>>(stream). That form stays, and a stream of a struct
collection, such as ImmutableArray<T>, still needs it. (#538)

Added: Stream.Now(value) gives a stream that fires the value one time, in the transaction of the call. Use it for a
first event, such as the command that loads the data of a view model. It throws InvalidOperationException when no
transaction is open. Cell.Constant(value).Values() gives the same stream in a transaction, and loses the value with no
error outside one. (#539)

Added: Partition gives one stream for each case of a stream of Either, as a tuple. It has a form for two to eight cases.
Each stream is the Choose of its case. (#539)

Added: MergeToList merges a collection of streams, and fires one time in each transaction in which one or more of them
fire, with the list of their values in the order of the streams. OrElse keeps one of those values. The Merge of two to
eight streams with no function also keeps each value, in a tuple that says which stream fired. (#539)

Added: Debounce takes a quiet time directly. Use stream.Debounce(timers, TimeSpan.FromMilliseconds(300)) with a timer
system of DateTime, such as UtcClockTimerSystem, or stream.Debounce(timers, 0.3) with SecondsTimerSystem. The form that
takes a function of the deadline stays, for a deadline that is not a fixed time after the firing. (#553)

Added: Send() with no argument for a StreamSink<Unit>, such as the clicks of a button. (#553)

Added: StreamSink.Create, CellSink.Create, and BehaviorSink.Create make a sink. They do what Stream.CreateSink,
Cell.CreateSink, and Behavior.CreateSink do, which stay. In a project with implicit usings, the name Stream is ambiguous
with System.IO.Stream. The new names are not, thus a file that only makes sinks needs no alias. (#559)

Added: the IDE offers the using fix of SF2001 for a top-level statement also. (#565)

Added: the analyzer has three new rules. SF2002, a warning, finds a Send in a function that runs inside a transaction,
such as a handler of Listen or the function of Map. That call throws at run time, and the IDE has a fix that puts it in
Transaction.Post. SF2003, a warning, finds an async handler of a listener. Nothing waits for such a handler, and an
exception after its first await stops the process. SF2004, a warning, finds an async function for Transaction.Run,
RunVoid, Post, or OnStart, whose transaction ends at the first await. A build that treats warnings as errors can stop on
such code. Two forms that SF2003 and SF2004 report can be correct: a handler that catches each exception, and a function
that sends only before its first await. Suppress the rule there with a pragma and the reason. (#568)

Added: a code fix for the compiler's CS0618 on a member of SodaFlow that a release renamed. It puts in the new name, and
a fix of all renames each use in a document. It covers MatchAsyncVoid of SodaFlow.Functional, which is now
MatchVoidAsync. It also puts in IsRunningCell, ItemsCell, UnorderedFold, and UnorderedFoldByIdentity where a call uses a
name that this release marks obsolete. IsRunningCell updates only when its value changes, and IsRunning updates at each
change of the queue, so a listener of IsRunningCell can run less often than a listener of IsRunning. (#601, #620, #622)

Added: Transaction.Run also takes a block that returns nothing. Before, that call did not compile, and the code had to
call RunVoid. RunVoid does not change. (#618)

Added: SingleSelection<T>, a list and its selection in the graph. SingleSelection.Create(itemsCell,
initialSelection) gives SelectedCell, a Cell<Maybe<T>> that is always an item of the list, or None. When the list
changes and no longer holds the selection, the selection becomes None. A stream of the selections that the graph asks
for, a callback that keeps the selection from going empty, and a comparer are optional. The callback gets a
SelectionFallback<T> with the new list, the list before, the lost selection, and its index. A selection can be built in
a loop block, as for a "next" button that reads the selection. See the page "Lists and their selection". (#639)

Added: MultipleSelection.Create makes a selection of several items of a list, such as the tags of a document in a list
of check boxes. An item that leaves the list leaves the selection in the same transaction. A comparer tells which items
are the same item. (#645)

Added: StreamSink<T>.KeepLatest, a function for StreamSink.Create that keeps the last value where one transaction has
more than one send: StreamSink.Create(StreamSink<int>.KeepLatest). (#560)

Added: Listener.CreateComposite takes a sequence of listeners, as well as a list. The composite reads the sequence one
time, when it is made. (#653)

Changed: the analyzers know UnorderedFold and UnorderedFoldByIdentity as they know Fold and FoldByIdentity. (#519)

Changed: the analyzers know OrderedFold and OrderedFoldByIdentity. (#549)

Changed: the analyzers know CountCell and TryGetValue. (#558)

Changed: SF2001 finds a listener that Transaction.Run gives back and the code drops, as in Transaction.Run(() =>
s.Listen(handler));. It also finds a new DisposableGroup that takes a listener or a status and that nothing holds. A
build that treats warnings as errors can stop on such code, which loses its listener at a garbage collection. SF2001
does not report Transaction.Run(() => group.Add(status)) or Transaction.Run(() => this.status = ...), where the group or
the field holds the status. (#564)

Changed: a C# compiler older than that of the .NET 8 SDK or Visual Studio 2022 17.8 does not get the analyzer of the
package. Before, it gave warning CS9057. An IDE opens the page of a rule from the id of its report. (#567)

Changed: the analyzers know Set, SetContents, FromSets, and FromContents. (#570)

Changed: the analyzers treat SodaFlow.Testing and SodaFlow.FSharp.Testing as assemblies of the library. (#574)

Changed: the analyzers know IsRunningCell and ItemsCell as they know IsRunning and Items. (#598)

Changed: the loop analyzer does not report SF1002 for a loop that goes through ResultsStream, ErrorsStream, or
ProgressStream of a MapAsync pipeline. (#622, #625)

Changed: the loop analyzer knows that a sink with StreamSink<T>.KeepLatest fires the last of two sends. (#560)

Fixed: when the token given to ListenOnceAsync(token) canceled the wait, the task ended as canceled, but its
OperationCanceledException did not carry that token. A caller that recognizes its own cancellation with catch
(OperationCanceledException e) when (e.CancellationToken == token) did not match. The exception now carries the caller's
token. A wait with a token that can cancel also allocates about 110 bytes less. (#541)

Fixed: the two fixes of SF2001 in an IDE are correct in four more cases. The field fix keeps the @ of a name that is a
keyword. It does not give the new field a name that the class already has. The IDE does not offer it in a loop that is
made with goto. The IDE offers the using fix only where code follows the call in its block, and not where a goto jumps
over the new declaration. (#563)

Fixed: the loop analyzer does not become slow for code that makes many objects from each other in a loop block or a
ForwardReference, as a view model that is composed by hand does. Before, a block of 16 such objects could add 40 seconds
to a build. (#566)

Obsolete: CellStreamSink<T>, Cell.CreateStreamSink, and AsStreamSink. They do what they did, and the compiler gives
warning CS0618. Use a StreamSink<T>: StreamSink.Create(StreamSink<T>.KeepLatest) keeps the last value of a transaction,
as Cell.CreateStreamSink<T>() does. A build with warnings as errors must change. The next major version removes them.
(#560)

Obsolete: the two constructors of SystemClockTimerSystem that take no clock. They read DateTime.Now, which moves by an
hour at a change of daylight saving time, thus a wait across that change is an hour wrong. Use UtcClockTimerSystem for a
wait or a deadline. For local time, give the clock: now: () => DateTime.Now. They do what they did, and the compiler
gives warning CS0618. The next major version removes them. (#586)

6.1.2

Requires SodaFlow.Core 6.1.2 or later, which ships in the same release, and SodaFlow.Functional 4.x.

Fixed, a regression in 6.1.1: a Cell.Loop, Behavior.Loop, or ForwardReference block that samples its loop too early
gives its exception again where the block runs in the function of an operator or in a handler of Listen. On 6.1.1, Send
did not throw, and the operator or the handler got no value after that. The notes of SodaFlow.Core 6.1.2 have the rest.

Fixed: the analyzer reported SF2001, "Nothing holds the status that 'Add' returns", for code such as
this.disposables.Add(status), where disposables is a DisposableGroup and status comes from MapAsync or ListenAsync. The
same happened for this.disposables.Add(source.ListenAsync(...)). The group holds the status, so the warning was wrong,
and it stopped a build that treats warnings as errors. Sample of a cell that holds a status got the same false warning.
The analyzer no longer reports a library method that gives back a value that the call passed in. Transaction.Run still
gets the warning when nothing keeps its result, also where its function stored the status, as in
Transaction.Run(() => group.Add(source.ListenAsync(...))). To add a status to a group in a transaction, use
Transaction.RunVoid(() => group.Add(...)), which gets no warning.

6.1.1

Requires SodaFlow.Core 6.1.1 or later, which ships in the same release, and SodaFlow.Functional 4.x.

A build can now get loop analyzer warnings that 6.1.0 did not give. Each new warning is correct: it reports a read or
a dependency cycle that throws at run time.

Fixed: the loop analyzer no longer reports SF1002, a dependency cycle, for OrElseStreams or MergeStreams on a cell in a
loop whose selector gives streams from outside that loop. A row whose stream changes the list of rows is an example. A
new list takes effect when its transaction commits, so there is no cycle, and the code ran correctly.

Fixed: the loop analyzer now reports SF1002 when the selector of OrElseStreams or MergeStreams gives a stream of the
loop that the result closes. That is a cycle, and the code throws DependencyCycleException when it runs. Before, there
was no warning. A build with warnings as errors can stop at such code.

Fixed: after a loop that keeps a lambda, a query, or an object with a list of functions of its own, the loop analyzer
reported SF1003 (info) in place of SF1004 or SF1005. An example is a foreach that runs
rows.Add(new RowViewModel(name, count, () => removes.Send(name))). The analyzer made the lambda again at each read of
the loop, so each read looked new, and it read the loop up to a thousand times. That used up its budget of 512 bodies
for the block. Each later call of your own code then got SF1003, so a constructor after the loop that samples the
looped cell had no warning and threw at run time. The analyzer now counts each lambda, query, and position in a list
one time. It reads such a loop once or twice, and reports SF1004 there.

Fixed: a constructor that makes an object of its own type, such as a folder view model that makes one for each child
folder, could make the loop analyzer throw KeyNotFoundException. The build then got warning AD0001, which fails a build
that treats warnings as errors. Where it did not throw, the analyzer read the constructor again at each level down to
its depth limit, which cost time and memory. The analyzer already stopped a method that calls itself at the second call
that gets the same kind of values, and it now does the same for a constructor. It reports SF1003 at that call, as it
does for a method.

Fixed: the loop analyzer could throw KeyNotFoundException, and the build then got warning AD0001, when code that runs in
a loop calls back into that loop. One example is two constructors that make each other, such as a folder view model that
makes a file view model for each file, where a file makes a folder for each child. Another is a lambda in a local that
calls itself for each child. 6.0.0 and 6.1.0 also throw for a constructor that makes its own type in two loops. The
analyzer now stops at a call into code that has a loop that it is still reading, and reports SF1003 (info) there, as it
does at its depth limit. A read of the looped cell after such code still gets SF1004.

Fixed: the loop analyzer took time and memory that grew about sevenfold with each object in a block that builds objects
from the objects before them, such as ten view models that each get the looped cell and the three made before. It
copied a state that two objects share once for each path to it. In our measurement, ten such objects took 39 seconds and
allocated 16 GB. It now copies each shared state once: ten objects take under a second and about 100 MB, and twelve take
about 4 seconds and 850 MB.

Fixed, by SodaFlow.Core 6.1.1: ListenOnceAsync on the stream of ITimerSystem.At, or on a Debounce, completes when a
garbage collection runs before the alarm. On 6.1.0, its Task never completed.

Corrected: the documentation of OrElse on a collection of streams said that it drops the value of the earlier stream
when two fire in one transaction. It gives the value of the earliest stream, as it always did, and drops the others.

6.1.0

Requires SodaFlow.Core 6.1.0 or later and SodaFlow.Functional 4.x, which ship in the same release. Widen, OrElseStreams,
MergeStreams, and ListenOn call code that SodaFlow.Core 6.1.0 adds.

New: Widen gives a cell, a stream, or a behavior as one of a base type of its values. It is the covariant upcast. For
example, cell.Widen<IReadOnlyList<IRow>>() on a Cell<List<Row>> gives a Cell<IReadOnlyList<IRow>>. It replaces a Map
whose function only converts a value to its base type, and the compiler checks that the type is a base type. It works
only for values of a reference type, because .NET has covariance only for those. To a base type, it is a map, so it
costs what a map costs. To the type itself, it gives the same object and costs nothing. A null argument throws
ArgumentNullException. The loop analyzers read Widen as they read a map: a read of Widen of a placeholder before the loop
closes is SF1001, and a loop closed with one is SF1002.

New: OrElseStreams and MergeStreams merge one stream from each item of the collection that a cell holds.
items.OrElseStreams(selector) gives what items.Map(list => list.Select(selector).OrElse()).SwitchS() gives: the first
firing of each transaction, from the earliest item that fires. items.MergeStreams(selector) gives each firing of the
transaction in one IReadOnlyCollection, as the switch of a Merge with a concatenation gives. That switch builds a new
merge at each new collection, with one link per item, and drops each link of the old one. These keep the link of each
stream that stays and link only the streams that came. Thus, one row that comes, leaves, or moves in a page of a
thousand rows costs a few links, not a thousand. On .NET 10 at a thousand rows, a row that leaves or arrives allocates
8.0 KB with either method. The switch of an OrElse allocates 295 KB, and the switch of a Merge 622 KB. The build of
OrElseStreams allocates 308 KB, about a tenth more than its idiom, and the build of MergeStreams half of what its idiom
allocates. On .NET Framework 4.7.2, the build allocates 432 KB, 55 percent more than the switch of an OrElse. A new
collection takes effect at the commit of its transaction, as in the switch. The collection that MergeStreams sends is
read-only, and is not an array, because each listener gets the same one. OrElseStreams takes an ICell<IReadOnlyList<T>>
and MergeStreams an ICell<IReadOnlyCollection<T>>, so a cell of List<T>, ImmutableList<T>, or HashSet<T> binds with no
map. A cell of a struct, such as ImmutableArray<T>, does not bind, because variance does not apply to a value type.

New: ListenOn, for a Stream and a Cell, runs the handler outside the transaction lock. It takes a post function, such as
the Post of a dispatcher, and calls it inside the transaction with each value; the handler runs wherever that queue runs
it. Use it for a handler that has to wait for another thread, such as one that must run on the UI thread: a Listen
handler runs inside the transaction, which holds a lock for the whole process, so that wait deadlocks with any
transaction the other thread opens. Because the post function is called inside the transaction, the queue gets the
values in transaction order, even from several threads. It is called only when the transaction commits, so a value from
a transaction that fails never reaches the queue. A post function that throws does not undo the transaction, which has
committed: the other listeners and the posted actions still run, and then the exception reaches the code that ended the
transaction. A value still queued when the listener is disposed does not reach the handler. The analyzer's rule SF2001
reports a ListenOn whose listener nothing holds, as it does for Listen.

New: the loop analyzer reads the Dispose of a DisposableGroup, from SodaFlow.Bindable.ObjectModel.Core 5.1.0, as a
Dispose of each object that Add gave the group. Thus, a bindable action in the group whose enablement reads the
placeholder gets SF1001 at a Dispose of the group in the block, also at the end of a using. For an object of your own
type in the group, the analyzer reads its Dispose there. A Dispose of the group after the loop closes gets no report,
and neither does an object whose Dispose reads no cell. A group that the analyzer cannot follow, such as one from a
parameter, gets no report.

Changed: code that gives a null argument to one of these calls ran on 6.0.0, and now gets ArgumentNullException at
the call: Merge with a null function when the two streams never fire in the same transaction, a stream sink with a null
coalesce and at most one send in each transaction, Transaction.Post with a null onFailure when the action completes, a
SecondsTimerSystem with a null handleException when no callback throws, AsStream and AsCell of a null sink, which gave
null, and Listener.Append with a null listener, which skipped it. Each public member now throws ArgumentNullException at
the call when a reference argument that must not be null is null, and the exception names that argument. A member that
threw NullReferenceException from inside SodaFlow throws ArgumentNullException instead. A member that kept the null and
failed later, often at the first firing, now fails at the call. One such failure lasted past one transaction: after
Transaction.OnStart(null), each later transaction in the process threw. Code that gives no null argument runs as before.
A value of a type parameter, such as the value of Send or the initial value of Hold, can still be null.

Changed: code that gives a list with a null element to Listener.CreateComposite, or a list whose only element is null to
OrElse or Merge of a list of streams, ran on 6.0.0, and now gets ArgumentException at the call. On 6.0.0, the composite
kept the null and skipped it when disposed, and OrElse and Merge gave null. Code that gives a list with a null element
to the list forms of Lift for cells and behaviors, or a longer such list to OrElse or Merge, got NullReferenceException
from inside SodaFlow, and now gets ArgumentException at the call. The exception names the argument and the index of the
null. A list that is a sequence and not a collection is still read once.

Changed: code that changes its list after a call to Listener.CreateComposite now sees no effect from the change, as the
documentation of CreateComposite says. On 6.0.0, the composite read the list when disposed. Thus, it stopped a listener
that was added to the list after the call, and it did not stop a listener that was replaced by null.

Changed: StreamLooper<T>, CellLooper<T>, and BehaviorLooper<T>, which Stream.Loop, Cell.Loop, and Behavior.Loop return,
are readonly structs, because none of them holds state. Code that keeps one in a readonly field or gives it as an in
parameter now calls it with no defensive copy. Code that uses one compiles and runs as before.

Changed: rule SF2001 also reports a call to MapAsync or ListenAsync of SodaFlow.Async whose status nothing holds, in
the forms that it reports for Listen: a statement of the call alone, a discard, or a local that no later code reads.
The status holds the pipeline, and when nothing holds the status, a garbage collection stops the pipeline with no
message. A status of which the code keeps only IsRunning or Items is held, because each of those holds the pipeline.
The two code fixes keep the status in a field or hold it with a using declaration. The field fix is not offered in a
generic method when the type of the status names a type parameter of the method, such as AsyncListenStatus<T>, because
a field cannot name that type parameter. The rule finds a pipeline by the type of the result, so it also reports a call
from C# to a function of SodaFlow.FSharp.Async.

Changed: the loop analyzer knows ListenAsync, new in SodaFlow.Async 6.1.0, as it knows MapAsync. Its handler runs after
the call, so a read in the handler is not a read in the loop block, and its status and its cancelMatchingComparer are
read as those of MapAsync are.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

Fixed: the notes of 6.0.0 say that ExcludeAssets="analyzers" on the reference removes the analyzer. It does not, because
the .NET SDK still gives the analyzer to the compiler. To silence a rule, add its id to NoWarn, or set its severity in
.editorconfig. To remove the analyzer, for example from a project on a compiler that gives warning CS9057, use the
target that https://morsecode-software.github.io/SodaFlow/docs/loops.html#the-loop-analyzer gives.

Fixed: rule SF1004 now reports a partial constructor of C# 14 whose body samples a looped cell that the constructor
gets. The analyzer read the part of the constructor that has no body, so it reported nothing, and the sample threw at
run time. A partial constructor that does not sample gets no report.

Fixed: rule SF1004 now reports an instance compound assignment operator of C# 14, such as void operator +=(Cell<int> c),
that samples a looped cell that it gets. Rule SF1005 now reports an instance ++ or -- operator of C# 14 that samples a
member built from a looped value. The analyzer gave the left operand to the operator as its argument and lost the right
operand, so it reported nothing, and the sample threw at run time.

Fixed: the code fix "Keep the listener in a field" for rule SF2001 is no longer offered for a call in the body of a
loop, or in a lambda, an anonymous method, or a local function. That code can run more than once, and each run wrote the
same field. The field kept only the last listener, so the earlier ones were still dropped, and the warning went away.
The fix "Hold the listener to the end of the block with 'using'" is still offered there, and the same applies to the
status of MapAsync and ListenAsync.

Fixed: the loop analyzer no longer stops the build with "Stack overflow", and no longer takes seconds or minutes for
one method, on a loop in a loop block that builds a chain of objects. In such a chain, each new object holds the object
before it, as in head = new Node { C = l, Next = head }. Each read of the loop made the chain one level deeper, so the
analyzer did not find an end. The analyzer now keeps eight levels of objects in objects, and one summary of the levels
below them. A read of a looped cell in a deeper level still gets its report.

Fixed: the loop analyzer no longer runs without end, or stops the build with "Stack overflow", on a loop in a loop
block that puts the object of each turn into a cell or a stream that the object of the next turn holds, as in
previous = Cell.Constant<Row?>(new Row(previous, total)). It also no longer takes seconds or minutes on a loop that
puts the object of each turn into several members of the next object, as in t = new Tree { A = t, B = t, C = l }.
What the analyzer knows about such a loop grew at each turn that it read, and it read the loop again until that
stopped growing. It now stops reading such a loop at a limit, and keeps what it found in the turns that it read. A read
of a looped cell that those turns make still gets its report. A read that only a later turn makes can get no report.

Fixed: a cell that a failed transaction built with HoldLazy, AccumLazy, CollectLazy, ConstantLazy, or a cell loop now
starts from the value at the build, as a cell built with Hold from Sample does, and not from the value at its first
read after the failure. This comes from SodaFlow.Core 6.1.0, whose notes describe it, including the exception of a
sample whose read throws after the failure. The documentation of SampleLazy and LazySample no longer says that a
transaction that fails forgets the value of a lazy sample.

6.0.0

Requires SodaFlow.Core 6.x and SodaFlow.Functional 4.x, which ship in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: SampleLazy returns a LazySample<T>, and HoldLazy, AccumLazy, CollectLazy, and ConstantLazy take one, where
each used a Lazy<T>. Only SodaFlow reads a LazySample, which is what lets a transaction that fails forget its value; the
core notes say why. New: LazySample.Defer makes one from a function, Map transforms one, and Lift combines two to
eight. A function given to any of them can run again after a failed transaction, so it must be pure and must not send.

BREAKING: ListenStrong and ListenOnceStrong are removed, and Listen and ListenOnce return an IListener, which is now an
IDisposable. IStrongListener and IWeakListener are gone, and so are Listener.EmptyWeak, EmptyStrong,
CreateWeakComposite, CreateStrongComposite, AppendWeak, and AppendStrong: use Listener.Empty, CreateComposite, and
Append. A handler runs while the caller holds its listener, and stops when the garbage collector removes a listener that
no caller holds. A strong listener that a caller dropped continued for as long as a source of its stream lived, and
nothing could stop it after that. Each call to a removed member stops compiling, which marks the places to change. Keep
the listener there, in a field or in a using statement. A call that changes to Listen and discards the result compiles,
and its handler stops at a garbage collection with no message. ListenOnceAsync does not change: an await has no place to
keep a listener, so the sources of the stream hold the wait, and the core notes say what that fixes.

BREAKING: the listener surface is smaller. IListener has no member of its own. Its Unlisten is gone, because Dispose
does the same thing. Thus, a call to Unlisten changes to Dispose. GetListenerWithWeakReference is gone from it and
from the extension methods of MutableListener, and IListenerWithWeakReference is internal. MutableListener and
MutableListenerExtensionMethods are internal, and Cleanup and CleanupExtensionMethods are removed; the core notes say
why. A type of yours that implements IListener deletes its GetListenerWithWeakReference, and renames its Unlisten to
Dispose.

BREAKING: Stream.CreateLoop, Cell.CreateLoop, and Behavior.CreateLoop are removed, with the StreamLoop<T>, CellLoop<T>,
and BehaviorLoop<T> they returned. Write a loop with Stream.Loop<T>(), Cell.Loop<T>(), or Behavior.Loop<T>() and
WithoutCaptures or WithCaptures, or with ForwardReference when an object refers to itself. The explicit form needed a
later statement to close the loop, and four mistakes failed only at run time: making it outside a transaction, never
closing it, closing it twice, and closing it in a different transaction. The block form cannot make any of them. A loop
whose parts seem to need separating still fits: blocks nest, and a recursive function can open one block for each loop
when the number of loops is known only at run time. Nothing in this repository used the explicit form outside its own
tests.

BREAKING: Cell<T> derives from Behavior<T>, so a cell goes wherever a behavior is expected without AsBehavior, and the
Behavior extension methods take it. Where a cell method and a behavior method share a name, the cell's still wins for a
cell, and this repository's tests of the public API compile without a change. A Lift or Snapshot that mixes cells and
behaviors now compiles and gives a behavior. AsBehavior on a cell stays, as an upcast. Code that tests for Behavior<T>
and handles a cell differently has to test for Cell<T> first.

BREAKING: ITimerSystem<T> is IDisposable, ITimerSystemImplementation<T> has a Stop, and Transaction.OnStart returns
the registration of the action as an IDisposable. A timer system's constructor installs a hook that runs at the start
of every transaction in the process, and a real clock starts a thread; before this release nothing could remove
either, so each timer system made, for example one per test, taxed every later transaction for the life of the
process. Disposing the timer system removes the hook and ends the thread, and after that Time does not move and no
alarm fires. A custom ITimerSystemImplementation<T> needs a Stop, which can be empty for a clock a test moves by hand.
A caller of OnStart can ignore the registration as before, or dispose it to remove the action.

BREAKING: ITimer is ITimerHandle, so that a default project, whose implicit usings import System.Threading, does not
meet the ITimer of .NET 8 (CS0104). A clock that implements ITimerSystemImplementation<T> renames the return type of
SetTimer, in the same change as its Stop. A clock derived from TimerSystemImplementationBase<T> changes only where it
names the handle, and a caller that only uses ITimerSystem<T> never sees the type.

BREAKING: Time updates when the clock moves and holds its value otherwise. The hook that runs at the start of each
transaction sent the clock's reading to Time every time, so a listener on Operational.Updates(timers.Time) ran once per
transaction in the process, with the value Time already held whenever the clock had not moved, which a clock a test
moves by hand never does between transactions. The hook now sends only a reading that differs from the last one, and an
alarm's event at the time Time holds sends nothing either. That is what a behavior's updates mean everywhere else in the
library. A listener on the updates of Time fires fewer times, which is the breaking part; a sample of Time, which is how
a behavior is meant to be read, sees no change, and neither does At. Measured in the scratch harness on .NET 10 with the
JIT fully optimizing from the start, an empty transaction with a timer system alive and one listener on the updates,
before and after: a clock that does not move 513 to 71 ns and 936 to 160 bytes; with four listeners 1,209 to 71 ns and
1,848 to 160 bytes. A clock whose reading differs at every transaction, which on this machine both DateTime.UtcNow and
the stopwatch of SecondsTimerSystem do, is within noise, since the compare costs about one nanosecond.

BREAKING: a stopped TimerSystemImplementationBase<T> throws ObjectDisposedException from SetTimer, and so At on a
disposed timer system throws it from the transaction that gives the alarm a time, whether that is the construction
or a later send. Before, the timer was accepted and never fired, and the caller held a handle for an alarm that
could not come. A cell with no time sets nothing and passes as before. A custom ITimerSystemImplementation<T>
should do the same after its Stop.

BREAKING: TimerSystemImplementationBase<T> constrains T to IComparable<T>, where it constrained it to the non-generic
IComparable. TimerSystem<T> and ITimerSystem<T> already required the generic interface, and the F# package uses
comparison, so the three now agree; double and DateTime implement both, and only a time type that implements the
non-generic interface alone stops compiling. The old constraint made every comparison in the base's sorted set go
through CompareTo(object), which boxed a time at each add, cancel, and fire. Measured in a new benchmark,
TimerSchedulingBenchmarks, with 1,000 timers waiting: setting a timer and canceling it took 345 ns and 648 bytes on
.NET 10 and takes 269 ns and 96 bytes, the 96 bytes being the timer itself; setting one and firing it took 350 ns and
600 bytes and takes 313 ns and 96 bytes. On .NET Framework 4.7.2 the same arms go from 571 ns to 496 ns and from
762 ns to 708 ns.

BREAKING: a throw from the body of Transaction.Run or Transaction.RunVoid fails the transaction that the call opened, so
the sends made before the throw are discarded. Before, they committed: a cell sink sent 5 in the body and then a throw
held 5; now it keeps its value from before the call. Code that relied on that has to send before the code that can
throw, in a transaction of its own.

BREAKING: the parameters of the C# wrapper are words, where they were the single letters that came from Sodium. A
call that names an argument must use the new name. A call that passes its arguments by position does not change. A
stream, cell, or behavior is stream, cell, or behavior, a sink is streamSink, cellSink, or behaviorSink, and a looped
value is streamLoop, cellLoop, or behaviorLoop. A second or a numbered one keeps its number: stream2, cell1 to
cell8, and behavior1 to behavior8. A list of them is streams, cells, or behaviors. The value of Send is value, the
deadline of At is deadline, and the function of Apply is functionCell or functionBehavior. The f of a function and the
names that were already words do not change. Thus, total.Lift(c2: rate, f: ...) is now total.Lift(cell2: rate, f: ...),
and sink.Send(a: 3) is now sink.Send(value: 3).

Added: a Roslyn analyzer, inside this package under analyzers/dotnet/cs, that reports a read of a looped cell or
behavior before its loop closes, a loop closed with a value linked to its own placeholder, and the other shapes that
throw at run time; rules SF1001 to SF1007, all warnings but two infos: the escape to unknown code, and a read in a run
of timers or a Dispose that a method of yours makes only under a condition that the analyzer cannot decide. It reads the
block and the code of your own project that the block calls. A C# project that references SodaFlow runs it with no step
of its own, and ExcludeAssets="analyzers" on the reference removes it. It needs the C# compiler of the .NET 8 SDK or
of Visual Studio 2022 17.8, or a later one. An earlier compiler does not run it and gives warning CS9057, which fails a
build that treats warnings as errors, so a project on such a compiler removes the analyzer as above. F# is not covered,
because a Roslyn analyzer runs in the C# compiler only. The loops page describes the rules, the mark that silences the
escape, and the common cases that the analyzer does not report.

Added: rule SF2001 in the same analyzer, a warning. It reports a call to Listen or ListenOnce whose listener nothing
holds: a statement of the call alone, a discard, or a local that no later code reads. Such a listener stops at a garbage
collection, with no message. A local that later code reads, a field, a return value, an argument, and a local that a
lambda captures count as held. So does a using declaration, to the end of its block. The rule does not see an object,
a list, or a lambda that nothing holds. The lifetimes page describes it.

Added: two code fixes for SF2001, in the IDE. One keeps the listener in a new private field, so that it lives as long
as its owner. The IDE offers it in an instance member of a class or a record class. The other makes a using declaration
of the listener, so that it lives to the end of its block. The IDE offers it for a statement in a block, in C# 8 or
later. The fixes are in the assembly SodaFlow.Analyzers.CodeFixes, next to the analyzer in the package.

Added: AsCell on a plain Cell<T>, AsBehavior on a plain Behavior<T>, and AsStream on a plain Stream<T>. Each returns
its receiver. In a loop block they mark a value derived from the placeholder, at the argument where it leaves for code
the analyzer cannot see into, as one that no callee reads before the loop closes.

Added: a constructor on SecondsTimerSystem, SystemClockTimerSystem, and UtcClockTimerSystem that takes a TimeSpan
resolution. The clock rounds every reading down to a multiple of it, in the ticks of its stopwatch for the seconds clock
and in the ticks of a DateTime for the calendar clocks, so a reading inside the step of the last one leaves Time as it
is and the transaction skips the update and its listeners. An alarm fires in the first transaction whose rounded reading
reaches it, up to one resolution late, and At still fires with the alarm's own time. A resolution of zero, which the
constructors without one use, reads the clock as it is and does no arithmetic; a negative one throws
ArgumentOutOfRangeException. A real clock moves between any two transactions, so without a resolution the change above
saves it nothing, and with one millisecond every transaction after the first in a millisecond skips the send. Measured
in two new benchmarks, ClockReadBenchmarks and ClockResolutionBenchmarks: the rounding costs about 3 ns on a read of
DateTime.UtcNow on both frameworks, 17.5 to 20.5 ns on .NET 10 and 48.6 to 52.3 ns on .NET Framework 4.7.2, and nothing
on a read of the stopwatch, 20.7 to 18.3 ns and 23.5 to 24.2 ns, which reads the ticks it rounds rather than converting
them twice; an empty transaction with the clock alive and one listener on the updates of Time goes from 398 to 95 ns and
936 to 160 bytes on .NET 10 for either clock, and from 777 to 162 ns for the stopwatch on .NET Framework. On .NET
Framework DateTime.UtcNow moves in steps of about a millisecond on its own, so the system clock there already skips most
sends without a resolution, 177 ns and 161 bytes.

Added: UtcClockTimerSystem, a timer system over DateTime.UtcNow, and a constructor on SystemClockTimerSystem that takes
the clock as a Func<DateTime>; the existing constructor still reads DateTime.Now. SystemClockTimerSystem counts in local
time, which moves with the machine's clock: a timer set five minutes ahead across the autumn daylight saving change
waited sixty-five, one set across the spring change fired an hour early, and Time stepped back an hour. UTC does not
move, so a wait or a deadline belongs on the UTC one, and the local one is for a time a screen shows.

The timer system's hook also allocates nothing in a transaction with no alarm due while the clock has not moved, where
before it allocated a list and an enumerator on every transaction in the process, and it no longer takes the
implementation's lock when no timer is set. A clock that moved makes the hook send the new time, and that send
allocates. With the cheaper send in SodaFlow.Core 6.0.0, an empty transaction with a SecondsTimerSystem alive measures
350 to 296 ns and 1157 to 880 bytes on .NET 10. What remains is mostly the committed send that moves Time, which every
behavior derived from it depends on.

The timer system, the scheduling behind TimerSystemImplementationBase<T>, and the clocks now live in SodaFlow.Core, and
the F# package builds on the same code instead of a copy of its own. No public signature changes and no behavior
changes.

Transaction.RunVoid no longer wraps its action in a closure and a delegate of its own. With SodaFlow.Core 6.0.0, an
empty RunVoid from outside a transaction measures 55 ns and 288 bytes to 36 ns and 112 bytes on .NET 10, and one
inside an open transaction 27 ns and 176 bytes to 6 ns and nothing; the core notes have the rest.

Operational.Defer and Operational.Split allocate less with SodaFlow.Core 6.0.0, which keeps the splits of a transaction
in a list where it kept a dictionary. On .NET 10 a defer measures 1,376 bytes to 1,208, and a defer from each of 8 split
elements 8,720 to 7,208; the core notes have the rest.

Changed: FilterSome and Choose allocate 96 bytes less per firing. They gave SodaFlow.Core a match delegate, and each
firing built a closure and a delegate to send the value, even for a firing with no value. They now go through one node
of SodaFlow.Core that reads the Maybe<T> with no callback, so a FilterSome or a Choose allocates per send what a Filter
or a Map of the same shape allocates. Measured in StreamSendBenchmarks on .NET 10: a send through a FilterSome 464 to
368 bytes, and a send through a Choose that gives a value for half of its inputs 424 to 328 bytes; .NET Framework 4.7.2
reports 466 to 370 and 426 to 329, 96 and 97 bytes less, and the time does not change measurably on either. They no
longer call MatchSome, which also stopped allocating in SodaFlow.Functional 4.0.0; the Functional notes have that
measurement.

With SodaFlow.Core 6.0.0, a derived stream or cell that nothing observes disconnects from its inputs, so a send no
longer reaches it, and a sample computes its value from its inputs when asked. The function given to Map, Lift, or a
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
- Lift, Apply, SnapshotLatest, and the Merge of two streams of different types no longer use a value that an input
  sent in a transaction that failed. Before, the next update of another input combined it with the uncommitted value,
  and the result was wrong until the first input updated again.
- SwitchB and SwitchC no longer keep a switch that a failed transaction made. Before, the output went on following the
  behavior the transaction had switched to, although the outer cell still held the one from before the failure.
- Updates() of a SwitchC, and Operational.Updates of a SwitchB, no longer fire for the initial value of the switch in
  the transaction that builds it. Before, a listener in that transaction got the current value of the selected cell or
  behavior, as no other cell's updates do. Values() still gives the initial value.
- ListenOnce no longer calls the handler twice when the stream fires on another thread at the moment the listener is
  attached.
- A step of the graph that threw in a failed transaction no longer runs again in a later one. The same fix stops a
  map of a cell from SwitchC or SwitchB from running its function a wasted second time when the switch moves to an inner
  cell of higher rank than its output.
- A long chain of operations no longer crashes the process with a stack overflow when a link raises the rank of every
  node in it, as closing a loop over a chain of 10,000 maps did.
- A posted action that throws delivers none of its sends.
- A posted action that throws no longer stops the posted actions behind it. When more than one throws, the exceptions
  come out together in one AggregateException.
- A listener disposed during a transaction no longer gets the firing that the transaction had already queued for it.
- A posted action, or an element of Operational.Split, whose transaction fails no longer leaves behind what it deferred.
  The actions it posted do not run, the release of each one does, and the values it sent through Defer or Split do not
  arrive.
- The release that Transaction.Post takes runs after the transaction lock is free, with no transaction open, so a send
  or a Post from it opens a transaction of its own and arrives; before, a send from it went nowhere. Its place among the
  other posted actions of that transaction is not fixed, a transaction on another thread can run before it, and the core
  notes say which order of the exceptions holds.
- A release of Transaction.Post that posts again on each failure makes a chain with a limit: at 32 levels on one
  thread, the Post throws DeferredChainLimitException at once and runs neither its action nor its release. The core
  notes have the details.
- A chain of deferred work that has no end throws DeferredChainLimitException, where before the call that started it
  never returned. A value that finds its way back to its own source through Operational.Defer, Operational.Split, or a
  posted action that posts again made a new transaction for every lap, forever. The chain is cut when it is 100,000
  laps deep, and the laps before that have committed. The core notes have the rest.

NuGet resolves the lowest version a range allows, so a fresh install of SodaFlow 5.0.1, the release before this one,
goes on resolving SodaFlow.Core 5.0.0. Its range also stops below SodaFlow.Core 6.0.0, so the fixes reach a consumer
of this package only through this release.

Changed: ListenOnceAsync is now built on the one-shot listener of the core, so it gets the same fix. It used to carry its own copy of
that logic, with the same gap. The task still completed only once, but the listener could stay attached until the
stream fired again.

Fixed: ListenOnceAsync with a CancellationToken that can be canceled now removes its registration from the token when
the task completes. Before, each call left a registration behind until the token was canceled or collected, so a
long-lived token gathered one per call. The task, its result, and what happens on cancellation are unchanged.

Fixed: ListenOnceAsync no longer gives a value from a transaction that failed. Its listener completed the task as soon
as the stream fired, inside the transaction. When something later in that transaction threw, the task already held a
value that no stream committed, and the listener was spent, so the next firing did not reach it. The task now gets the
value when the transaction commits, so a listener that runs later in the same transaction finds it still incomplete.
When the stream fires in a transaction that then fails, the task fails with the exception of that transaction. That
holds whether the failure comes after the listener ran, as when a second listener throws or the first value of a cell
built in the same transaction throws, or before it ran, as when an operator below the stream or an earlier listener
throws. A transaction that fails before the stream fires gives the stream no firing, as before: the task waits, and the
next firing completes it. A throw from the body of the transaction and a throw from an operator above the stream are of
that kind. A cancellation that arrives in the transaction of the firing, before it commits, cancels the task.

Changed: Choose builds one node instead of a map followed by a filter. It fires the same values in the same transactions
and costs about half as much to build.

Fixed: TimerSystem could send its Time behavior backward. Timers fire on more than one thread, the implementation's
own and any thread whose transaction start runs the timers that are due, and each one queues its event after it lets
go of the implementation's lock. The events then reached a first-in, first-out queue out of order, so alarms at 10 and
11 could arrive as 11 then 10, with Time sent 11 then 10. And a transaction that started between a timer's removal and
its event sent the current time first, so the event, for an earlier time, then sent Time back. Events are now taken in
order of time, and an event that arrives after a later Time was sent still fires its alarm, with its own time and in
its own transaction, but leaves Time where it is. This holds for any implementation, including one you write.

Not changed: Time still follows the clock. If the clock itself goes back, as DateTime.Now does when daylight saving
time ends, Time goes back with it, as before.

Fixed: a transaction that fails no longer moves an alarm. When the cell given to At changes, At cancels the timer of the
old deadline and sets one for the new deadline, and it did both while the transaction was still open. If something later
in that transaction threw, the cell kept its old deadline, but the timers had already changed: the alarm fired at a
deadline the cell never held, and never at the one it did. Debounce is built on At, so a failed transaction could make
it fire early, late, or not at all. The old timer is now canceled only when the transaction commits, and a transaction
that fails takes back the timer it set, even one that had already fired on the timer thread. A disposed timer system
still refuses a new deadline by failing the transaction that sends it, as before. The fix is in SodaFlow.Core, so it
reaches an implementation you write as well.

Fixed: a deadline at infinity, at double.MaxValue, or more than about 29,000 years ahead no longer makes every
transaction in the process throw, and a NaN deadline is now refused with ArgumentOutOfRangeException in the
transaction that gives it. Such a deadline, or one at DateTime.MaxValue, also no longer makes the timer thread spin and
flood the handler. A listener of an alarm, or of Time, that throws no longer fails whichever unrelated
transaction delivered the alarm; the exception goes to the handler of the timer system. The fixes are in SodaFlow.Core,
so they reach an implementation you write as well.

Fixed: disposing a timer system inside a transaction, from a listener or a Transaction.Run block, no longer deadlocks while
the timer thread fires an alarm. The timer thread now stops when that transaction ends, and no alarm reaches the graph
after Dispose returns. The fix is in SodaFlow.Core.

Fixed: SecondsTimerSystem counted its seconds as DateTime.Now minus the DateTime.Now at construction, so the count
jumped by an hour when daylight saving time began or ended, and moved with any correction of the system clock. It now
counts with a Stopwatch, which only measures time going by.

Changed: the timer thread reads the next timer due with the set's own Min rather than LINQ's First, which allocated an
enumerator every time the thread woke to see what was due. Which timer it finds, and when it fires, are unchanged.

Changed: the public methods of this package no longer carry [MethodImpl(MethodImplOptions.NoInlining)], so the JIT can
inline them into your code. Each is a short method that calls SodaFlow.Core, and many reach its internal members. The
JIT checks the access of an inlined method as that method sees it, so an internal member that a method reaches does not
need the attribute. A sample when no transaction is open and a send each open a transaction. On .NET 10 and .NET
Framework 4.7.2, each of them and an empty transaction took the same time with the attribute and without it, within the
noise. A sample in an open transaction, where the call into the wrapper is a larger part of the cost, took about 12%
less time on .NET 10 and about 7% less on .NET Framework 4.7.2, on Windows: 6.7 to 5.9 ns and 17.4 to 16.2 ns. On Linux,
the spread of that measurement was larger than the difference. The behavior of each method does not change.

Added: a net8.0 build, beside the net472, net6.0, and netstandard2.0 builds. It compiles the same source. A project on
.NET 8 or later now takes it in place of the net6.0 build, and a project on .NET 6 or .NET 7 still takes the net6.0
build.

Added: the net8.0 build is marked as compatible with trimming and native AOT. The build of the package runs the trim,
AOT, and single-file analyzers on it and fails on a report. The assembly carries the metadata IsTrimmable and
IsAotCompatible, so an app that trims only the assemblies so marked, with TrimMode partial, now trims this one too. The
net472, net6.0, and netstandard2.0 builds are not marked, because the SDK has no such analyzers for them.

Added: each assembly in the package carries its PDB, with Source Link to the commit on GitHub. A debugger can step into
the source with no symbol server, and a stack trace on .NET shows line numbers. The package has a readme, and its
metadata gives the URL of the repository.

Fixed: each dependency on a package of this repository now ends its range before the prereleases of the next major, as
in [6.0.0, 7.0.0-0.0), where it ended at the next major, as in [6.0.0, 7.0.0). NuGet sorts a prerelease such as 7.0.0-rc.1
before 7.0.0, so the old range let a restore take a prerelease of the next major with no warning. Such a restore now
gives NU1608, as a restore of the next major itself does. The bound is a SemVer 2.0.0 version, thus the package needs
NuGet 4.3.0 or later.

5.0.1

No API change and no change in behavior. The four MutableListener extension methods, SetListener, ClearListener,
Unlisten, and GetListenerWithWeakReference, were members of a C# 14 extension block, and they are ordinary extension
methods now. Visual Studio and Rider did not show the documentation of a member of an extension block correctly. Each
method keeps its name, parameters, and attributes, thus code compiled against 5.0.0 binds to this release unchanged.

5.0.0

Adds Debounce, an extension method on Stream, which fires the last value after a time with no other value. Each firing
moves the alarm out, thus a sequence of firings with no space between them gives one value. A search box is the usual
position for it: the text of each keystroke goes in, and one search comes out.

Stream<string> searches = query.Updates ().Debounce (timers, static now => now.AddMilliseconds (300));

The second argument reads the time of a firing and gives the time to fire at. It is a function and not a duration,
because the type of a time belongs to the timer system. It must give a time after the time that it reads.

The result is in a transaction of the alarm and never in the transaction of a firing. Debounce cancels no work that
started: give a strategy to MapAsync that cancels the operation it replaces for that, and debounce the input also.

Adds an overload of Post, which takes the action to run where the posted action does not run or does not complete. A
transaction that fails while it propagates discards each action that Post holds. Code that gives a value to something
which waits, and gives that value from a posted action, had no way to release it, thus the waiting code waited forever.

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

Adds SnapshotLatest, with the forms that Snapshot has for one cell or behavior. Snapshot gives the value from before the
transaction. Thus, a stream that fires in the transaction that updates the cell sees the previous value. A loop must
read its own last state, thus that is correct there. It is wrong where a change of one cell must read the value that
another cell has after the same change.

SnapshotLatest gives the new value where the transaction updates the cell, and the current value where it does not. Only
the stream causes a firing, as with Snapshot. Thus, c1.Values ().SnapshotLatest (c2, f) fires when c1 changes, and not
when only c2 changes.

It cannot close a loop. Do not give it a cell that the result updates in the same transaction.

SnapshotLatest takes up to eight cells or up to eight behaviors. It gives the new value of each one that the transaction
updates, and the current value of each one that it does not update. For more cells, give it a cell from Lift. In a
transaction, a lifted cell has the new value.

Adds Merge for two to eight streams of different types. The result is a stream of value tuples with one Maybe for each
stream, in the sequence of the parameters. It fires in each transaction in which one or more of the streams fire. Each
element has the value of its stream if that stream fired, and no value if it did not. Thus, one or more elements have a
value. The Merge that takes a function must have streams of one type, and it must put simultaneous values into one value
of that type. This Merge keeps each value, and no stream has priority.

Lift takes up to eight cells or up to eight behaviors, where it took up to six. Snapshot takes up to eight cells or up
to eight behaviors, where it took up to four. SnapshotLatest has the same limit.

Fixed: TimerSystem.At no longer holds an alarm alive through the cell it reads. It listened to that cell with a strong
listener, which the keep-alive set of the cell's graph roots, and that listener holds the alarm sink. So every call to
At on a long-lived cell left an alarm and a listener that nothing could collect, however long ago the caller let go of
the stream. The listener is weak now and the alarm holds it, which is the arrangement every other derived stream in this
library uses, and it gives the same lifetime from the other side: the alarm keeps its listener while a caller keeps the
alarm, and both go when the caller does.

BREAKING: Stream.AttachListener is gone. It tied a listener's lifetime to a chosen stream, which is how a combinator
keeps its own wiring alive, and every combinator in this library does that through an internal method rather than
through this one. Nothing outside the library called it, and nothing outside could: building a primitive that way also
needs the weak Listen overload taking a node, which is internal, and a handler that sends, which throws. It named a part
of how the graph is assembled that the rest of this API keeps behind the primitives it gives you.

If a call to it exists, the listener it attached was already tied to the stream by the method that made it. Hold the
listener for as long as the subscription should live, or use ListenStrong, which roots it for you.

BREAKING: ListenOnce returns IWeakListener, where it returned IStrongListener, and ListenOnceStrong is new and does what
ListenOnce used to do. The one-shot listeners now divide the way Listen and ListenStrong have divided since 4.0.0:
the short name does not root the stream.

This one breaks quietly, and more quietly than the 4.0.0 swap did. Assigning the result to an IStrongListener stops
compiling and is easy to find. Discarding it

- which a one-shot subscription invites, since there is often nothing a caller wants to do with the listener - keeps
  compiling and becomes a subscription that fires only where no collection happens first. Rename every existing
  ListenOnce call to ListenOnceStrong, then decide which of them want to be weak.

Where a call keeps the weak listener, keep it until the firing arrives: nothing else holds the handler, because the node
reaches it through a WeakReference.

ListenOnceAsync is unchanged and stays strong. It answers with a task rather than a listener, so there is no handle a
caller could hold.

BREAKING: Listener.Append for two strong listeners is Listener.AppendStrong, as the weak one is AppendWeak and the
composites are CreateWeakComposite and CreateStrongComposite. A call that passes two strong listeners still compiles,
because it binds to the Append for two IListener values, and it answers with an IListener, where it answered with an
IStrongListener. The two listeners in it still keep their streams alive, thus nothing stops firing, but the result has
no Dispose. A call that assigns the result to an IStrongListener stops compiling. Rename each Append of two strong
listeners to AppendStrong.

BREAKING: requires SodaFlow.Core 5.x, where it required 2.0.0 or newer. That package changed the return type of an
internal method this one is built against, so the two move together. Nothing it changed is in its public surface.

4.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 4.0.0.

Every package here ships this release together, so the dependency versions move with it.

4.0.0

BREAKING: requires SodaFlow.Core 4.x, where it required 3.x. That package removed internal members this one is built
against, so the two have to move together; nothing it removed is in its public surface, and nothing here changed shape
because of it.

BREAKING: requires SodaFlow.Functional 3.x, where it required 2.x. Unit is a struct there now, and this package's
surface is full of Stream<Unit> and its relatives, so the two move together. Nothing in this package's own API changed
shape.

BREAKING: the JetBrains annotation attributes which were compiled into the SodaFlow namespace - SodaFlow.PureAttribute,
SodaFlow.NotNullAttribute and fifty more - are gone. They were a vendored copy, public by accident rather than by
intent, and are replaced by a reference to the JetBrains.Annotations package which is not redistributed with this one.
Nothing here was meant to be consumed through them.

The build is warning-free, which it was not: the unreachable-code warnings in the priority queue are gone.

Requires System.ValueTuple 4.6.2, where it required 4.4.0. Nothing here uses it differently: this repository named two
versions of it, one in the shipping projects and one in the test projects, and now names a single version in both. A
consumer does nothing about this; NuGet resolves the higher floor.

3.0.0

New: ForwardReference constructs a value which can refer to itself while it is being constructed.

    Node node = ForwardReference<Node>.WithoutCaptures(
        reference => new Node(new Child(reference.AsCell())));

It is the single-valued case of a cell loop. A loop lets a cell be referred to before it exists and is closed with the
cell the reference turned out to mean; this produces one value rather than a series of them, and closes the loop with a
constant cell, so the reference resolves to that value and never changes.

What it is for is the knot two objects tie when each needs the other at construction. Without it one of them has to be
built half-formed and completed afterward, through a settable member that has no business being settable once the graph
is up. Here nothing is mutable and no half-built object is reachable, because the reference cannot be read before the
constructing function returns - doing so throws, as it does for any looped cell.

WithCaptures returns whatever else the construction is worth keeping, as it does on a loop, and infers its capture type
from the function. The value type is named on ForwardReference<T> rather than on the methods, which is what leaves the
capture type free to be inferred.

C# only for now; there is no F# counterpart yet.

BREAKING: Stream.FilterMaybe is renamed to Stream.FilterSome. It does exactly what it always did; the old name said
"stream of Maybe" where what the method actually selects is the case that has a value.

This one breaks loudly. There is no overload left under the old name, so every call site is a compile error naming the
method, and the fix is a rename. Nothing about the behavior, the transaction semantics or the type changed.

New: Stream.Choose (f) maps and filters in one step, firing only the values the function produced. It is exactly Map (f)
.FilterSome (), for the common case where deciding whether an event should pass is the same work as producing the value
to pass on - parsing, looking up, narrowing a type. The spelled-out form is still there for when the intermediate
Stream<Maybe<T>> is wanted for itself.

SodaFlow.FSharp gets the same pair: filterOptionS is renamed to filterSomeS, and chooseS is added. Some names the case
that has a value in both languages, so both APIs now say so.

Requires SodaFlow.Core 3.x. The internal helper this calls was renamed in step, so a 2.x core resolved against this
package would throw MissingMethodException. This package's dependency on SodaFlow.Core is declared as a range bounded at
the next major, so that pairing is refused at restore rather than discovered at runtime.

2.0.1

Adds the release notes below. 2.0.0 shipped without any, because the mechanism that reads them from a file landed after
that version was tagged. No code change since 2.0.0.

2.0.0

BREAKING: the two listen methods swapped names. Listen is now the weak listener and ListenStrong the strong one, on both
Stream and Cell.

This one breaks quietly. Assigning the result to an IStrongListener stops compiling and is easy to find, but code that
discards the result, or holds it in a var or an IListener, keeps compiling and silently becomes a weak subscription -
which fails later, as listeners that quietly stop firing. Rename every existing Listen call to ListenStrong first, then
decide which of them actually wanted to be weak.

Fixed: alarms were never delivered while the thread pool was saturated. The timer loop ran on the pool, needing a pool
thread on every iteration, so under pool pressure it was never scheduled and no alarm fired at all. It now waits on a
dedicated background thread.

Every public type and member is documented, and six comments that wrote
<param name="x" /> where <paramref name="x" /> was meant are corrected - each
had declared a second doc entry for the parameter and rendered as nothing.

Requires SodaFlow.Core 2.0.0 or newer.

---

About this package

The C# surface over SodaFlow.Core: extension methods and static factories for streams, cells, behaviors, transactions
and the timer systems. Install this to use SodaFlow from C#; it brings the core with it.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
