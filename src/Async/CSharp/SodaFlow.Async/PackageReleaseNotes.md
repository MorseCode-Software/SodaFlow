6.2.0

Requires SodaFlow.Async.Core 6.2.0 or later, SodaFlow 6.x, and SodaFlow.Functional 4.x. SodaFlow.Async.Core 6.2.0, which
ships in the same release, adds the strategies that Parallel with a limit, DropWhileRunning, and QueueLatest give, and
the pipelines and the Execute with a token that the new MapAsync forms use.

Added: AsyncConcurrencyStrategy.QueuePerGroup takes the group function, and an optional comparer for the group keys.
QueuePerGroup(static (SaveRequest request) => request.DocumentId) infers the type of the input and the type of the key.
(#527)

Added: three concurrency strategies for MapAsync and ListenAsync. AsyncConcurrencyStrategy.Parallel(maxConcurrency) runs
at most that many operations at once and queues the rest in order. DropWhileRunning() ignores a value that arrives while
an operation runs: the value never runs, and its Execute task is canceled. QueueLatest() lets the running operation
finish, then runs only the newest value that arrived in the meantime, and cancels the values it replaced. They fit
limited downloads, submit buttons, and auto-save. (#575)

Added: a MapAsync that makes no sinks. It returns an AsyncPipeline<TInput, TResult> with the results and the failures as
streams, and its operation returns its result. A failure names its input. AsyncPipelineOptions<TInput> holds the
optional parts: CancelAllStream, CancelWhereStream, which cancels the items that a function accepts, and
CancelOnDispose. After a disposal with CancelOnDispose false, the two streams still cancel the items that go on. The
MapAsync with two sinks stays, for a result that contains a part of a SodaFlow graph. (#622)

Added: the Execute that reads a cell of a Maybe also has an overload with a CancellationToken. (#623)

Added: MapAsync of a cell. It runs an operation for the current value of the cell, and gives an AsyncCell<TResult> whose
ValueCell holds an AsyncValue<TResult>: Loading, Loaded, or Failed. The state becomes Loading in the transaction that
changes the input, so a view never shows the answer to an old input. (#624)

Added: a MapAsync whose operation gets an IProgress<TProgress>. The values that it reports arrive on ProgressStream. An
item that ended, or that a cancellation or a newer value stopped, gives none, so a progress bar never jumps back to an
old item. (#625)

Obsolete: QueuePerGroup<TInput>() with no argument, and QueuePerGroupHelper<TInput>. They do what they did, and the
compiler gives warning CS0618. A build with warnings as errors must change to the new form. The next major version
removes them. (#527)

6.1.2

Requires SodaFlow.Async.Core 6.1.2 or later, which ships in the same release, SodaFlow 6.x, and SodaFlow.Functional 4.x.

Changed: the package requires SodaFlow.Async.Core 6.1.2 or later. That version fixes a cancellation that could be lost
while MapAsync or ListenAsync attached to its source. It also fixes a dispose of a pipeline in the function of Lift,
Apply, Merge, or SnapshotLatest: the Send committed its values and then threw. The notes of SodaFlow.Async.Core 6.1.2
have the rest. No code has to change.

6.1.1

Requires SodaFlow.Async.Core 6.1.1 or later, which ships in the same release, SodaFlow 6.x, and SodaFlow.Functional 4.x.

Changed: the package requires SodaFlow.Async.Core 6.1.1 or later. That version fixes MapAsync and ListenAsync at the
depth limit of SodaFlow.Core, which a chain of about 30 operations that each call Execute before their first await comes
to. There, the operation at the end of the chain could not sample a cell or send before its first await, a
handleException of ListenAsync that sends to a sink ended the process, and a Dispose in a transaction that failed
canceled no item. No code has to change.

6.1.0

Requires SodaFlow.Async.Core 6.1.0 or later, SodaFlow 6.x, and SodaFlow.Functional 4.x.

Added: ListenAsync, MapAsync with no results, for work that gives the graph nothing back, such as a save or a message.
It takes the source, a handleException, a handler that gets the input and a CancellationToken and returns a Task, a
strategy, and the same optional cancelAll, cancelMatching, cancelOnDispose, and cancelMatchingComparer as MapAsync. It
returns an AsyncListenStatus<TInput>, from SodaFlow.Async.Core 6.1.0. The three overloads follow those of MapAsync: one
for a strategy that reads no input, one where TInput is the input type of the strategy, and one with an explicit
inputConverter. It replaces a Listen handler that starts a Task. Such a handler starts the Task in the transaction, with
the lock held, and no code observes a failure of that Task. The handler of ListenAsync starts after the transaction
releases the lock, and each failure goes to handleException, also outside a transaction, so handleException can send it
to a sink. A cancellation from the token is not a failure. Execute of the status starts one call and gives a Task that
ends with it; when the call fails, that Task fails and handleException gets the failure as well.
AsyncListenStatusExtensions adds the Execute that reads a Cell<Maybe<TInput>>. It gives a Task<bool>, which is true when
the call ends and false when the cell held None, and then no call starts.

Changed: code that gives a null inputConverter to the MapAsync overload that takes one, or a null getGroup to
AsyncConcurrencyStrategy.QueuePerGroup<TInput>().Create, ran on 6.0.0 while no input came, and now gets
ArgumentNullException at the call. On 6.0.0, each failed at the first input. Each public member now throws
ArgumentNullException at the call when a reference argument that must not be null is null, and the exception names that
argument. The other members did this already. SodaFlow.Async.Core 6.1.0 does the same for its members, such as
AsyncCompletion. Code that gives no null argument runs as before.

Changed: AsyncConcurrencyStrategy.QueuePerGroupHelper<TInput> is sealed. Its constructor is private, so no code could
derive from it, and no code has to change.

Changed: the package requires SodaFlow.Async.Core 6.1.0 or later, which adds AsyncStrategyTesting. With it, a test calls
the methods of a custom strategy without a pipeline. The section "Testing a strategy" in the documentation of MapAsync
shows a test. No code has to change.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

6.0.0

Requires SodaFlow.Async.Core 6.x, SodaFlow 6.x, and SodaFlow.Functional 4.x, which ship in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: MapAsync takes a required handleException, an Action<Exception> after errors. The pipeline gives it each
exception that has no caller and that errors cannot take: a report of a failed delivery that throws as well, an item
that cannot be ended, and a bug in the pipeline. It must not throw; a throw from it ends the process, as a throw from
the handler of a timer system does. Before, those exceptions became unobserved task exceptions, or came out of an
unrelated transaction. Every MapAsync call needs the new argument: a call without it stops compiling (CS1501).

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

BREAKING, and the break is in SodaFlow.Async.Core 6.0.0: the Items of the status that MapAsync returns is a
Cell<AsyncItemsSnapshot<TInput>>, where it was a Cell<IReadOnlyList<AsyncItem<TInput>>>. The snapshot implements
IReadOnlyList<AsyncItem<TInput>>, so code that reads the list compiles as it is, and code that names the type of the
cell has to change. A foreach on a variable of the snapshot type allocates nothing. An update of the queue that no code
reads no longer copies the list. The notes of SodaFlow.Async.Core have the details.

BREAKING, through SodaFlow.Async.Core 6.0.0: AsyncMapBase is gone, so it is no longer a base class of every strategy. A
strategy compiles the same. Code that names AsyncMapBase names AsyncConcurrencyStrategyBase<TInput> in its place. That
package's notes have the details.

Fixed, through SodaFlow.Async.Core 6.0.0: a custom strategy that calls Cancel() on an item with the Queued status ends
that item. Before, the item stayed in Items with the Queued status, OnCanceled did not run for it, and the Task of its
Execute call did not end before the disposal of the pipeline. A strategy can read the new IsCancelRequested of an item
to ignore an item that it canceled.

Added: cancelMatchingComparer, an optional IEqualityComparer<TInput> as the last parameter of each MapAsync overload. It
decides which tracked operations a send of cancelMatching cancels, where before the pipeline always compared with
EqualityComparer<TInput>.Default: StringComparer.OrdinalIgnoreCase for a query string, or a comparer on the key of a
request record that also holds a time. With no comparer the pipeline uses the default, as before. The comparer runs in
the transaction of the send, and a throw from it fails that transaction and cancels nothing.

Added: MapAsyncDeliveryException, the exception that errors gets when a listener stops the delivery of an outcome. It
derives from MapAsyncDeliveryExceptionBase in SodaFlow.Async.Core, and its UndeliveredError is a Maybe<Exception>: Some
with the error that was not delivered, when the outcome was the operation's exception or a Construct function's, and
None when it was a result. It has the usual exception constructors, so code that handles errors can make one in a test.

Added: MapAsyncEndNotRecordedException, the exception that the Execute task of an item fails with at once when the
pipeline cannot record the end of that item. A listener threw in both transactions of the end, so the item stays in
Items until a retry of the end commits. It derives from MapAsyncEndNotRecordedExceptionBase in SodaFlow.Async.Core, and
its Report is the MapAsyncDeliveryException that errors gets for the same failure, which is also its InnerException. A
caller can catch it by type to know that the item is still in Items; a MapAsyncDeliveryException alone means that the
pipeline ended the item. Its constructors take the report, so Report is never null.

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

NuGet resolves the lowest version a range allows, so a fresh install of SodaFlow.Async 5.1.0, the release before
this one, goes on resolving SodaFlow.Async.Core 5.0.1. Its range also stops below SodaFlow.Async.Core 6.0.0, so the
changes reach a consumer of this package only through this release.

Changed, through SodaFlow.Async.Core 6.0.0: a custom strategy can keep an AsyncQueuedItem in its state, as the async
guide tells it to, with a state such as Maybe<AsyncQueuedItem<Unit>>. The types that a strategy reads and returns are
public types of the SodaFlow.Async namespace now, where they were protected internal types nested in AsyncMapBase;
before, a strategy outside SodaFlow.Async.Core could not name them in its state type. That package's notes have the
details.

Fixed, through SodaFlow.Async.Core 6.0.0: an operation that calls Execute before its first await no longer hangs the
pipeline when such calls nest deep enough to reach the depth limit of the core, 32 levels. The item at that depth stayed
Running, and each operation above it waited for good. Past that depth, the pipeline now admits the value and ends the
item on the thread pool, so the inner operation starts on a thread of the pool. That package's notes have the details.

Fixed, through SodaFlow.Async.Core 6.0.0: an item whose end fails twice, because a listener throws on both attempts, no
longer stays Running for good. Errors gets the MapAsyncDeliveryException, and the pipeline tries the end again after
each later transaction of the pipeline, so a failure that clears frees the item. Its Execute task fails at once with the
new MapAsyncEndNotRecordedException and never cancels, so the caller can see that the item stays in Items.
handleException gets at most three exceptions for one such end, and Dispose makes one last attempt. That package's notes
have the details.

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

5.1.0

Adds an Execute overload that takes a Cell<Maybe<TInput>> and answers with a Task<Maybe<TResult>>. Where the cell holds
Some, the pipeline admits its value and the Task gives Some with the result. Where the cell holds None, the pipeline
admits nothing, the operation does not run, and the Task gives None. The overload does not wait for the cell to hold
Some.

The overload reads the cell and tests it in the transaction that puts the value in, as the Cell<TInput> overload does.
Thus, the decision and the value come from one instant. For an admitted value, the Task obeys each rule of Execute: a
cancellation cancels it, and an exception from the operation faults it. Thus, None tells only that the cell held None.

SodaFlow.Async.Core cannot refer to Maybe, thus the overload is an extension method in the new AsyncMapStatusExtensions
class. Where TInput is itself a Maybe<T>, a Cell<TInput> goes to the overload on the type, which admits None as a value,
and this overload takes a Cell<Maybe<Maybe<T>>>.

The documentation of the MapAsync overloads and of AsyncConcurrencyStrategy now agrees with the code. Since 5.0.0, a
strategy has no result type and there is no result converter, but the documentation still told of both. It also said
that the overload for a strategy that reads the input publishes no result. That overload publishes each result, as each
overload does. The documentation of AsyncConcurrencyStrategy now also says which class to subclass for a custom strategy
that reads no input. No code changed with these corrections.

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

MapAsync answers with a new AsyncMapStatus<TInput, TResult>, which extends the AsyncMapStatus<TInput> that it answered
with before. Thus, the count of the type parameters a caller keeps says what that caller does: the non-generic
AsyncMapStatus for IsRunning and the disposal, AsyncMapStatus<TInput> for Items also, and AsyncMapStatus<TInput,
TResult> for Execute also. Source that names AsyncMapStatus<TInput> or AsyncMapStatus for the answer needs no edit,
because the new type is a subclass of each.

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

A call of MapAsync with a strategy from this library needs no edit for this. A custom strategy adds OnCanceled, which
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

BREAKING: the operation that MapAsync takes is a MapAsyncOperation<TInput, TResult> delegate, where it was a Func<
TInput, CancellationToken, Task<TResult>>. It takes a third argument, a factory, and answers with what that factory
makes:

operation: async (query, factory, token) =>
factory.FromValue (await SearchAsync (query, token))

FromValue carries a value the operation has. Construct carries a function that the pipeline calls in the transaction
that sends the result, which is what a result that holds a cell or a stream needs:

operation: async (request, factory, token) =>
{ Document document = await LoadAsync (request, token);

      return factory.Construct(() => new DocumentViewModel(document));

}

Keep such a function short, because it holds the transaction while it runs, and put no effect in it that matters outside
the value it returns: the pipeline calls it only for an item that it publishes. A throw from it goes to the errors
stream in place of a result.

A lambda takes the third parameter and compiles. A stored Func does not convert to the delegate and needs its own edit.

BREAKING: a custom strategy takes one more argument in Admit and in OnCompleted, the queue of the pipeline: each item
that it tracks, Queued or Running, in the sequence of their admissions, with the status of each one. A strategy that
schedules on that sequence alone keeps no queue of its own. In Admit the list does not hold the value that the pipeline
admits now, and in OnCompleted it holds no item that ends now. A call of MapAsync with a strategy from this library
needs no edit for this.

BREAKING: MapAsync has three overloads, where it had nine. The six that are gone each named a result type for the
strategy, and a strategy no longer reads a result: OnCompleted takes an AsyncCompletion, which says that the operation
returned, that it threw, with the exception, or that a cancellation stopped it. The pipeline asks the strategy before it
makes the result, and it makes the result only for an item that it publishes.

The result type of a strategy is gone with the overloads, in AsyncConcurrencyStrategy<TInput, TResult, TState>, which is
AsyncConcurrencyStrategy<TInput, TState> now, and in the AsyncConcurrencyStrategy<TInput, TState> shorthand, which was
the same type and is not necessary. The remaining three overloads differ in how the strategy reads the input: not at
all, as it stands, or through an inputConverter.

A call that gives no converter needs no edit for this. A call with a resultConverter drops that argument. A custom
strategy changes its base class and its OnCompleted signature, and one that reads results can filter the results stream
instead.

BREAKING, and the break is in SodaFlow.Async.Core 5.0.0, which this release takes: the status that every MapAsync
overload returns is a class where it was a readonly struct, and it extends a new non-generic AsyncMapStatus that carries
IsRunning and Dispose. Items stays on the generic type.

A caller that never reads Items can now hold an AsyncMapStatus and does not have to name the input type. A view model
that shows a busy indicator and disposes the pipeline is the usual case.

Source that names AsyncMapStatus<TInput> needs no edit. Anything compiled against 4.x does, because a struct and a class
are not the same type to the runtime.

4.0.1

Adds the package icon that nuget.org shows beside this package. No source file changed since 4.0.0.

Every package here ships this release together, so the dependency versions move with it.

4.0.0

No API change of its own. This release moves to SodaFlow 4.x, SodaFlow.Async.Core 4.x and SodaFlow.Functional 3.x, and
is a major because taking it obliges a consumer to take those.

Unit is a struct in SodaFlow.Functional 3.0.0, and this package's AsyncConcurrencyStrategy fixes its unused type
parameters to Unit, so an assembly compiled against the old Unit will not bind against this. Recompile rather than mix.

Requires System.ValueTuple 4.6.2, where it required 4.4.0. Nothing here uses it differently: this repository named two
versions of it, one in the shipping projects and one in the test projects, and now names a single version in both. A
consumer does nothing about this; NuGet resolves the higher floor.

3.0.0

No code change. This release exists to move a dependency, and is a major version because of what moving it does to a
consumer.

Dependencies between these packages are now declared as ranges bounded at the next major, so NuGet refuses a pairing
which would fail rather than resolving it and leaving the failure until the code runs. This package now requires
SodaFlow 3.x, SodaFlow.Async.Core 3.x and SodaFlow.Functional 2.x.

That ceiling is why this is not a minor version. Taking this release obliges a consumer to take those majors as well,
and one who names SodaFlow or SodaFlow.Functional directly, or who uses anything removed there, cannot adopt it without
changing their own code. A version they cannot adopt is not a minor one.

2.1.0

Now depends on SodaFlow, the C# API it extends.

MapAsync operates on a Stream<T>, and only SodaFlow's operations produce or consume one usefully, so a consumer always
needed both. Declaring it means one install brings the whole surface instead of the second package being discovered the
first time someone tries to build a graph.

No API change, and nothing to do when upgrading from 2.0.0 beyond taking it.

---

About this package

Runs Task-based work from a stream: each firing starts an operation, successes go to one sink and failures to another,
and a concurrency strategy decides what runs when.

parallelStrategy every firing starts at once queueStrategy one at a time, in order switchLatestStrategy a new firing
supersedes whatever is in flight queuePerGroup one independent queue per key

An operation takes the input, a factory for its answer, and a token, and answers with factory.FromValue (value) or
factory.Construct (() => ...). The second one runs in the transaction that publishes, for a result that holds part of a
graph.

MapAsync returns an AsyncMapStatus<TInput, TResult>: Execute puts one value in and answers with the Task of that value
alone, for an operation that drives a second pipeline; IsRunning is a Cell<bool> that is true while at least one
invocation is actually running, updating glitch-free in the same transaction as whatever caused it to change; Items
lists everything tracked with its status; disposing it tears the pipeline down. IsRunning and disposal live on its
non-generic base, AsyncMapStatus, so code that does not read Items can hold that instead of naming the input type, and
Items lives on AsyncMapStatus<TInput> between the two.

Operations are handed a CancellationToken combining the item's own cancellation with the strategy's. Honoring it is what
makes cancellation take effect on work already started - an operation that ignores it still runs to completion, and
cancellation then only means its result goes unpublished.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
