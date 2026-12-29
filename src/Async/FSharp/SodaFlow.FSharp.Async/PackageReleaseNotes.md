6.2.0

Requires SodaFlow.Async.Core 6.2.0 or later and SodaFlow.FSharp 6.x. SodaFlow.Async.Core 6.2.0, which ships in the same
release, adds the strategies, the pipelines, and the Execute with a token that the functions below use.

Added: parallelWithLimitStrategy maxConcurrency, dropWhileRunningStrategy (), and queueLatestStrategy (), which behave
like the C# strategies of the same names. (#575)

Added: mapAsyncS, which returns an AsyncPipeline with the results and the failures as streams, and takes no sinks.
mapAsyncByInputS is for a strategy that reads the input, such as queuePerGroupStrategy. mapAsyncWithOptionsS and
mapAsyncByInputWithOptionsS take an AsyncPipelineOptions record. The functions with two sinks stay. (#622)

Added: the Execute that reads a cell of an option also has an overload with a CancellationToken. (#623)

Added: mapAsyncC and mapAsyncWithEqualityComparerC, which run an operation for the current value of a cell. They give an
AsyncCell whose ValueCell holds an AsyncValue, a union of Loading, Loaded, and Failed. (#624)

Added: mapAsyncWithProgressS, mapAsyncByInputWithProgressS, mapAsyncWithProgressAndOptionsS, and
mapAsyncByInputWithProgressAndOptionsS, for an operation that gets an IProgress<'TProgress> and reports to
ProgressStream. (#625)

6.1.2

Requires SodaFlow.Async.Core 6.1.2 or later, which ships in the same release, and SodaFlow.FSharp 6.x.

Changed: the package requires SodaFlow.Async.Core 6.1.2 or later. That version fixes a cancellation that could be lost
while mapAsync or listenAsync attached to its source. It also fixes a dispose of a pipeline in the function of lift,
apply, merge, or snapshotLatest: the send committed its values and then threw. The notes of SodaFlow.Async.Core 6.1.2
have the rest. No code has to change.

6.1.1

Requires SodaFlow.Async.Core 6.1.1 or later, which ships in the same release, and SodaFlow.FSharp 6.x.

Changed: the package requires SodaFlow.Async.Core 6.1.1 or later. That version fixes mapAsync and listenAsync at the
depth limit of SodaFlow.Core, which a chain of about 30 operations that each call Execute before their first await comes
to. There, the operation at the end of the chain could not sample a cell or send before its first await, a
handleException of listenAsync that sends to a sink ended the process, and a Dispose in a transaction that failed
canceled no item. No code has to change.

6.1.0

Requires SodaFlow.Async.Core 6.1.0 or later and SodaFlow.FSharp 6.x. SodaFlow.Async.Core 6.1.0, which ships in the same
release, adds the AsyncStrategyTesting class that the module below calls.

Added: the SodaFlow.FSharp.AsyncStrategyTesting module lets a test call the methods of a custom strategy without a
pipeline. createItem makes an item, track gives it a status, and running and queued give it the Running or the Queued
status. createState makes the first state, and admit, onCompleted, and onCanceled call the strategy and return what it
returns. Each function takes the strategy first and the queue last, as an F# list. The section "Testing a strategy" in
the documentation of MapAsync shows a test.

Added: listenAsync, mapAsync with no results, for work that gives the graph nothing back, such as a save or a message.
It takes a handleException, a handler of type 'TInput -> CancellationToken -> Task, a strategy, cancelAll,
cancelMatching, cancelOnDispose, and the source, and returns an AsyncListenStatus<'TInput>.
listenAsyncWithInputConverter is the form for a strategy that reads the input, and listenAsyncWithCancelMatchingComparer
and listenAsyncWithInputConverterAndCancelMatchingComparer take the comparer for cancelMatching, as the mapAsync
functions do. It replaces a listenS handler that starts a Task. Such a handler starts the Task in the transaction, with
the lock held, and no code observes a failure of that Task. The handler of listenAsync starts after the transaction
releases the lock, and each failure goes to handleException, also outside a transaction, so handleException can send it
to a sink. A cancellation from the token is not a failure. Execute of the status starts one call and gives a Task that
ends with it; when the call fails, that Task fails and handleException gets the failure as well. With this module open,
an Execute that reads a Cell<'TInput option> gives a Task<bool>, which is true when the call ends and false when the
cell held None, and then no call starts.

6.0.0

Requires SodaFlow.Async.Core 6.x and SodaFlow.FSharp 6.x, which ship in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: mapAsync and mapAsyncWithInputConverter take a required handleException, an exn -> unit after errors. The
pipeline gives it each exception that has no caller and that errors cannot take: a report of a failed delivery that
throws as well, an item that cannot be ended, and a bug in the pipeline. It must not throw; a throw from it ends the
process, as a throw from the handler of a timer system does. Before, those exceptions became unobserved task exceptions,
or came out of an unrelated transaction. Every mapAsync and mapAsyncWithInputConverter call needs the new argument, and
a call without it does not compile.

BREAKING: the module moves from SodaFlow.Async to SodaFlow.FSharp.Async, the name of this package, with the types in it:
EmptyState, MapAsyncDeliveryException, and the short base classes AsyncConcurrencyStrategy<'TState> and
AsyncConcurrencyStrategy. Open SodaFlow.FSharp.Async to call mapAsync. The types of SodaFlow.Async.Core stay in
SodaFlow.Async, where open SodaFlow.Async also reached the module before, so a file that names one of them opens both.
With this, a C# project that sees this package and SodaFlow.Async no longer finds a type with the name of the namespace
SodaFlow.Async. An F# assembly built on 5.x must be built again.

BREAKING, and the break is in SodaFlow.Async.Core 6.0.0, which this release takes: a custom strategy returns its next
state, where it changed its state in place. Admit and OnCanceled return an AsyncStrategyStep<TInput, TState>, with the
state for the next call and the items to start, and OnCompleted returns an AsyncStrategyResult<TInput, TState>, with the
state, the publish decision, and the items to start. AsyncStrategyResult<TInput> is gone, and its empty list is now
AsyncToStart<TInput>.None. The pipeline keeps the state, and puts back the state from before a transaction that fails,
so a strategy no longer has to allow for a state that a failed call changed. The state has to be a value that the
strategy replaces: one that changes an object in its state and returns the same object keeps that change after a
failure. AsyncConcurrencyStrategy<TState> and AsyncConcurrencyStrategy, the short base classes here, take the new
signatures with them. AsyncCompletion.MatchVoid now requires its two handlers, where it accepted null for an end to
skip. The notes of SodaFlow.Async.Core have the reasoning.

BREAKING, and the break is in SodaFlow.Async.Core 6.0.0: the Items of the status that mapAsync returns is a
Cell<AsyncItemsSnapshot<'TInput>>, where it was a Cell<IReadOnlyList<AsyncItem<'TInput>>>. The snapshot implements
IReadOnlyList<AsyncItem<'TInput>>, so code that reads the list compiles as it is, and code that names the type of the
cell has to change. An update of the queue that no code reads no longer copies the list. The notes of
SodaFlow.Async.Core have the details.

BREAKING, through SodaFlow.Async.Core 6.0.0: AsyncMapBase is gone, so it is no longer a base class of every strategy. A
strategy compiles the same. Code that names AsyncMapBase names AsyncConcurrencyStrategyBase<TInput> in its place. That
package's notes have the details.

Fixed, through SodaFlow.Async.Core 6.0.0: a custom strategy that calls Cancel() on an item with the Queued status ends
that item. Before, the item stayed in Items with the Queued status, OnCanceled did not run for it, and the Task of its
Execute call did not end before the disposal of the pipeline. A strategy can read the new IsCancelRequested of an item
to ignore an item that it canceled.

Added: mapAsyncWithCancelMatchingComparer and mapAsyncWithInputConverterAndCancelMatchingComparer, which are mapAsync
and mapAsyncWithInputConverter with an IEqualityComparer<'TInput> first. It decides which tracked operations a send of
cancelMatching cancels, where before the pipeline always compared with EqualityComparer.Default, as mapAsync and
mapAsyncWithInputConverter still do: StringComparer.OrdinalIgnoreCase for a query string, or a comparer on the key of a
request record that also holds a time. It runs in the transaction of the send, and a throw from it fails that
transaction and cancels nothing.

Added: MapAsyncDeliveryException, the exception that errors gets when a listener stops the delivery of an outcome. It
derives from MapAsyncDeliveryExceptionBase in SodaFlow.Async.Core, and its UndeliveredError is an exn option: Some with
the error that was not delivered, when the outcome was the operation's exception or a Construct function's, and None
when it was a result. It has the usual exception constructors, so code that handles errors can make one in a test.

Added: MapAsyncEndNotRecordedException, the exception that the Execute task of an item, on the status, fails with at
once when the pipeline cannot record the end of that item. A listener threw in both transactions of the end, so the item
stays in Items until a retry of the end commits. It derives from MapAsyncEndNotRecordedExceptionBase in
SodaFlow.Async.Core, and its Report is the MapAsyncDeliveryException that errors gets for the same failure, which is
also its InnerException. A caller can catch it by type to know that the item is still in Items; a
MapAsyncDeliveryException alone means that the pipeline ended the item. Its constructors take the report, so Report is
never null.

SodaFlow.Async.Core 6.0.0 brings SodaFlow.Core 6.0.0, whose SampleLazy and HoldLazy changed shape, and it has changes
that reach this package; its notes have the details of each:

- An operation starts after the transaction that started it has released the transaction lock, so slow synchronous
  work at the start of an operation no longer stalls every thread's transactions, and waiting there on another thread
  that needs a transaction no longer deadlocks.
- Canceling many items at once, with cancelAll or cancelMatching, no longer takes time that grows with the square of
  their number.
- A listener that throws while the pipeline delivers an outcome no longer loses the result silently, blames the
  operation, or stops the pipeline. The item ends without delivering anything, errors gets a MapAsyncDeliveryException
  that wraps the listener's exception, and the item's Execute task fails with that same exception.
- A transaction that fails no longer cancels anything through cancelAll or cancelMatching. The cancel now runs once the
  transaction that fired the stream has committed. An exception from a callback registered on an operation's token goes
  to handleException, and no longer stops the rest of the items from being canceled.
- Dispose inside an open transaction now cancels the tracked items when cancelOnDispose is set, whether that transaction
  commits or fails, and Dispose inside a listener callback no longer throws. Before, such a disposal canceled nothing,
  and the operations ran on; in a callback it also failed the transaction that called it.
- An Execute in a transaction that fails cancels its Task and admits nothing, however the transaction fails. Before, a
  throw from the body of the transaction still admitted the value, and so did a failure of a posted action that made the
  call.
- A transaction that fails no longer cancels the run in flight of a SwitchLatest pipeline, or loses its result. Cancel
  on a tracked item, which is how a strategy cancels, now takes effect once the transaction that called it has
  committed, and the state of SwitchLatest goes back when the transaction fails, as the state of every strategy now
  does. An exception from a callback registered on the token of the replaced run goes to handleException, where a send
  to the pipeline used to throw it.
- The code that a cancellation runs, such as a callback on an operation's token and the cleanup after an await that it
  completes, now runs with no transaction open, so it can send and can wait on another thread that needs a transaction.
  Before, it ran holding the transaction lock, and for a disposal inside the disposal's listener callback, where a send
  threw. The cancellation still takes effect at the same point: the tokens change once the lock is released.
- A cancellation that commits while a finished operation waits to deliver its result now stops that result, as the
  documentation says it does for an operation that ignores its token. Before, the result was published, and an Execute
  task completed with it.
- A callback on an operation's token that throws during a disposal no longer makes Dispose throw or leaves the other
  items running, and a queued item no longer starts after such a disposal. The exception goes to handleException.
- A custom strategy that names one item twice in a list of items to start, or names an item that is already running,
  now gets an InvalidOperationException, as one that names an item the pipeline does not track already did, and nothing
  in that list starts. Before, the item started again.

NuGet resolves the lowest version a range allows, so a fresh install of SodaFlow.FSharp.Async 5.1.0, the release before
this one, goes on resolving SodaFlow.Async.Core 5.0.1. Its range also stops below SodaFlow.Async.Core 6.0.0, so the
changes reach a consumer of this package only through this release.

Changed, through SodaFlow.Async.Core 6.0.0: a custom strategy can keep an AsyncQueuedItem in its state, as the async
guide tells it to, with a state such as AsyncQueuedItem<unit> voption. The types that a strategy reads and returns are
public types of the SodaFlow.Async namespace now, where they were protected internal types nested in AsyncMapBase;
before, a strategy outside SodaFlow.Async.Core could not name them in its state type. That package's notes have the
details.

Fixed, through SodaFlow.Async.Core 6.0.0: an operation that calls Execute on its status before its first await no longer
hangs the pipeline when such calls nest deep enough to reach the depth limit of the core, 32 levels. The item at that
depth stayed Running, and each operation above it waited for good. Past that depth, the pipeline now admits the value
and ends the item on the thread pool, so the inner operation starts on a thread of the pool. That package's notes have
the details.

Fixed, through SodaFlow.Async.Core 6.0.0: an item whose end fails twice, because a listener throws on both attempts, no
longer stays Running for good. Errors gets the MapAsyncDeliveryException, and the pipeline tries the end again after
each later transaction of the pipeline, so a failure that clears frees the item. Its Execute task on the status fails at
once with the new MapAsyncEndNotRecordedException and never cancels, so the caller can see that the item stays in Items.
handleException gets at most three exceptions for one such end, and Dispose makes one last attempt. That package's notes
have the details.

Changed: a function of this package that reaches only public members no longer carries
[<MethodImpl(MethodImplOptions.NoInlining)>], so the F# compiler and the JIT can inline it into your code. A function
that reaches a member your code cannot see keeps the attribute, so that the F# compiler never inlines it into your code.
The behavior of each function does not change.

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

5.1.0

Adds an Execute overload that takes a Cell<'TInput option> and answers with a Task<'TResult option>. Where the cell
holds Some, the pipeline admits its value and the Task gives Some with the result. Where the cell holds None, the
pipeline admits nothing, the operation does not run, and the Task gives None. The overload does not wait for the cell to
hold Some.

The overload reads the cell and tests it in the transaction that puts the value in, as the Cell<'TInput> overload does.
Thus, the decision and the value come from one instant. For an admitted value, the Task obeys each rule of Execute: a
cancellation cancels it, and an exception from the operation faults it. Thus, None tells only that the cell held None.

The overload is an optional type extension on AsyncMapStatus<'TInput, 'TResult>
in the SodaFlow.Async module, thus it is in scope where that module is open. Where 'TInput is itself an option, a Cell<
'TInput> goes to the intrinsic overload, which admits None as a value, and this overload takes a Cell<'TInput option>,
which is an option of an option.

This release takes SodaFlow.Async.Core 5.0.1, which adds the internal path that the overload uses.

5.0.0

Adds Execute, which puts one value into a pipeline and answers with the Task of that value alone.

Execute has one purpose: the operation of a MapAsync pipeline calls a second MapAsync pipeline with it, and waits for
the result of that one value. Thus, an operation can be a pipeline of its own, and the strategy of the inner pipeline
controls the inner work. An operation is an async method, thus it can await the Task.

Other code does not use Execute. Code that has a value for a pipeline sends that value on the source stream of the
pipeline, and reads the results stream. That is the interface of a pipeline, and it keeps the identity of one value out
of code that has no need of it.

The value goes through the strategy as a value from the source stream does, thus the call obeys the concurrency rules of
the pipeline, and the result reaches the results stream as well. Execute gives the same object and does not divert it.

A second overload takes a Cell<TInput>. It reads the cell in the transaction that puts the value in, thus the pipeline
admits the value that the cell has at that instant. A caller that samples the cell first, and then calls the other
overload, has two transactions, and the cell can take a new value between them.

The Task ends one time, in each condition. It gives the result where the operation gives one and the strategy publishes
it. It carries the exception where the operation throws and the strategy publishes that, and the errors stream gets the
same exception. It is canceled where a cancellation stops the value, where the strategy refuses the value, where the
strategy does not publish the outcome, and where the pipeline is disposed before the value is admitted. A strategy that
does not publish says that no code wants the result, which is a cancellation at a later moment, thus the Task treats it
as one.

One condition gives no end to the Task, and it is outside the position that Execute is for. A strategy that keeps a
value in the queue permanently, and does not cancel that value, gives the pipeline no end to read. Each strategy in this
library ends each value, and the documented method for a strategy to refuse a value cancels that value, thus that method
ends the Task.

A transaction that fails cancels the Task. Where a transaction is open, Execute defers the value into the post queue of
that transaction. A throw while that transaction propagates discards that queue, thus the value never enters the
pipeline, and Execute registers a cancellation for that condition. A throw from the body of a transaction is different:
that transaction still closes, the queue still drains, and the pipeline admits the value.

A call with a transaction open is legal. The code of an operation before its first await runs in the transaction that
started that operation, thus Execute cannot ask its caller for a thread with no transaction open. It defers the value to
a transaction of its own in that condition, and the pipeline admits the value after the transaction of the caller ends.
The overload that takes a cell reads that cell in the transaction of the send, thus a deferral carries the read with it.

The Task runs its continuations asynchronously. The pipeline answers it in the transaction that publishes, and a
continuation on that thread would be in that transaction, where a send is not legal.

mapAsync and mapAsyncWithInputConverter answer with a new AsyncMapStatus<'TInput, 'TResult>, which extends the
AsyncMapStatus<'TInput>
that they answered with before. Thus, the count of the type parameters a caller keeps says what that caller does: the
non-generic AsyncMapStatus for IsRunning and the disposal, AsyncMapStatus<'TInput> for Items also, and AsyncMapStatus<
'TInput, 'TResult> for Execute also. Code that annotates the answer AsyncMapStatus<'TInput> or AsyncMapStatus needs no
edit, because the new type is a subclass of each.

Fixed: a cancellation now ends each item that it cancels, and the pipeline stops tracking it. Two conditions left an
item in the queue with no operation behind it, and IsRunning and Items reported that item for the life of the pipeline.

The first was a Queued item. A cancellation cancels the token of each item, and a Queued item runs no operation, thus
nothing observed that token. The end of such an item waited for a promotion, and a promotion comes from the end of a
different item, thus an item that no other end followed stayed in the queue.

The second was a Running item, and it needed a particular shape of operation. Cancel () runs the registrations of a
token on the thread that calls it. Where one of those ends the Task of the operation, and that Task runs its
continuations on the completing thread, the end of the item ran on that thread, inside the callback of the listener for
the cancellation stream. A send is not legal there, thus the end threw, and the throw went into the machinery of Cancel
() where no code reports it. The strategy had the end of that item and the pipeline kept it. An operation that awaits a
plain TaskCompletionSource, which a caller writes to wrap a callback API or to build a gate, meets this. An operation
that awaits Task.Delay with the token does not, because that one schedules its continuation.

BREAKING: the queue that a strategy reads in Admit and in OnCompleted is the queue as the pipeline holds it at the
moment of the call, and not a snapshot from the start of the transaction. OnCompleted no longer finds the item that ends
now: the pipeline removes that one before the call, thus a strategy can take the first Queued item with no test against
it. A strategy that filtered that item out by hand must drop the filter, or it skips a real item. Admit is unchanged in
this: the value that the pipeline admits now is still absent, because the pipeline adds it after the call.

BREAKING: a strategy now has two hooks for the ends of its items. OnCompleted reads one item whose operation returned or
threw, with the signature that it had before the release: one AsyncQueuedItem, one AsyncCompletion, and the queue.
AsyncStrategyResult keeps its boolean Publish property. OnCanceled reads the items that a cancellation ended, as an
IReadOnlyList<AsyncQueuedItem<TInput>>.

A cancellation is what makes a list necessary. One send of cancelAll or of cancelMatching can end more than one item at
one instant: each Queued item that it removes, and each Running item whose operation observes its token. Before this
release, one call for each of them asked the strategy to decide again, and each of those decisions read a queue that
held the other items which end at the same instant. Thus, a strategy started an item that was about to end. OnCanceled
gets all of them in one call, over the queue that all of them leave.

OnCanceled makes no publish decision, because a canceled item sends nothing to the results stream and nothing to the
errors stream. Thus, it returns the items to start, as an IReadOnlyList<AsyncToStart<TInput>>, which is what Admit
returns. Give AsyncStrategyResult<TInput>.None for no items.

OnCompleted reads one item and never a list. A stream carries one value for each transaction, thus one such end is the
most that a transaction can hold. The edit of the queue for that end is in the transaction that sends it, or a graph
that reads Items and results together sees two instants where the pipeline made one. A caller that wants a result for a
batch of inputs asks for that in the types: one MapAsync from TInput to a list of TInput, and a second from that list to
a list of results. MapAsync is TInput to TResult, and it does not model two results at one instant.

AsyncCompletion has two ends now, Succeeded and Failed, and Match and MatchVoid take two handlers. A cancellation is not
one of those ends: it goes to OnCanceled, which reads the items alone, because a canceled end carries nothing to read.

A call of mapAsync with a strategy from this library needs no edit for this. A custom strategy adds OnCanceled, which
the compiler asks for, because the method is abstract: a default that starts nothing makes a queue stall where a
cancellation ends the item that runs. A strategy that starts the next Queued item must test the queue in OnCanceled
also, because more than one item can end at one instant.

Fixed: a MapAsync call no longer stalls where the graph feeds results back into inputs. A published result can fire the
input stream in the transaction that ended the previous item, thus OnCompleted and Admit run one after the other in one
transaction. Each read the queue from the start of that transaction before, thus OnCompleted found nothing Queued and
Admit found the item that ended still Running. Neither started anything, and the new item stayed Queued with no event to
start it. Queue and QueuePerGroup had this, and Parallel and SwitchLatest did not, because their Admit starts an item at
each call.

The queue is one value that the pipeline computes in one sequence of edits, and the cell behind the Items property takes
that value. Before, the strategy read a sequential fold and the cell accumulated the edits of a transaction in groups:
all the removals, then the additions, then the promotions. The two agreed for the inputs that occur, but agreement was a
coincidence and not a property. The cell still takes one new value for each transaction, at the end of it, thus nothing
sees a queue with some of the edits.

BREAKING: an operation takes three arguments, where it took two. The second one is a ResultFactory<'TResult>, and the
operation answers with what that factory makes:

let operation (query: string)
(factory: ResultFactory<SearchResult>)
(token: CancellationToken)
= task { let! r = searchAsync query token return factory.FromValue r }

FromValue carries a value the operation has. Construct carries a function that the pipeline calls in the transaction
that sends the result, which is what a result that holds a cell or a stream needs. Keep such a function short, because
it holds the transaction while it runs, and put no effect in it that matters outside the value it returns: the pipeline
calls it only for an item that it publishes. A throw from it goes to the errors stream in place of a result.

BREAKING: a custom strategy takes one more argument in Admit and in OnCompleted, the queue of the pipeline: each item
that it tracks, Queued or Running, in the sequence of their admissions, with the status of each one. A strategy that
schedules on that sequence alone keeps no queue of its own. In Admit the list does not hold the value that the pipeline
admits now, and in OnCompleted it holds no item that ends now. A call of mapAsync with a strategy from this library
needs no edit for this.

BREAKING: mapAsyncWithResultConverter and mapAsyncWithConverters are gone, and mapAsync and mapAsyncWithInputConverter
stay. A strategy no longer reads a result: OnCompleted takes an AsyncCompletion, which says that the operation returned,
that it threw, with the exception, or that a cancellation stopped it. The pipeline asks the strategy before it makes the
result, and it makes the result only for an item that it publishes.

The result type of a strategy is gone with those two functions. AsyncConcurrencyStrategy<'TInput, 'TResult, 'TState> is
AsyncConcurrencyStrategy<'TInput, 'TState> now, and the AsyncConcurrencyStrategy<'TInput, 'TState> abbreviation of this
package, which was the same type, is not necessary. A call to one of the two functions that stay needs no edit for this.
A custom strategy changes its base type and its OnCompleted signature.

BREAKING, and the break is in SodaFlow.Async.Core 5.0.0, which this release takes: the status that mapAsync and its
siblings return is a class where it was a readonly struct, and it extends a new non-generic AsyncMapStatus that carries
IsRunning and Dispose. Items stays on the generic type.

Code that binds the result and reads its members needs no edit. Code compiled against 4.x does, because a struct and a
class are not the same type to the runtime. A function that only watches IsRunning or disposes the pipeline can annotate
its parameter AsyncMapStatus and leave the input type out.

4.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 4.0.0.

Every package here ships this release together, so the dependency versions move with it.

4.0.0

No API change of its own. This release moves to SodaFlow.Async.Core 4.x and SodaFlow.FSharp 4.x, and is a major because
taking it obliges a consumer to take those.

Nothing in this package's own code changed but its formatting.

BREAKING: requires FSharp.Core 11.0.100, where it required 4.5.2. A consumer still on FSharp.Core 4.x cannot take this
release. Nothing in this package's own code turns on anything that changed between those versions - it compiles against
11.0.100 unaltered - but the floor is written into the package, so the requirement is real whether or not the code
exercises it. It moves because the shipping projects and the test projects now compile against one version of
FSharp.Core instead of disagreeing about it.

3.0.0

No code change. This release exists to move a dependency, and is a major version because of what moving it does to a
consumer.

Dependencies between these packages are now declared as ranges bounded at the next major, so NuGet refuses a pairing
which would fail rather than resolving it and leaving the failure until the code runs. This package now requires
SodaFlow.FSharp 3.x and SodaFlow.Async.Core 3.x.

That ceiling is why this is not a minor version. Taking this release obliges a consumer to take those majors as well,
and one who names SodaFlow.FSharp directly, or who uses anything removed there, cannot adopt it without changing their
own code. A version they cannot adopt is not a minor one.

2.1.0

Now depends on SodaFlow.FSharp, the F# API it extends.

mapAsync operates on a Stream<'T>, and only those operations produce or consume one usefully, so a consumer always
needed both. Declaring it means one install brings the whole surface instead of the second package being discovered the
first time someone tries to build a graph.

No API change, and nothing to do when upgrading from 2.0.0 beyond taking it.

---

About this package

Runs Task-based work from a stream: each firing starts an operation, successes go to one sink and failures to another,
and a concurrency strategy decides what runs when.

parallelStrategy every firing starts at once queueStrategy one at a time, in order switchLatestStrategy a new firing
supersedes whatever is in flight queuePerGroupStrategy one independent queue per key

F# has neither overloading nor optional parameters on let-bound functions, so what C# spells as nine MapAsync overloads
is four named functions here:
mapAsync, mapAsyncWithInputConverter, mapAsyncWithResultConverter and mapAsyncWithConverters. They differ only in how
this call's own types reach the types the strategy is written against. Cancellation arguments are explicit rather than
defaulted - pass None, None and true for the common case.

An operation takes the input, a factory for its answer, and a token, and answers with factory.FromValue value or
factory.Construct (fun () -> ...). The second one runs in the transaction that publishes, for a result that holds part
of a graph.

Each returns an AsyncMapStatus<'TInput, 'TResult>: Execute puts one value in and answers with the Task of that value
alone, for an operation that drives a second pipeline; IsRunning is a Cell<bool> true while at least one invocation is
actually running, Items lists everything tracked with its status, and disposing it tears the pipeline down. IsRunning
and disposal live on its non-generic base, AsyncMapStatus, which is what code that does not read Items can hold, and
Items lives on AsyncMapStatus<'TInput> between the two.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
