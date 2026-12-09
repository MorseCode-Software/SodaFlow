5.1.0

Requires SodaFlow.Core 6.1.0, which ships in the same release.

Existing code can see a different result, mostly in tests. A read of Value, or a call of CanExecute, with no handler
attached now gives the value of the cell, and not one that the scheduler holds in its queue. And with a scheduler that
holds its posts, the first handler links the bindable only after that queue runs: attach the handler, run the queue
once, and then send. One rule is not new, but is now written down: a listener must not wait for the UI thread inside a
transaction, as one that calls Dispatcher.Invoke does. Any transaction that the UI thread opens, such as a command that
sends or a set of a two-way Value, deadlocks with it, in 5.0.0 as in this version. Post the work to the UI thread and do
not wait for it.

A bindable listens to its cell only while its event has a handler: PropertyChanged for a value, CanExecuteChanged for a
command. Before, each bindable listened from its construction until its disposal, also when no binding used it. WPF and
Avalonia attach one handler for each source object, and the bindings to that object share it. Thus, a bound property
behaves as before.

The first handler puts the link in the batch of its scheduler, and the last handler puts the unlink there. The first
link or unlink that waits posts the batch through IBindingScheduler.Post, and each one that comes before the batch runs
joins it. Thus, a view that shows or hides a thousand bindings in one turn costs its message loop one item, not a
thousand. The batch samples each cell in one transaction, on the binding thread, and raises the event of each bindable
whose sample differs from the last value that it gave. Thus, a binding that read before it attached, or while the link
was in the queue, loses no update. A throw from one handler does not stop the events of the other bindables of the
batch. It comes out of the batch after them, and two or more come out together in an AggregateException. Before, each
came out of a post of its own. The batch opens its transaction only when no transaction on a different thread holds the
lock. Otherwise the batch returns, and the thread that holds the lock posts it again, one time, when it releases the
lock. Thus, the binding thread goes on with its message loop and never waits for the link. With a view that only shows
values, a listener that calls Dispatcher.Invoke no longer deadlocks at the first binding.

Attaching or removing a handler takes no lock and waits for nothing, with any scheduler. Thus, a binding engine that
attaches a handler while it holds a lock of its own cannot deadlock with a transaction that waits for that lock. WPF
holds the lock of its weak-event table while it attaches. A scheduler that runs a post inside the call when no
transaction is open, as BindingScheduler.Immediate does, runs the link inside the attach. When a transaction on a
different thread holds the lock, the link returns, and that thread posts the link when it releases the lock. Thus,
SodaFlow can now call IBindingScheduler.Post on a thread that is not the binding thread. IBindingScheduler.Post now says
that an implementation must run the action on the binding thread. BindingScheduler.Immediate runs it on the calling
thread.

While the posted link is in the queue, Value and CanExecute give the last value that the bindable gave, or the value at
its construction, and wait for nothing. Thus, a binding engine that reads right after it attaches, as WPF does, does not
wait for a transaction on a different thread. A bindable built inside a transaction takes its value at construction when
that transaction closes, and a read on a different thread before the close waits for it.

While no handler is attached, Value is read by pull: each read samples the cell. CanExecute does the same. A sample
waits for a transaction that is open on a different thread, as a set of Value already does. A set of a two-way Value
with no handler sends the value when it is not equal to the sample of the cell. A disposed bindable gives the last value
that it gave.

The costs, measured on .NET 10: a read with a handler costs what it did in 5.0.0, a few nanoseconds and no allocation. A
read with no handler samples the cell, about 50 to 60 ns and 104 bytes, where 5.0.0 answered in about 4 ns. Attaching
the first handler and removing the last, a link and an unlink, cost about 0.9 to 1 µs and 1,066 bytes together through
BindingScheduler.Immediate, which runs each batch with one link, where 5.0.0 paid about 50 ns. In a batch of a thousand,
through a scheduler that queues, they cost about 0.56 µs and 550 bytes for each bindable. Measured on Windows, attaching
a handler to each of a thousand bindables takes about 1.1 to 1.3 ms through a WPF dispatcher, and about 1.2 ms through
Avalonia, where one item of the message loop for each link took about 12 ms and 3 ms. Detaching them takes about 0.25 ms
on both. A bindable that no binding uses costs about 130 ns and 376 bytes to create and dispose, where 5.0.0 took about
550 to 600 ns and 657 bytes; with one handler, through BindingScheduler.Immediate, about 0.85 to 0.95 µs and 1,130
bytes, where 5.0.0 took about 0.55 to 0.6 µs and 657 bytes.

The message of a command that refuses its parameter names the type of the parameter that the binding supplied, or
says null: "The command parameter must be of type System.Int32, but it is System.String." Before, it named only the
type that the command needs, thus the author of the XAML could not see which binding gave the incorrect value.

5.0.0

Requires SodaFlow.Core 6.x, which ships in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: IOneWayToSourceBindableValue is gone, with the write-only value behind it. That value kept the last value
the view wrote and had no cell to correct it from. When the graph refused a write, the value went on holding what the
graph refused, and its equality test then dropped every retry of the same value, so the view was stuck until it wrote
something else. The two-way value has no such state: it refreshes from its cell after every write, so a refused write
leaves it showing what the graph holds. A value the view writes and also shows is a two-way value on a CellSink, or
on a Cell with a StreamSink for the edits. Something the view only sends is a bindable action whose CommandParameter
carries the value.

BREAKING: ITwoWayBindableValue<T> derives from IReadableBindableValue<T> and IWritableBindableValue<T>, where it derived
from IOneWayBindableValue<T>. A two-way value no longer converts to IOneWayBindableValue<T>, so code that gets that type
knows that no binding writes the value. Code that passed a two-way value where an IOneWayBindableValue<T> was wanted
changes the target type to IReadableBindableValue<T>, which takes either kind.

Changed: BindableCoreExtensionMethods is internal. It was public with no public member, so it reached the API reference
as an empty page. SodaFlow.Bindable.ObjectModel and SodaFlow.FSharp.Bindable.ObjectModel reach it through
InternalsVisibleTo, as before, and no code outside those packages could call it.

Fixed: with SynchronizationContextBindingScheduler, every transaction that posted to the binding thread ran the
transaction start hooks a second time. To send its batch of posts even when a transaction failed, the scheduler posted
an empty action with a failure handler, and that action ran in a transaction of its own. An application with a
TimerSystem therefore read the clock and sent Time a second time for each such transaction. The scheduler now asks the
transaction to send the batch if it fails, and posts nothing extra. What reaches the binding thread does not change.
After a transaction that fails, the batch goes out after the failure handlers of other posted actions, where it went
out among them.

Fixed: a one-way value, and the copy of a command's enablement that CanExecute answers from, no longer show a value from
a transaction that failed. The listener posted the value that it saw while the transaction ran, and a transaction that
failed after that point still sent its batch, so the screen showed a value that the cell never took. A refresh now asks
how the transaction ended and reads the cell when it did not commit. A bindable made in a transaction that fails takes
its first value from its cell in the same way. A scheduler of your own that runs an action before the transaction ends
gets the same answer, because the refresh then finds the outcome unknown and reads the cell, which waits for the
transaction.

Changed: a bindable value and a command keep one refresh in the queue at a time, and each refresh reads the newest
value. A one-way value posted one action for each update, and the binding thread announced each value in turn; a burst
of updates that the binding thread drains together now announces once, with the last value, as a two-way value already
did. A command raises CanExecuteChanged once for a burst of changes of its enablement, for the last value, and not at
all when the burst ends where CanExecute already stood. A refresh that a nested message loop runs inside the open
transaction of the newest update waits until that transaction releases its lock, whether it commits or fails, and then
runs.

Fixed: a command no longer keeps a stale CanExecute when a nested message loop runs its refresh inside the transaction
that changed its enablement. The refresh read the cell inside that transaction, which gives the value from before the
change, and nothing posted again until the cell next changed. This took a scheduler of your own that hands each action
to the binding thread as it arrives.

Fixed: a write to a two-way value, or a command's Execute, that a nested message loop delivers inside an open
transaction now reaches the graph when that transaction fails for a reason of its own. The send waited in the
transaction's queue of posted actions, which a failure discards. It now runs in a transaction of its own once the open
transaction releases its lock. An exception from it comes out of the code that opened the transaction, together with
that transaction's own exception when both throw.

Fixed: a command that is disposed after Execute but before its send runs no longer fires. That can happen only when
Execute is called inside an open transaction, because the send then waits for the transaction to end. A two-way value
already dropped a write in the same position.

Fixed: with BindingScheduler.Immediate, a bindable value could stop refreshing for good, and a two-way value could stop
skipping writes equal to what it shows. The scheduler put a post made inside a transaction into the queue of that
transaction, which a failure discarded, and a posted action that threw stopped the actions behind it. The scheduler
now runs a post made inside a transaction on the same thread once the transaction releases its lock, whether it
committed or failed, and one post that throws does not stop the others. With no transaction open it runs a post at
once, and no longer inside a transaction that it opens for the purpose, which held the lock while a handler ran and
rolled back what a handler sent if it then threw. IBindingScheduler.Post states the rule for any scheduler: run the
posts of a transaction even when it fails.

Fixed: a two-way value no longer sends every write to the graph after a scheduler drops one of its refreshes. It
counted the refreshes in the queue, and its setter skipped a write equal to what it shows only while the count was
zero, so a refresh that never ran kept the count above zero for the life of the value. The value now records how many
refreshes it had posted when its last refresh read the cell, and the next refresh puts the equality test back. A
scheduler that drops the posts of a failed transaction breaks the contract on IBindingScheduler.Post. It now loses
nothing that the next update does not bring back, except posts that are not refreshes, such as the notification that
a command sends when it is disposed.

Changed: with BindingScheduler.Immediate, a chain of notifications whose handlers each send, write a two-way value, or
execute a command runs one notification after another, at one level, as a dispatcher runs its jobs. A post made while
the scheduler runs a handler on the same thread waits until that handler returns. So a notification in such a chain
arrives after the handler that caused it returns, where it arrived before the send in that handler returned. The
notification of a send outside a handler still arrives before that send returns. A chain of any length runs, and the
stack does not grow. A handler in the chain that throws stops none after it, and the exception comes out of the call
that started the chain once the chain is done, with two or more together in an AggregateException; it came out of the
send in the handler.

Changed: each path to the binding thread allocates less. SynchronizationContextBindingScheduler keeps the delegate that
sends its batch, a one-way value and a command keep their newest value in a slot and post a delegate that they hold, a
two-way value posts one held delegate for its refresh, and a write or an Execute with no transaction open runs at once,
with the value as the state of its post. Bytes for each change on .NET 10, 4.3.0 on SodaFlow.Core 5.0.0 against 5.0.0
on SodaFlow.Core 6.0.0, with the transaction that the send or the write opens:

- through a scheduler that queues, a send delivered to a one-way value 904 to 544, to a two-way value 1,024 to 648, a
  write to a two-way value 1,520 to 648, and a change of a command's enablement 880 to 520;
- with BindingScheduler.Immediate, a send delivered to a one-way value 1,304 to 720, and a write to a two-way value
  2,016 to 1,016;
- through SynchronizationContextBindingScheduler, a send delivered to a one-way value 1,520 to 632.

Added: BindableWriteFailure, which a handler of failed writes receives. It carries the exception that the graph threw
while a two-way value sent a write from the view, and the value that the view wrote. A two-way value from a factory that
has such a handler posts a call to it on the binding thread, after its refresh, in place of the exception. Without a
handler, nothing changes.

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

4.3.0

Changed: a command sends nothing when its enablement cell is false at the moment it sends. CanExecute answers from a
copy of the cell that the binding scheduler carries to the UI thread, so just after the graph disables a command the
copy can still say it is enabled, and a click in that moment used to go through. So did a call to Execute made inside
an open transaction that then disabled the command, because the send waits for that transaction to close. The command
now reads the cell again in the transaction that sends the parameter, which is the check a Gate on the sink with the
same cell would make. Every graph built on the sink is covered, so a Gate you added only for this reason is no longer
needed.

This holds for a command with no parameter, with a parameter, and with an optional one. A send into the sink from
other code is not checked.

4.2.0

Changed: SynchronizationContextBindingScheduler sends everything one transaction posts to the binding thread as a single
item. Each bindable used to post its own refresh, so a transaction that changed a list and its selected item reached the
UI as two dispatcher items, and a control could apply the list before it saw the new selection. Avalonia's ComboBox, for
one, cleared its selection for the new list and wrote that back through the two-way binding before the selection
arrived. Now the binding thread gets all of a transaction's changes in one turn of its message loop, in the order they
were posted, with no other work between them.

The item is sent after every update of the transaction has propagated, and before any work the transaction schedules
with Transaction.Post, so that work still reaches the binding thread after it. A transaction that fails still delivers
what it had posted, as before. A post made while no transaction is open is still an item of its own.

Inside the item, every action runs even when one throws. The exception then leaves the item with its original stack
trace, or, when more than one action threw, as an AggregateException that holds each of them. Before, each throw left
an item of its own, and the refreshes posted after it still ran, as they still do. An unhandled-exception handler that
looks for a particular exception type should now also look inside AggregateException.

BindingScheduler.Immediate does not change, and neither does a scheduler you wrote yourself.

4.1.0

Changed: when the graph throws on a write through a two-way or one-way-to-source value, the setter no longer throws.
It posts the exception to the binding scheduler, which throws it on the binding thread with its original stack trace.
A binding engine catches whatever a setter throws: Avalonia shows it as a validation error, which the two-way refresh
clears a moment later, or, where the property has no data validation, discards it without a trace. A throw from the
graph is a bug in the graph rather than a verdict on the value, so it now reaches the dispatcher, where it stops the
application or reaches its unhandled-exception handler. The two-way refresh is scheduled first, so the value already
agrees with the cell when the exception is thrown.

With BindingScheduler.Immediate, which runs a post at once when no transaction is open, the caller of the setter still
gets the exception, as before. A setter called inside an open transaction is unchanged as well: the write waits for
that transaction to close, and the exception leaves the close. A scheduler you wrote yourself must let a posted action
throw rather than catch and continue, or it hides the bug again.

Fixed: with BindingScheduler.Immediate, a two-way value whose write the graph threw on kept reporting the refused
value. The write runs in a transaction of its own, and the refresh that corrects the cached value was posted inside
it, so the failed transaction dropped the refresh along with everything else it held. The refresh is now scheduled by
the setter after that transaction has closed, so the property reads back the cell's value and announces it. A
dispatcher scheduler was not affected, because its posts never wait for a transaction.

4.0.1

Fixed: a bindable can be built from a looped cell. Each bindable used to sample its cell in its constructor. Inside a
loop block the looped cell has no value yet, so building a one-way value, a two-way value, or a command from it threw
"BehaviorLoop was sampled before it was looped".

A bindable now takes its initial value when the transaction that builds it closes, and the loop is defined by then. As
in 4.0.0, the first read returns that value immediately: building a bindable posts nothing to the scheduler and raises
no notification, and a command with no enablement cell is available from the start.

One visible difference: a bindable built in a transaction that then changes its cell starts with the changed value. It
used to start with the earlier value and announce the change with PropertyChanged or CanExecuteChanged once the
scheduler ran. Now there is no change to announce.

As before, hand a bindable to the binding thread only after the transaction that builds it has closed. A read inside the
loop block itself, before the block returns, throws, just as Sample on the looped cell does there. Reads after the loop
closes work.

Requires SodaFlow.Core 5.x, as 4.0.0 did. The members of SodaFlow.Core that this release calls are all in 5.0.0.

4.0.0

BREAKING: BindingScheduler.Default is gone, and no bindable selects a scheduler for itself any more. Each one used to
take, in order, the scheduler it was given, then Default, then the SynchronizationContext of the thread that built it,
and last of all ran its handlers inline. That last step was silent:
a view model built on a background thread raised PropertyChanged off the UI thread, and the binding engine failed later
and far from the cause.

Each construction now takes a scheduler and throws ArgumentNullException without one. The factories in
SodaFlow.Bindable.ObjectModel and SodaFlow.FSharp.Bindable.ObjectModel are the only way to build a bindable, and each
takes the scheduler once. Build one factory at startup, on the UI thread, with
SynchronizationContextBindingScheduler.Capture (), and give it to each view model; a test gives
BindingScheduler.Immediate.

BREAKING for the two language surfaces: the internal construction methods take the scheduler as a required argument, and
ToBindableActionImpl takes it before the enablement cell. A package built against 3.x does not run against this; take
the 4.x of each with it.

Requires SodaFlow.Core 5.x. It could not stay on 3.x: its dependency on SodaFlow.Core is a range that ends before the
next major, thus 3.0.2 cannot install beside SodaFlow.Core 5.0.0. Nothing here calls the internals that SodaFlow.Core
5.0.0 changed.

3.0.2

Adds the package icon that nuget.org shows beside this package.

Two exception messages are built with a target-typed new and with their concatenation laid out differently. The messages
themselves, and everything else, are unchanged.

Every package here ships this release together, so the dependency versions move with it.

3.0.1

Fixed: a two-way bindable now raises PropertyChanged for a write made through it, so more than one control can bind to
the same value.

The reconciliation pass compared the cell against the cached value to decide whether anything had changed. The setter
has already moved that cached value optimistically, so a write the graph accepted unchanged looked like nothing having
happened and was never announced. Only the control that wrote it knew: a checkbox and a slider bound to the same
property left the slider unable to follow the checkbox, permanently.

Notifications now go out whenever the settled value differs from either the cached value - the writer's correction, as
before - or the value last announced, which is what every other binding is showing. A write that changes nothing is
still silent, and what is announced is still what the graph settled on rather than what was optimistically written, so a
value the graph rejected or normalized never reaches a binding.

Expect one notification where there was none, per write that changes the value. Code that treated PropertyChanged as
meaning "the graph changed this, not the view" no longer can, and never reliably could: an update arriving from the
graph in the same turn was indistinguishable already.

3.0.0

BREAKING: requires SodaFlow.Core 4.x, where it required 3.x. That package removed internal members, and this one is
rebuilt against what replaced them.

BREAKING: IBindableAction.Execute rejects null whatever the action's type argument, where it previously accepted null
for a type which could represent one.

Passing null to an action over a reference type used to fire its stream with null; it now throws
InvalidOperationException, which is what it always did for a value type. One rule instead of two, and the rule the
nullable annotations already stated. Code relying on a null firing has to send it another way - the sink is still
there - or stop.

This one is quiet. The signature is unchanged, so nothing stops compiling; the exception arrives at runtime, from a call
which used to work.

Fixed: a two-way bindable no longer puts a value back on screen that the caller has already replaced, and no longer
discards a write.

The update handler wrote back the value the update carried. Running later, on the binding thread, after a setter had
moved the cached value on, that put the older value up and then raised a second notification to take it away again -
visible in a text box as a flicker back to what was just typed over. It samples the cell instead, so an update arriving
late says what is true rather than what was true when it fired.

The setter skips a write whose value matches the cached one. That reads the cache as a statement about the graph, when
it is only a statement about the last time the two were compared: between an update and the refresh it queues, they
disagree, and a write matching the stale cache was dropped even though the graph never held that value. The check now
stands down while a refresh is outstanding and lets the write through.

Documented, rather than changed: a bindable's Value belongs to the binding engine. The instance can be constructed on
any thread, but the property is read and written on the binding thread and nowhere else. Reaching for it from
application code is a procedural way around the graph anyway - the value it reports is one the graph already holds, and
a value pushed into it is one a sink can be sent directly - so this costs nothing that was worth having. A binding
engine already calls from the right thread; it is worth a look at application code which reads or sets these from a
background task.

Also documented: an IBindingScheduler must not wait for the action it is given. Post is called from inside a
transaction, which holds a process-wide lock, and the binding thread reaches this library through setters that open
transactions of their own - so a scheduler which hands work over and blocks until it finishes can deadlock against a
binding thread already waiting for that lock. Anything built on a dispatcher is fine; a hand-written scheduler needs the
care.

BREAKING: IBindingScheduler gains CheckAccess, so a scheduler written outside this package has to implement it. It
answers whether the calling thread is the one the scheduler posts to - the name is DispatcherObject's, because the
question is the same one and the answer is used the same way - and it is deliberately biased: an implementation which
cannot tell MUST return true. A wrong true gives up a diagnostic that was never promised; a wrong false throws on
correct code.

What it buys: a bindable's Value now throws InvalidOperationException when it is read or written from anywhere but the
binding thread, instead of quietly returning a stale value - or, for a large struct, a torn one. Only raised where the
scheduler is certain, so nothing is accused that cannot be proven. ImmediateBindingScheduler answers true
unconditionally, having no thread of its own, so tests and headless hosts are unaffected.

This will turn code that has been working by luck into code that throws. That is the point, but it is worth knowing
before upgrading rather than after.

ToOneWayToSource takes an optional scheduler now. It had none - nothing flows back out to the view, so there was nothing
to marshal - which also left it the one bindable whose Value could not be checked. It still schedules nothing; the
scheduler is there to say which thread is the right one.

The check adds about 2ns to reading Value on .NET 8, and about 2.3ns on .NET Framework, allocating nothing. It cost far
more before the two halves were reordered: reading SynchronizationContext.Current is not the cheap thread-local fetch it
looks like, and on .NET Framework asking it first made the check 13.0ns rather than 3.1ns, and the whole read 18.3ns
rather than 6.4ns. The thread id is compared first, and the context only if that fails. See SodaFlow.Benchmarks, which
found it and which runs on both runtimes because this is the kind of thing that differs between them.

Requires System.ValueTuple 4.6.2, where it required 4.4.0. Nothing here uses it differently: this repository named two
versions of it, one in the shipping projects and one in the test projects, and now names a single version in both. A
consumer does nothing about this; NuGet resolves the higher floor.

2.0.0

No code change. This release exists to move a dependency, and is a major version because of what moving it does to a
consumer.

Dependencies between these packages are now declared as ranges bounded at the next major, so NuGet refuses a pairing
which would fail rather than resolving it and leaving the failure until the code runs. This package now requires
SodaFlow.Core 3.x, where it required 2.x before.

That ceiling is why this is not a minor version. Taking this release obliges a consumer to take SodaFlow.Core 3.x as
well, and one who names SodaFlow.Core directly, or who uses anything removed there, cannot adopt it without changing
their own code. A version they cannot adopt is not a minor one.

1.0.0

First release.

The engine behind the SodaFlow bindable object model. Declares the interfaces a XAML binding engine needs -
IOneWayBindableValue, ITwoWayBindableValue, IOneWayToSourceBindableValue and IBindableAction - along with the
implementations behind them and the IBindingScheduler that marshals notifications onto the binding thread.

You do not install this directly. Take SodaFlow.Bindable.ObjectModel for C# or SodaFlow.FSharp.Bindable.ObjectModel for
F#; both bring this with them, and both are what expose its operations.

Depends on SodaFlow.Core.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
