6.2.0

Requires SodaFlow.Core 6.2.0 or later, which ships in the same release. MapAsync and ListenAsync call members that it
adds.

Added: IsRunningCell on AsyncMapStatus and AsyncListenStatus, and ItemsCell on AsyncMapStatus<T> and
AsyncListenStatus<T>. They are the new names of IsRunning and Items. ItemsCell is the same cell as Items. IsRunningCell
updates only when its value changes, thus each update tells that the pipeline starts to work or stops. IsRunning updates
at each change of the queue, as before. (#598, #622)

Added: AsyncPipeline<TInput, TResult>, which the new MapAsync of the language packages returns. It gives the results as
ResultsStream, and each failure with its input as ErrorsStream. AsyncFailure<TInput> holds the input and the exception.
(#622)

Added: AsyncItem<TInput>.Id, the number of an item in its pipeline. It tells two items with equal values apart. The
equality of two items does not read it. AsyncItem<TInput> also has IEquatable, ==, and !=. (#622)

Added: each Execute has an overload with a CancellationToken, which cancels that one value. Give it the token of the
operation that calls Execute, and a cancellation of the outer item also cancels the inner work that it waits for. (#623)

Added: AsyncPipeline<TInput, TProgress, TResult>, a pipeline whose operation reports its progress. ProgressStream gives
each reported value with the input of its item, as an AsyncProgress<TInput, TProgress>. (#625)

Changed: when the queue of a MapAsync or ListenAsync pipeline grows past 128 items, the pipeline builds its internal
tree and index in one pass. Before, that one admission allocated about 66 KB, or 141 KB with 8 groups of QueuePerGroup,
while it held the transaction lock. It now allocates less than 39 KB in both cases. (#569)

Changed: the scheduling behind the three new strategies of SodaFlow.Async and SodaFlow.FSharp.Async. It adds no public
member to this package. (#575)

Changed: an operation runs in the execution context of the send that gave its value, also where the value waited in a
queue. Before, an operation that waited ran in the context of the item that ended before it. Thus, Activity.Current, the
scopes of a logger, the culture, and each AsyncLocal named a different send. Code that read the context of the earlier
item now reads the context of its own send. The SynchronizationContext does not change: an operation gets the one of the
thread that starts it. (#584)

Fixed: when Dispose of a MapAsync or ListenAsync pipeline failed before it started, for example because a
Transaction.OnStart hook threw, an item whose end failed while that Dispose was in progress could be dropped. The
pipeline stayed live, but the item stayed Running in Items, and a Queue pipeline never started another value. The
pipeline now keeps such an end and tries it again, as it does on a live pipeline. (#541)

Fixed: in a long chain of operations that each call Execute before their first await, an operation could fail with
DeferredChainLimitException where its send caused a second send after the transaction, for example from a
PropertyChanged handler with BindingScheduler.Immediate. Such an operation now starts on the thread pool some levels
before the limit. (#583)

Corrected: the reference page of AsyncMapStatus.Dispose said that a Queued item leaves at its promotion. With
cancelOnDispose, it leaves immediately after the transaction of the disposal. (#576)

Obsolete: IsRunning and Items of the async statuses. Use IsRunningCell and ItemsCell. ItemsCell is the same cell as
Items. IsRunningCell updates only when its value changes, and IsRunning updates at each change of the queue. The next
major version removes the old names. (#599)

6.1.2

Requires SodaFlow.Core 6.1.2 or later, which ships in the same release.

Fixed: a cancellation could be lost while MapAsync or ListenAsync attached to its source. The attach linked the source
in one transaction and listened to cancelAll and cancelMatching in later ones. A second thread that sent a value and
then a cancellation between those transactions started an item that nothing canceled, and the item ran to its end and
published its result. The attach is now one transaction, so no other transaction can come between the link to the
source and the listeners. A MapAsync call inside an open transaction already worked this way. The attach also opens
fewer transactions now.

Fixed: a Transaction.OnStart hook that threw while MapAsync or ListenAsync attached could leave the pipeline linked to
the source. MapAsync threw, but each later value of the source still started an item, and nothing could stop it. A
throw at the start of the attach now leaves nothing linked.

Fixed: after a dispose of a MapAsync or ListenAsync pipeline in the function of Lift, Apply, Merge, or SnapshotLatest,
the transaction committed its values, and then threw InvalidOperationException with a message about a last action. Now
the pipeline sends its disposal after that transaction, as after a dispose in a listener.

6.1.1

Requires SodaFlow.Core 6.1.1 or later, which ships in the same release.

Fixed: a MapAsync or ListenAsync pipeline ran some of its work after a transaction on the thread of that transaction,
also where that thread was at the depth limit of SodaFlow.Core. A chain of about 30 operations, each of which calls
Execute before its first await, comes to that depth. There, a new transaction throws DeferredChainLimitException. Thus,
four things failed. The operation at the end of the chain could not sample a cell or send before its first await, and
each Task of the chain failed. A handleException of ListenAsync that sends to a sink, which the documentation allows,
threw, and that throw ended the process. A Dispose in a transaction that failed canceled no item, and a second Dispose
did nothing. A callback on the token of an item that cancelAll, cancelMatching, a disposal, or SwitchLatest canceled
could not send, and handleException got its throw. Now, at that depth, the pipeline gives the start of an operation, a
report to handleException, the sends of such a disposal, and the cancel of the tokens to the thread pool. It already did
this for an admission, a disposal, and the end of an item. A throw there has no caller, thus it goes to handleException.

6.1.0

Requires SodaFlow.Core 6.1.0, which ships in the same release.

Added: AsyncStrategyTesting, in the SodaFlow.Async.Testing namespace, lets a test call the methods of a custom strategy
without a pipeline. CreateItem makes an item from a value, Track gives an item with its status, CreateState makes the
first state, and Admit, OnCompleted, and OnCanceled call the methods of the same name. Before, a test could not make an
item, because its constructor is internal, and could not call the methods, because they are protected. The section
"Testing a strategy" in the documentation of MapAsync shows a test.

Changed: code that gives a null error to AsyncCompletion.Failed, or a null function to AsyncCompletion.Match,
AsyncCompletion.MatchVoid, or ResultFactory.Construct, now gets ArgumentNullException at the call. On 6.0.0, those
calls kept the null or threw NullReferenceException from inside SodaFlow. Each public member of this package now throws
ArgumentNullException at the call when a reference argument that must not be null is null, and the exception names that
argument. The other members did this already. Code that gives no null argument runs as before.

Added: AsyncListenStatus<TInput> and its base AsyncListenStatus, the status of a ListenAsync pipeline in SodaFlow.Async
6.1.0 and of a listenAsync pipeline in SodaFlow.FSharp.Async 6.1.0. Such a pipeline is a MapAsync pipeline with no
results, whose operation awaits the handler and whose errors go to handleException after the transaction releases the
lock. AsyncListenStatus gives IsRunning and Dispose. AsyncListenStatus<TInput> adds Items and Execute, whose Task has no
result. The two types have no relation to AsyncMapStatus, whose Execute gives a result. Those two packages need this
version.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

Fixed: a custom strategy whose Admit returned a start list that holds null made Send throw a NullReferenceException.
Send now throws an InvalidOperationException that says the start list holds null, as it does for each other start list
that the pipeline refuses.

Fixed: a custom strategy that threw in OnCompleted or OnCanceled, or that returned a start list that the pipeline
refused while an item ended, was reported as a listener that threw. The MapAsyncDeliveryException on errors now says
that the strategy failed, and its InnerException is the exception of the strategy. When that happens in OnCompleted or
after it, the Execute task of the item fails with that report, as it does when a listener throws. Before, the task was
canceled and the result was lost. An item that a cancellation ended still has its task canceled. When the operation
failed and the strategy then failed before the send of that error, the report carries the error as UndeliveredError.
Before, no code got the error. When the strategy fails in each transaction of the end, the
MapAsyncEndNotRecordedException no longer says that a listener threw.

Fixed: AsyncItemsSnapshot.ToString() gave the name of an internal type, which a debugger showed for Items. It now gives
the count and each item with its status, such as "Count = 2: a (Running), b (Queued)", for the first 20 items.

Fixed: after Dispose, each send of the source stream still did work in the pipeline. Items took a new snapshot with the
same contents and IsRunning took its value again, at each send, and the listeners of each ran. Now the pipeline removes
its link from the source stream when the transaction of the disposal ends, so a later send of the source costs what a
send with no listener costs: 208 bytes, where it was 912, and more with a listener on Items or IsRunning. A send in the
transaction of the disposal, after Dispose, and an Execute call after Dispose no longer give Items or IsRunning a new
value either. The Execute task is still canceled. A live pipeline gives each send of its source one more step, which
allocates 80 bytes.

Fixed: Execute, called with no transaction open, threw when the transaction that admits its value failed, for example
because a listener on Items threw. The value was not admitted, and the caller got no Task. In an operation at the
depth limit of SodaFlow.Core, where the admission runs on the thread pool, the Task never ended, and the items of the
operations that waited on it stayed Running. Now Execute gives a canceled Task in both cases, as it does when a
transaction of the caller fails, and handleException gets the exception before the Task ends. When that transaction
committed and an action after the commit threw, such as an action posted with Transaction.Post, Execute threw too,
although the value was admitted and its operation ran. Now handleException gets that exception, and the Task ends
with the item.

Fixed: an operation at the depth limit of SodaFlow.Core that called Execute several times with no await could have
its values admitted in a different sequence from its calls. There, each admission runs on the thread pool, and two
threads of the pool could get the transaction lock in the opposite sequence, so a Queue pipeline could start the values
out of sequence. Now the values are admitted in the sequence of the calls.

Fixed: when the transaction that Dispose opens failed before the disposal started, for example because a start hook
added with Transaction.OnStart threw, the pipeline stayed live: it kept admitting the values of its source and starting
their operations. Dispose threw, or at the depth limit of SodaFlow.Core gave the exception to handleException, and each
later Dispose did nothing. Now such a call leaves the pipeline as it was, and the next Dispose disposes it.

Fixed: after a cancellation that ended waiting items, the pipeline kept the list of those items until a later
cancellation ended a waiting item. With QueuePerGroup or a custom strategy, each item holds its input value, so an
idle pipeline kept every value of the last such cancellation alive. Now the pipeline keeps nothing after it ends the
items.

Fixed: a pipeline with many items in its queue got slower with each item that it took in. Each admission, end, and
start copied the full queue, so the cost of each grew with the length of the queue, and filling or draining a queue cost
time that grew with the square of its length. With Queue and QueuePerGroup, the choice of the next item to start also
read the queue from its start. Now each of these costs about the same at each length of the queue. A cancellation that
ends many queued items in one transaction, through cancelAll, cancelMatching, or Dispose, builds the new queue in one
pass, as it did before, and one that ends a few items of a long queue no longer copies the whole queue. QueuePerGroup
can call the getGroup function fewer times than before, and can use the group that getGroup gave for an item when the
pipeline took the item in. As before, getGroup must give the same group each time for the same value. QueuePerGroup can
also call GetHashCode of the group comparer, which it did before only when a cancellation ended items of more than eight
groups. A strategy still gets every tracked item, in the order in which they arrived, and the behavior of each strategy
is unchanged.

Changed: a pipeline built with cancelOnDispose false no longer sets up the listener that cancels its items at Dispose,
which such a pipeline never uses. Building one allocates about 8,550 bytes, where it allocated about 9,250, measured on
.NET 10. A pipeline built with cancelOnDispose true is unchanged, and Dispose behaves as before for both values.

6.0.0

Requires SodaFlow.Core 6.x, which ships in the same release.

This package's API adds MapAsyncDeliveryExceptionBase, MapAsyncEndNotRecordedExceptionBase, AsyncItemsSnapshot<TInput>,
and AsyncStrategyStep<TInput, TState>, changes what the methods of a custom strategy return and the type of the Items of
a status, moves the types that a strategy reads and returns out of AsyncMapBase, and removes that class, each described
below. A consumer that moves to this version moves to that SodaFlow.Core, whose SampleLazy and HoldLazy changed shape.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: a strategy returns its next state, where it changed its state in place. Admit and OnCanceled return an
AsyncStrategyStep<TInput, TState>, which holds the state for the next call and the items to start, where each returned
only the list of items. OnCompleted returns an AsyncStrategyResult<TInput, TState>, which holds the state, the publish
decision, and the items to start, where it returned an AsyncStrategyResult<TInput>. That type is gone, and its empty
list, AsyncStrategyResult<TInput>.None, is now AsyncToStart<TInput>.None. CreateState still makes the state for one
MapAsync call, and it is now the first state of that call and no longer the only one. Every custom strategy has to
change: return the state it was given where nothing changes, and a new value where something does.

The reason is what happens when a transaction fails. Each of the three methods runs in a transaction, and a listener can
fail that transaction after the call. The pipeline's queue goes back, because it is a cell, but a state object that the
strategy had changed did not, so the two disagreed from then on. The SwitchLatest entry below is one case of it. The
pipeline now keeps the state that each call returns, discards it with the transaction when the transaction fails, and
gives the next call the state from before. Two calls in one transaction still see each other: when a result feeds the
input stream, Admit gets the state that OnCompleted returned. All of this holds for a state that is a value. A strategy
that changes an object inside its state and returns the same object keeps that change after a failure, so make the state
immutable.

Two warnings in the documentation go away with it. A second call for the same end, after a listener fails the first,
gets the state that the first call got, where it used to get a state that the first call had changed. And an Admit whose
transaction fails leaves nothing behind in the state. A strategy that only reads its arguments needs no handling for
either. The cost is one small object for each call of a strategy method.

BREAKING: AsyncMapStatus<TInput>.Items is a Cell<AsyncItemsSnapshot<TInput>>, where it was a
Cell<IReadOnlyList<AsyncItem<TInput>>>. AsyncItemsSnapshot<TInput> is a new type, and it implements
IReadOnlyList<AsyncItem<TInput>>, so code that samples Items, or listens to it and reads the list, compiles as it is.
Code that names the type of the cell has to change: a variable, field, or parameter of type
Cell<IReadOnlyList<AsyncItem<TInput>>> becomes Cell<AsyncItemsSnapshot<TInput>>, because a cell of one type does not
convert to a cell of another.

The reason is the cost of keeping Items current. Each update of the queue copied the whole list into a new array for
Items, whether or not any code read it, so a pipeline that read only IsRunning paid for the copy too. A snapshot now
makes its array at the first read and keeps it for the reads after that, so an update that nothing reads copies nothing.
With the Queue strategy and 1,000 waiting items, an update and its cancel allocate 30,784 bytes where they allocated
46,776, and filling such a queue allocates 6.5 MB where it allocated 10.5 MB, measured on .NET 10. A queue of a few
items sees no difference, and a first read costs about what the copy did.

Read the snapshot through its own type where you can. A foreach on a variable of type AsyncItemsSnapshot<TInput> uses a
struct enumerator, allocates nothing, and goes through no interface. It costs close to what a foreach on an array costs,
but not the same. A loop over the index of the snapshot type allocates nothing either, but it costs more than that
foreach, and more than such a loop over the old array did. A read through
IReadOnlyList<AsyncItem<TInput>> gives the same items, but each call goes through the interface. On .NET 10, a second
read of one snapshot that way costs more than a read of the old array did: a foreach allocates an enumerator, and a
foreach or a loop over the index takes longer. A bad index throws ArgumentOutOfRangeException either way, as the old
array did through IReadOnlyList.

A snapshot that you keep after you read it holds only its items. One that you keep and never read also holds the
pipeline's own record of each item at that update, with the item's cancellation source, until you read it or let it go.

AsyncCompletion.MatchVoid also changes while this surface is open: its two handlers are required, as the handlers of
Match are. It accepted null for an end with no handler, which let a strategy read one end and skip the other, and Match
is the only path to the data so that a strategy cannot. Pass a handler that does nothing for an end to ignore on
purpose.

BREAKING: AsyncQueuedItem, AsyncToStart, AsyncTrackedItem, AsyncCompletion, AsyncStrategyStep, and AsyncStrategyResult,
the types that a strategy reads and returns, are public types of the SodaFlow.Async namespace, where they were protected
internal types nested in AsyncMapBase. A custom strategy in another assembly can now keep an item in its state, as the
documentation of Admit and the async guide tell it to. The state type is a type argument of the base class of the
strategy, and a protected type cannot appear there, so a strategy over Maybe<AsyncQueuedItem<Unit>> failed with CS0122,
and an F# strategy could not name the type in its base type at all. Only this package can make an item or a tracked
item, because their constructors stay internal. A strategy that names the types without a qualifier, as a subclass of
AsyncMapBase could, compiles the same. One that wrote AsyncMapBase.AsyncQueuedItem<T>, or the same for another of the
types, drops the AsyncMapBase qualifier.

BREAKING: AsyncMapBase is gone. It was a public abstract class with no member that a consumer could use, and it was the
base class of AsyncConcurrencyStrategyBase<TInput>, and so of every strategy. AsyncConcurrencyStrategyBase<TInput> now
derives from object, and its internal constructor still means that only this package can derive from it directly. A
strategy that derives from AsyncConcurrencyStrategy<TInput, TState> compiles the same. Code that names AsyncMapBase, for
example to test the type of a strategy, names AsyncConcurrencyStrategyBase<TInput> in its place.

Fixed: AsyncQueuedItem.Cancel() on an item with the Queued status ends the item, as its documentation said and as a
cancellation stream does. The cancel only marked the item: it stayed in Items with the Queued status and in the list
that each method of the strategy gets, OnCanceled did not run for it, and the Task of its Execute call did not end
before the disposal of the pipeline. A strategy that refused each value, the documented way, left one entry in the
queue for each one. Now the item ends in a transaction after the transaction of the cancel, and the Queued items that
one call of a strategy cancels go to one OnCanceled call. A cancel of a Queued item with no transaction open ends the
item in a transaction that the call opens. The Task of a refused Execute value now ends at the commit of that end,
which is after the transaction of the admission.

Added: AsyncQueuedItem.IsCancelRequested, which is true when a cancellation holds the item: one that committed, or one
that the open transaction asked for. A strategy that reads the tracked items uses it to ignore an item that it
canceled, such as an item with the Running status whose operation did not stop yet.

Changed: an operation now starts after the transaction that started it has released the transaction lock, on the same
thread. Before, the code of an operation up to its first await ran inside that transaction, which holds the lock that
every thread needs to start a transaction. Slow synchronous work there stalled every thread's transactions for as long
as it ran, and code there that waited on another thread which needed a transaction, such as a dispatcher call that
touches the graph, deadlocked. The documentation already said that an operation runs outside any transaction, and now
all of it does.

The operation still starts inline, without a hop to the thread pool, and an operation that completes synchronously
still delivers its result. It starts only if the transaction got as far as before, so a transaction that fails earlier
still starts nothing. A call to Execute from the start of an operation now finds no transaction open and sends its
value immediately, where it used to defer it.

Fixed: canceling many items at once cost time that grew with the square of their number. Each end found its item by
searching the whole queue, and the removal of the ends searched the list of ends again for every item, with a closure
for each. A cancelAll or cancelMatching on a long queue ends every item in it together, and with a Queue strategy and
1,000 waiting items the cancellation alone took 1,850 us on .NET 10 and 5,151 us on .NET Framework 4.7.2. A search for
more than a few items now builds one dictionary or set and looks each item up in it, and a search for a few still reads
the queue directly and allocates nothing, so the same cancellation takes 271 us and 543 us. AsyncQueueBenchmarks in
SodaFlow.Benchmarks measures it. Item ids are still Guids, so nothing about AsyncQueuedItem changes.

Fixed: with QueuePerGroup, a cancellation that ends many waiting items at once cost time that grew with the square of
the number of groups. For each canceled item, the strategy searched the queue again for a running item of its group and
for the next item to start, and it allocated a closure for each item. It now finds each group once and makes one pass
over the queue, with a dictionary when the cancellation covers more than a few groups. With 1,000 groups, each running
one item with one more waiting, a cancelMatching of the 1,000 waiting items read the group of an item 501,500 times and
took 5.3 to 7.1 ms on .NET 10; it now reads 2,000 and takes 0.5 to 1.1 ms. Which items start does not change. A
cancellation of a running item reaches the strategy on its own, and it still reads the group of each running item.

Each value that MapAsync admits allocates less: 6,160 bytes where it allocated 6,736, measured on .NET 10 with an
operation that returns a Task that has already completed, for the Parallel strategy and the Queue strategy alike. Four
costs go. The pipeline makes a linked cancellation source for the operation only when the strategy gives a token of its
own, where it made one for every item. A start that has already completed gets no continuation to watch for a fault;
one that has not still does, so a fault still reaches handleException. An item starts from an action that runs when
the transaction that promoted it commits, where a posted action opened a transaction of its own for each start. And the
queue keeps one copy of each item, where it kept two. The time of an admission does not change.

One thing you can see follows from the first. When the strategy gives no token, which is so for each strategy in the
library, the operation gets the item's own token. An exception from a callback registered on that token now reaches
handleException in one AggregateException, where the linked source wrapped it in a second one. Flatten gives the same
exceptions as before.

Fixed: a listener that threw while the pipeline delivered an outcome could lose the result, blame the operation, and
stop the pipeline. A delivery is one transaction that sends the result or the error and edits the queue, but it also
completed the Execute task and disposed the item's cancellation source, and a listener that threw failed the transaction
without undoing either. The throw then reached the code that ran the operation, which took it for the operation's own
failure: it ended the item a second time and sent the listener's exception on errors. If a listener on errors threw as
well, the exception went unobserved, the item stayed Running for good, a Queue strategy never started the next item, and
Dispose threw ObjectDisposedException, because it canceled a source that the failed delivery had already disposed. The
task and the source now change only when the delivery commits. A delivery that fails runs again without delivering
anything, so the item ends and the next item can start. The listener's exception then goes out on errors in a
transaction of its own, wrapped in a MapAsyncDeliveryException, so a handler can tell it from an operation's failure.
That type comes from the language package: SodaFlow.Async and SodaFlow.FSharp.Async each derive their own sealed
MapAsyncDeliveryException from the new abstract MapAsyncDeliveryExceptionBase, whose constructors are internal so that
only they can, and give the pipeline a function that makes it. When the outcome that was not delivered was itself an
exception, from the operation or from a Construct function, the report carries it in UndeliveredError, since neither
errors nor the Execute task received it. The Execute task of the item, if it has one, fails with the same
MapAsyncDeliveryException. If that second attempt or that report throws too, both exceptions go together in an
AggregateException to the handleException that MapAsync now takes; see the SodaFlow.Async and SodaFlow.FSharp.Async
notes. An operation that ends inside a transaction now has its outcome delivered once that transaction releases the
transaction lock, rather than among its posted actions, so a failed delivery no longer comes out of that transaction.

Fixed: a transaction that fails no longer cancels anything. The pipeline listens to cancelAll and cancelMatching, and
its listener canceled the tokens of the matching items, and ended the queued ones, while the transaction that fired the
stream was still open. When something later in that transaction threw, the graph went back to where it was, but the
operations were already canceled and the queued items were already gone, although no cancellation had committed. The
listener now only selects the items, and the cancel runs as a posted action, which a transaction runs once it has
committed and discards when it fails. Two things follow from running after the commit. An item that ends in the same
transaction as its cancellation, as when the cancellation stream is made from results, has had its cancellation source
disposed by then, and the cancel passes over it. And an exception from a callback registered on an operation's token no
longer fails the transaction that asked for the cancel, which has already committed: every selected item is still
canceled, and the exception goes to handleException. Before, that exception stopped the cancel at the first item whose
callback threw. For cancelMatching, the comparison of input values still runs in the transaction, so a throw from an
Equals or GetHashCode of yours fails that transaction and cancels nothing.

Not changed: disposal. A status disposed with cancelOnDispose cancels as it did before, without waiting for a commit,
because a transaction that fails does not undo a disposal.

Fixed: a transaction that fails no longer cancels the run in flight of a SwitchLatest pipeline, or loses its result. A
strategy's Admit runs in the transaction of the input stream, and SwitchLatest did two things there that are outside the
graph: it canceled the run that the new value replaces, and it recorded the new value as its current run. When something
later in that transaction threw, the value was not admitted, but the old run had lost its token, and the strategy held a
value that the pipeline did not. The old run then ended as one that a newer run had replaced, and nothing was published
for it, whether or not its operation honored the token. Two changes fix it. Cancel on a tracked item, which is how a
strategy cancels, now waits for the commit when a transaction is open, as the cancellation streams do above, and a
transaction that fails cancels nothing. That covers a custom strategy that cancels in Admit, OnCompleted, or OnCanceled.
And the state of SwitchLatest goes back when the transaction fails, as the state of every strategy now does: see the
BREAKING entry above.

Three things follow from a cancel that waits. Inside the hook that asked for it, the item's token does not read as
canceled yet. An exception from a callback registered on that token goes to handleException, because the transaction has
committed by then: before, a send to a SwitchLatest pipeline threw it, and the new value was not admitted. And the
pipeline now reads the token again when an operation is about to start, so an item canceled between its promotion and
its start ends as canceled with no call to its operation. That keeps a strategy that cancels a value and starts it in
one call from running anything, as before, and it also stops a call that used to be made with a token already canceled:
a queued item that a cancellation stream ends in the same transaction that promotes it.

Changed with it: the Task of an Execute value that a strategy refuses, or that arrives after a disposal, is canceled
when the transaction of its admission commits, as every other answer of such a Task is given. It was canceled inside
that transaction, so a listener in the same transaction could find the Task complete before the commit. The outcome is
the same. Where that transaction fails, the release of the admission cancels the Task, as it already did for a value
that the strategy starts.

Added: MapAsyncImpl takes an optional cancelMatchingComparer, which the pipeline gives to the set it builds from each
send of cancelMatching, where it always used EqualityComparer<TInput>.Default. Null keeps that default. SodaFlow.Async
gives it as the last parameter of each MapAsync overload, and SodaFlow.FSharp.Async as
mapAsyncWithCancelMatchingComparer and mapAsyncWithInputConverterAndCancelMatchingComparer.

Changed: an Execute in a transaction whose body throws now cancels its Task and admits nothing. Execute defers its value
into the post queue of the open transaction, with a release that cancels the Task. SodaFlow.Core 6.0.0 makes a throw
from the body of a transaction fail that transaction, where it used to close it, so the post is discarded and the
release runs, as they already did when a listener threw while the transaction propagated. The same now holds for an
Execute inside a posted action whose own transaction fails, which the core used to let through. The 5.0.0 notes below
say that a throw from the body still admits the value; that describes 5.0.0.

Fixed: Dispose inside an open transaction now cancels, and Dispose inside a listener callback no longer throws. Dispose
sends on a private trigger, a listener on it cancels the tracked items, and Dispose used to remove that listener, with
the two on the cancellation streams, as soon as it had sent. With no transaction open the send is a transaction of its
own, so the listener ran first. Inside an open transaction the send waits for that transaction to close, and by then the
listener was gone: the pipeline was disposed, nothing was canceled, and its operations ran on with live tokens. A second
Dispose does nothing, so nothing could cancel them afterwards either. The listener now removes the three listeners
itself when the trigger arrives, and then cancels. A transaction that fails before the trigger arrives discards the
send, so Dispose then sends the trigger again once that transaction has released its lock. Inside a listener callback,
where a send is not allowed, Dispose used to throw InvalidOperationException and fail the transaction of whoever sent;
it now sends nothing there and posts the trigger instead. The transaction runs the post after it commits and before it
releases its lock, so no transaction on another thread can end a running item first and have the strategy start a queued
one after the disposal. If that transaction fails, the trigger goes once it has released its lock, and there another
thread can come first. A disposal therefore cancels whether the transaction it was called in commits or fails, because a
transaction that fails does not undo a disposal: at the close of that transaction where it can, and straight after it
otherwise. A status disposed without cancelOnDispose sends nothing and removes its listeners at once, as before.

Changed: the pipeline no longer leaves an exception in a task that nobody observes. An exception that escaped the code
that runs an operation used to be thrown again in a continuation that nothing awaited, which made it an unobserved task
exception, and that ends the process on .NET Framework when ThrowUnobservedTaskExceptions is on. Such an exception now
goes to handleException. A throw from handleException itself is sent to the thread pool, where it ends the process, as a
throw from the handler of a timer system does.

A custom strategy can now be called twice for the same end, OnCompleted or OnCanceled: once in the delivery that failed
and once when it runs again, whose publish decision is ignored. The first call's decision is discarded with its
transaction, but any change it made to the strategy's state stays. The built-in strategies decide from the queue and
give the right answer on the second call.

Fixed: a long queue of operations that complete synchronously no longer overflows the stack. An operation whose task is
already complete when it returns delivers its result at once, and with Queue, QueuePerGroup, or any strategy that starts
the next item when one ends, that delivery starts the next waiting item, whose operation completes and starts the one
after it. Each of those ran inside the call for the item before it, about ten stack frames an item, so releasing the
first item of a long queue ended the process with a stack overflow, which no code can catch: 800 waiting items were
enough on a main thread. The pipeline now runs those starts and deliveries one after another, in a loop on the same
thread, so the stack stays the same depth however long the queue is. Each operation still starts inline, on the thread
that delivered the item before it, and the starts and the results come in the same order as before, also where one end
starts more than one item. Work that the code of an operation starts is not held back for the loop, so an operation that
calls Execute on another pipeline and waits for its task still gets the result.

Fixed: an operation that calls Execute before its first await no longer hangs the pipeline when such calls nest deep
enough to reach the depth limit of the core, 32 levels. An operation starts after the release of the transaction that
admitted it, on the same thread, so each such call admits the next value one level deeper, and at 32 levels SodaFlow
refuses a new transaction on that thread. A chain of 31 calls reaches the limit where the innermost operation ends with
no await, and a chain of 32 where it awaits first. The end of the item at that depth could not open its transaction, and
neither could an Execute there, which threw DeferredChainLimitException into the operation. The item stayed Running, so
each operation above it waited for good, and handleException got an AggregateException of two
DeferredChainLimitExceptions whose text is about Transaction.Post. A Dispose at that depth marked the pipeline as
disposed and then threw, so a second call did nothing and the pipeline stayed live. The published 5.1.0 ran such a chain
1,000 levels deep. At that depth, the pipeline now does the admission, the end of the item, or the disposal on the
thread pool, where the depth starts again, so a chain of any depth finishes. Past the limit, the inner operation starts
on a thread of the pool and not on the thread of the call, and an operation that calls Execute with no end does not
stop: it goes on, 32 levels at a time. On the pool, the end of an item goes ahead of every admission still waiting
there, in this pipeline or another, so an operation that calls Execute more than once without awaiting does not leave
items tracked behind new work. Below the limit, nothing changes, and a new transaction at the limit still throws for
each other caller.

Fixed: an item whose end fails twice no longer stays in the pipeline for good, and its Execute task now ends. When a
listener throws while the pipeline delivers an outcome, the pipeline ends the item again in a new transaction that
publishes nothing. When that second transaction failed too, for example because a listener on Items threw on each edit
that removed the item, both exceptions went to handleException in an AggregateException, and nothing more happened. The
item stayed in Items, IsRunning stayed true, an Execute task for the item never finished, errors got no report, and with
Queue the items behind it never started. Nothing tried the end again after the cause went away. Now errors gets the
report as for any other delivery that fails. An Execute task fails at once with the new
MapAsyncEndNotRecordedExceptionBase, whose inner exception is the report, whether or not the outcome was published. It
never cancels, so the caller can see that the item stays in Items. Each language package derives a sealed
MapAsyncEndNotRecordedException from it, with a Report property of that package's MapAsyncDeliveryException type. Where
the second transaction commits, an Execute task still fails with the report where the outcome was published, and is
canceled where it was not. While the failure lasts, the item stays in Items, and the pipeline tries to end it again
after each later transaction of the pipeline: an admission, a cancellation, the end of another item, or Dispose. A retry
publishes nothing and calls OnCompleted or OnCanceled again, so a failure that clears frees the item, and the strategy
goes on from there. handleException gets at most three exceptions for one such end: the first failure and the first two
retries that fail. Dispose makes one last attempt and then drops the end.

Fixed: the code that a cancellation runs no longer runs with the transaction lock held. CancellationTokenSource.Cancel
runs the callbacks registered on the token on the thread that calls it, and a callback that completes an await in an
operation runs the rest of that operation there too, such as the cleanup in a catch for OperationCanceledException. The
pipeline called Cancel inside a transaction: for cancelAll, cancelMatching, and a strategy's Cancel, which is how
SwitchLatest replaces its run, in the posted action that runs after the commit and before the lock is released, and for
a disposal with cancelOnDispose, inside the listener callback of the disposal. So that code ran holding the lock, and a
transaction on any other thread waited until it finished: a cleanup that waited on such a thread waited forever. Inside
the disposal's callback a send from it threw. The documentation already said that an operation runs outside any
transaction. The pipeline now records the cancellation at the same point as before, while the transaction still holds
the lock, and cancels the tokens once the transaction has released it, so that code runs with no transaction open on
the thread that canceled. The record is what the pipeline reads to decide that an item does not start and does not
publish, so those guarantees keep the order they had. An operation that polls its token sees the cancellation a moment
later than before, after the commit rather than at it.

Fixed: a cancellation that committed while a finished operation waited for the lock no longer lets its result through.
When an operation returned, the pipeline read its token to decide whether the item had been canceled, and then took the
lock to deliver the result. A cancelAll, cancelMatching, or Dispose that committed on another thread between those two
steps canceled the token too late: the delivery went ahead and published the result, which broke the rule that a
cancellation stops the result even of an operation that ignores its token. The same happened for an Execute task, which
completed with the result instead of being canceled. The delivery now reads the record of the cancellation again once it
holds the lock, so a cancellation that committed first always wins, and the item ends as canceled.

Fixed: a callback on an operation's token that throws during a disposal no longer stops the disposal. With
cancelOnDispose, the disposal canceled the items one after another with nothing to catch a throw, so the first callback
that threw ended the loop, failed the transaction that disposed, and came out of Dispose. The items after it kept live
tokens, and since the listener that cancels had already removed itself, nothing canceled them later: a queued item could
then start after the disposal, when the running item before it ended. cancelAll and cancelMatching already caught such a
throw. A disposal now records the cancellation of every item first, which keeps every queued item from starting, and
then cancels each token on its own, with the exceptions going together to handleException. Dispose no longer throws for
them.

Changed: a strategy that names one item twice in a list of items to start, or names an item that is already running,
now gets an InvalidOperationException, as a strategy that names an item the pipeline does not track already did. Before,
the pipeline started such an item again. An asynchronous operation ran twice for one value, and a synchronous one ran
once, after which the second start found the item's cancellation source disposed and handleException got an
ObjectDisposedException. The pipeline now checks the whole list before it promotes or starts any item in it, so a list
that it refuses starts nothing. A list from Admit fails the transaction of the send that admitted the value, which
discards the queue edit and the state that Admit returned, and the exception comes out of that send. A list from
OnCompleted or OnCanceled has no caller to throw to: it fails the delivery, the second attempt asks the strategy again,
and when that fails too, both exceptions go to handleException in an AggregateException and the item stays in Items
until a later retry ends it.
Naming a queued item that a cancellation holds is still allowed, and its start still ends it as canceled.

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

No public API change. Adds the internal path that two new Execute overloads use: the one for a Cell<Maybe<TInput>> in
SodaFlow.Async 5.1.0, and the one for a Cell<'TInput option> in SodaFlow.FSharp.Async 5.1.0. That path reads an optional
input in the transaction of the send, and admits nothing where the input is missing.

The pipeline now holds an internal completion type for each Execute call, where it held a TaskCompletionSource<TResult>.
Thus, the Task of a call can have a type that is not TResult, and the pipeline sets it in the transaction that
publishes, with no added continuation. The Execute overloads that were here before behave as they did.

The project now compiles as C# 14, and its internal code uses it: primary constructors, and collection expressions in
place of arrays and lists that the code made by hand. No public type changes. Each kind of collection expression here
was compiled and read back, and none makes more objects than the code before it. The tests give the same results before
and after.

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

Execute lives on a new AsyncMapStatus<TInput, TResult>, which extends AsyncMapStatus<TInput>, and MapAsyncImpl answers
with that type. Thus, the count of the type parameters a caller keeps says what that caller does: the non-generic
AsyncMapStatus for IsRunning and the disposal, AsyncMapStatus<TInput>
for Items also, and AsyncMapStatus<TInput, TResult> for Execute also. AsyncMapStatus<TInput> is no longer sealed for
this, and its constructor is private protected, thus no code outside this assembly can extend it.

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
threw. OnCanceled reads the items that a cancellation ended. The signature of OnCompleted is the signature of the
release before this one: one AsyncQueuedItem, one AsyncCompletion, and the queue. AsyncStrategyResult keeps its boolean
Publish property.

A cancellation is what makes a list necessary. One send of cancelAll or of cancelMatching can end more than one item at
one instant: each Queued item that it removes, and each Running item whose operation observes its token. Before this
release, one call for each of them asked the strategy to decide again, and the queue took an edit for each one. Each of
those decisions read a queue that held the other items which end at the same instant, thus a strategy started an item
that was about to end. OnCanceled gets all of them in one call, over the queue that all of them leave.

OnCanceled makes no publish decision, because a canceled item sends nothing to the results stream and nothing to the
errors stream. Thus, it returns the items to start, as an IReadOnlyList<AsyncToStart<TInput>>, which is what Admit
returns. Give AsyncStrategyResult<TInput>.None for no items. A strategy starts the next Queued item here, where a
cancellation makes a position free. A strategy that holds a reference to its current run clears that reference here
also.

OnCompleted reads one item and never a list. A stream carries one value for each transaction, thus one such end is the
most that a transaction can hold. The edit of the queue for that end is in the transaction that sends it, or a graph
that reads Items and results together sees two instants where the pipeline made one. A caller that wants a result for a
batch of inputs asks for that in the types: one MapAsync from TInput to a list of TInput, and a second from that list to
a list of results. MapAsync is TInput to TResult, and it does not model two results at one instant.

AsyncCompletion has two ends now, Succeeded and Failed, and Match and MatchVoid take two handlers. A cancellation is not
one of those ends: it goes to OnCanceled, which reads the items alone, because a canceled end carries nothing to read.

A custom strategy adds OnCanceled. The compiler asks for it, because the method is abstract: a default that starts
nothing makes a queue stall where a cancellation ends the item that runs. A strategy that starts the next Queued item
must also test the queue in OnCanceled, because more than one item can end at one instant: Queue in this library starts
nothing while an item is Running, and QueuePerGroup starts one item for each group that becomes free.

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

BREAKING: the operation of a MapAsync call is a MapAsyncOperation<TInput, TResult> delegate, where it was a Func<TInput,
CancellationToken, Task<TResult>>. It takes a third argument, a ResultFactory<TResult>, and answers with what that
factory makes:

resultFactory.FromValue (value)        a value the operation has resultFactory.Construct (() => .) a function the
pipeline calls

The second one is the cause for the change. The pipeline calls that function in the transaction that sends the result,
so a result that holds a cell, a stream, or a view model built out of them comes into existence in that transaction. An
operation runs outside a transaction and cannot do that for itself.

Keep such a function short, because it holds the transaction while it runs, and put no effect in it that matters outside
the value it returns: the pipeline calls it only for an item that it publishes, and a strategy can decide not to
publish. A throw from it goes to the errors stream in place of a result.

A lambda takes the third parameter and compiles. A stored Func does not convert to the delegate and needs its own edit.

BREAKING: Admit and OnCompleted take one more argument, the queue of the pipeline: each item that it tracks, Queued or
Running, in the sequence of their admissions, as an IReadOnlyList<AsyncTrackedItem<TInput>>. An entry holds the
AsyncQueuedItem that the strategy received at the admission, which is the same instance, and the status of that item
now.

A strategy that schedules on the sequence alone thus keeps no queue of its own. Two limits decide what the next item is:
in Admit the list does not hold the value that the pipeline admits now, and in OnCompleted it holds no item that ends
now. It does not change while the call runs, and an item that the call starts is Queued in it.

Each custom strategy takes the new parameter, also one that does not read it.

Queue and QueuePerGroup in this library read that queue now and hold no queue of their own. Their behavior does not
change - the same sequence, the same treatment of an item that a cancellation removed before its turn - and a
measurement of 5,000 items through each one gives the same time as before, in one group and in 500 groups. The state
type of Queue is gone with its queue, and the state of QueuePerGroup holds the group comparer alone.

BREAKING: a strategy no longer reads a result. OnCompleted takes an AsyncCompletion - the operation returned, it threw,
with the exception, or a cancellation stopped it - in place of an AsyncOutcome<TStrategyResult>. The pipeline asks the
strategy first and makes the result after, and only for an item that it publishes, which is what the paragraph above
describes.

The result type of a strategy existed to carry that value, so it is gone with it:

AsyncConcurrencyStrategyBase<TInput, TResult>
becomes AsyncConcurrencyStrategyBase<TInput>
AsyncConcurrencyStrategy<TInput, TResult, TState>
becomes AsyncConcurrencyStrategy<TInput, TState>

MapAsyncImpl loses its TStrategyResult and its resultConverter with them. None of the strategies in this library read a
result, and a strategy that wants to select what reaches a consumer can filter the results stream instead.

BREAKING: AsyncMapStatus<TInput> is a class, where it was a readonly struct, and it now extends a new non-generic
AsyncMapStatus that carries IsRunning and Dispose. Items stays on the generic type, because only that part depends on
the input type.

The point of the split is the caller that never reads Items. It can hold an AsyncMapStatus and does not have to name the
input type to do it - a view model that shows a busy indicator and disposes the pipeline is the usual case.

Source that names AsyncMapStatus<TInput> and reads its members needs no edit. Anything compiled against 4.x does,
because a struct and a class are not the same type to the runtime, which is what makes this a major. Two smaller changes
come with the type: the value is a reference now, so default (AsyncMapStatus<T>)
is null where it was a zeroed value, and two of them compare by reference where they compared field by field.

4.0.1

Adds the package icon that nuget.org shows beside this package.

One expression in MapAsyncUtility is written on a single line where it was split across two. Nothing else changed, and
nothing behaves differently.

Every package here ships this release together, so the dependency versions move with it.

4.0.0

No API change of its own. This release moves to SodaFlow.Core 4.x, and is a major because taking it obliges a consumer
to take that.

Nothing in this package's own code changed but its layout: file-scoped namespaces in place of braced ones, which moves
every line left by four columns and alters no behavior.

Requires System.ValueTuple 4.6.2, where it required 4.4.0. Nothing here uses it differently: this repository named two
versions of it, one in the shipping projects and one in the test projects, and now names a single version in both. A
consumer does nothing about this; NuGet resolves the higher floor.

3.0.0

No code change. This release exists to move a dependency, and is a major version because of what moving it does to a
consumer.

Dependencies between these packages are now declared as ranges bounded at the next major, so NuGet refuses a pairing
which would fail rather than resolving it and leaving the failure until the code runs. This package now requires
SodaFlow.Core 3.x, where it required 2.x before.

That ceiling is why this is not a minor version. Taking this release obliges a consumer to take SodaFlow.Core 3.x as
well, and one who names SodaFlow.Core directly, or who uses anything removed there, cannot adopt it without changing
their own code. A version they cannot adopt is not a minor one.

2.0.1

Adds the release notes below. 2.0.0 shipped without any, because the mechanism that reads them from a file landed after
that version was tagged. No code change since 2.0.0.

2.0.0

No public API change. Major because this assembly calls SodaFlow.Core's internals, and 2.0.0 of the core renamed them:
ListenWeakImpl became ListenImpl, while ListenImpl kept its name and changed meaning from the strong listener to the
weak one.

That makes the pairing load-bearing in both directions. Against a 1.0.0 core this version throws MissingMethodException;
a 1.0.0 of this package against a 2.x core binds to the strong listener instead and roots the whole async pipeline for
good. Upgrade the two together.

---

About this package

The engine behind MapAsync: the tracking, the concurrency strategies and the AsyncMapStatus a caller holds, which is
non-generic for IsRunning and the disposal, generic in the input type for the tracked items also, and generic in the
input type and the result type for Execute also. An operation uses Execute to drive a second pipeline. An operation
answers with a MapAsyncResult, which carries a value or a function that this engine calls in the transaction that
publishes. Not installed directly - take SodaFlow.Async for C# or SodaFlow.FSharp.Async for F#, both of which bring it
with them.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
