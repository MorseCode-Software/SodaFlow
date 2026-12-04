5.0.0

Changed: BindableCoreExtensionMethods is internal. It was public with no public member, so it reached the API reference
as an empty page, and its summary miscounted the public types of the package. Its members were internal already, and
SodaFlow.Bindable.ObjectModel and SodaFlow.FSharp.Bindable.ObjectModel reach it through InternalsVisibleTo, as before.
No code outside those packages could call it, so nothing that compiled stops compiling.

BREAKING: IOneWayToSourceBindableValue is gone, with the write-only value behind it. That value kept the last value
the view wrote and had no cell to correct it from. When the graph refused a write, the value went on holding what the
graph refused, and its equality test then dropped every retry of the same value, so the view was stuck until it wrote
something else. The two-way value has no such state: it refreshes from its cell after every write, so a refused write
leaves it showing what the graph holds. A value the view writes and also shows is a two-way value on a CellSink, or
on a Cell with a StreamSink for the edits. Something the view only sends is a bindable action whose CommandParameter
carries the value.

Fixed: with SynchronizationContextBindingScheduler, every transaction that posted to the binding thread ran the
transaction start hooks a second time. To send its batch of posts even when a transaction fails, the scheduler also
posted an empty action with a failure handler, and SodaFlow runs each posted action in a transaction of its own, which
runs the start hooks. An application with a TimerSystem therefore read the clock and sent Time a second time for each
such transaction, and anything that listened to the updates of Time saw the extra send. The scheduler now asks the
transaction directly to send the batch if it fails, and posts nothing extra. What reaches the binding thread is
unchanged. After a transaction that fails, the batch is still sent, now at the point where the transaction discards
its last actions, which comes after the failure handlers of other posted actions rather than among them.

Fixed: a one-way bindable value, and the copy of a command's enablement that CanExecute answers from, no longer show a
value from a transaction that failed. The value's listener runs while the transaction propagates and posts the value
it saw; a transaction that failed after that point discarded the cell's update but the batch still reached the
binding thread, so the screen showed a value the cell never took, until the next update. The two-way value was
immune because it reads its cell on the binding thread. The posted action now asks the transaction how it ended, which
SodaFlow.Core 6.0.0 records before any discard runs, and reads the cell only then; a transaction that commits costs
one more reference in the closure the value already allocates and reads no cell on the binding thread. The
scheduler sends its batch after every last action and every discard, so the answer is known before the batch leaves.
Measured with 10,000 one-way values updated in one transaction and every notification delivered, the cost against
the previous release is inside the noise of the runs: 20.2 ms to 19.5 ms on .NET 10 and 23.7 ms to 21.5 ms on .NET
Framework 4.7.2 for the 10,000 notifications, and 383 ns to 389 ns for one update. A read of the cell on every
notification, the alternative, measured 26.8 ms and 27.0 ms. OneWayScaleBenchmarks in SodaFlow.Benchmarks measures it.
A scheduler of your own that hands each action to the binding thread as it arrives can run the action before the
transaction ends. The value then finds the outcome still unknown and reads the cell, and that read waits for the
transaction, so the fix holds for any scheduler that keeps the Post contract, not only for the two in this package.

Fixed: a bindable made in a transaction that fails after its sample phase no longer shows the value that the failed
transaction was about to commit. The first value is now set when the transaction commits, and a bindable whose
transaction failed reads its cell instead.

Changed: a one-way value, a two-way value, and a command allocate nothing of their own per change on the paths that post
to the binding thread. A one-way value captured each update's value and its transaction's outcome in a closure and
posted that, two objects per change of each bound property. It now keeps the newest pair in a slot that the binding
thread reads without a lock, and posts one delegate it holds. Each refresh reads the newest pair, so a burst of updates
that the binding thread drains together now announces once, with the last value, as a two-way value already did; before,
the drain announced each value in sequence. A refresh that finds the newest transaction not committed reads the cell, as
before. A two-way value's refresh posted a new delegate each time, and its setter captured the written value in a
closure that Transaction.Post then wrapped twice more. The refresh is one held delegate, and the write goes through a
post that carries the value as its state and runs it at once when no transaction is open, which is the usual case. A
command's Execute posts the same way. The one-way announcement is the one observable change. Measured in the scratch
harness on .NET 10, per change, with a scheduler that queues: a send delivered to a one-way value 904 bytes to 800, to a
two-way value 1,016 to 952, and a write to a two-way value 1,536 to 1,176; with BindingScheduler.Immediate, a send 1,328
to 1,184 and a write 2,032 to 1,448. Of each figure that remains, 544 bytes is the transaction the send or the write
opens. BindableRefreshBenchmarks, on the tree before and after, per send delivered: a one-way value 360 ns to 354 on
.NET 10 and 674 to 673 on .NET Framework 4.7.2, for 904 bytes to 800 and 924 to 819; a two-way value 406 ns to 392 on
.NET 10 and 732 to 726 on .NET Framework, for 1,016 bytes to 952 and 1,036 to 972.

Changed: a bindable value posts one refresh to the binding thread while one is in the queue, where every update and
every write posted its own. When the binding thread drained several at a time, the first refresh did the work and the
rest found no change, which for a two-way value was a sample and so a transaction each. A refresh that runs from a
nested message loop while the transaction that updated the cell is still open on the binding thread now waits for that
transaction to close, through its post queue, instead of reading the value before the update; and a transaction that
fails after posting clears the way for the next update to post again, which matters with BindingScheduler.Immediate,
where a failed transaction discards the post. What the binding thread sees is unchanged; it is asked less often.

Changed: a command takes a change of its enablement cell the way a bindable value takes an update. It captured each
change and its transaction's outcome in a closure and posted that, two objects per change, and each posted action
compared and raised CanExecuteChanged in turn. The command now keeps the newest pair in a slot, posts the one delegate
it holds, and posts nothing while a refresh is already in the queue. So a burst of changes that the binding thread
drains together raises CanExecuteChanged once, for the last value, and not at all when the burst ends where CanExecute
already stood. Before, the drain raised it for every change that differed from the answer at that moment. That is the
observable change. The paragraph above that says a command allocates nothing of its own per change was true only of
Execute until now. BindableRefreshBenchmarks has a new arm for it, one change delivered through a scheduler that queues:
872 bytes to 768 on .NET 10 and 892 to 787 on .NET Framework 4.7.2. The time did not move outside the noise of two
back-to-back runs: 391 ns to 394 and 364 to 381 on .NET 10, and 871 to 926 and 1,009 to 922 on .NET Framework.

Fixed: a command no longer keeps a stale CanExecute when its refresh runs inside the transaction that changed its
enablement cell. A nested message loop can run the binding thread's queue from a callback while that transaction is
still open on the same thread. The posted action then read the cell inside the transaction, which gives the value from
before the change, found nothing new, and returned, and nothing posted again until the cell next changed. The refresh
now waits for that transaction to close, through its post queue, as a bindable value's refresh does. Until now this took
a scheduler of your own that hands each action to the binding thread as it arrives, because the two schedulers in this
package hold a transaction's posts until it ends. With the change above it could have happened with them too, through a
refresh that an earlier transaction left in the queue, so the two changes come together.

Fixed: a bindable value or a command no longer loses its refresh when the transaction it waits for fails. A refresh that
a nested message loop runs inside the open transaction of the newest update posts itself again for after that
transaction, as the paragraphs above on posting one refresh at a time and on a command's stale CanExecute describe,
and it did that through the transaction's queue of posted actions. A transaction that fails discards that queue. The
refresh had already cleared the mark that keeps a second refresh out of the queue, and the update had found the mark
set and arranged nothing for a failure, so nothing posted again. Until the cell next changed, the binding showed the
value from before the last commit, a two-way value sent every write to the graph, including the ones equal to what it
shows, and a command's CanExecute stayed stale. The refresh now posts again once the transaction releases its lock,
whether it committed or failed, as BindingScheduler.Immediate does with its posts. Where those two paragraphs say the
refresh waits through the post queue, they describe it before this change. What the binding thread sees when the
transaction commits is unchanged.

Fixed: a write to a two-way value, or a command's Execute, that a nested message loop delivers inside an open
transaction now reaches the graph when that transaction fails for a reason of its own. The send waits for that
transaction, so that it never runs inside a callback, and it waited in the transaction's queue of posted actions,
which a failure discards: the cell never got the write, and the command never fired. The send now runs in a
transaction of its own once the open transaction releases its lock, whatever its outcome. An exception from it still
comes out of the code that opened the transaction, now together with that transaction's own exception when both
throw. With no transaction open, which is the usual case, nothing changes, including what a write or an Execute
allocates.

Fixed: a command that is disposed after Execute but before its send runs no longer fires. That can happen only when
Execute is called inside an open transaction, because the send then waits for the transaction to end. The send read
the enablement cell again at that point but did not check whether the command had been disposed. A two-way value
already dropped a write in the same position, so the two now agree.

Changed: SynchronizationContextBindingScheduler keeps the delegate it gives a transaction to send its batch, where it
made a new one for every transaction that posted. That is 64 bytes less for each transaction that posts to the binding
thread. One update delivered to a one-way value through this scheduler, a second new arm of BindableRefreshBenchmarks,
allocates 1,104 bytes to 1,040 on .NET 10 and 1,141 to 1,077 on .NET Framework, and took 458 ns to 441 and 454 to 435 on
.NET 10, and 1,260 to 1,022 and 1,092 to 1,035 on .NET Framework, in the same two runs. Nothing observable changes.

Fixed: with BindingScheduler.Immediate, a bindable value could stop refreshing for good, and a two-way value could stop
skipping writes equal to what it shows. The scheduler put a post made inside a transaction into that transaction's queue
of posted actions, and two things dropped the queue. A transaction that failed discarded it, which left a two-way value
counting a refresh that never came, so its setter sent every write to the graph from then on. And a posted action that
threw stopped the actions behind it, after the transaction had already run its last actions, so a value whose refresh
was behind it kept the mark that says a refresh is on its way and never posted again. The scheduler now runs a post made
inside a transaction on the same thread once the transaction releases its lock, whether it committed or failed, and one
post that throws no longer stops the others; that is what a dispatcher does, minus the change of thread. With no
transaction open it still runs a post at once, but no longer inside a transaction it opens for the purpose, which held
the lock while a handler ran and rolled back what a handler sent if it then threw. The note above that speaks of a
failed transaction discarding the post describes the scheduler before this change. IBindingScheduler.Post now states the
rule for any scheduler: run the posts of a transaction even when it fails.

Fixed: a two-way value no longer sends every write to the graph after a scheduler drops one of its refreshes. It counted
the refreshes it had in the queue, and its setter skipped a write equal to what it shows only while that count was zero.
Only a refresh took the count back, so a refresh that never ran kept the count above zero for the life of the value, and
every write went to the graph, including the ones that change nothing. The value now records how many refreshes it had
posted when its last refresh sampled the cell, and the setter skips only while no refresh has been posted since, so the
next refresh puts the equality test back whatever the scheduler did with the one before. A refresh that never ran is not
something a discard can undo: the schedulers in this package run the posts of a failed transaction, and a discard that
took the count back would have taken it back twice there. Reaching this took a scheduler of your own that drops the
posts of a failed transaction, which the contract on IBindingScheduler.Post rules out. That contract and the guide said
such a scheduler stops a bindable value for good. That stopped being true earlier in this release, when a failed
transaction began clearing the mark that keeps a second refresh out of the queue, and they now say what such a scheduler
loses: nothing that the next update does not bring back, except posts that are not refreshes, such as the notification a
command sends when it is disposed. BindableRefreshBenchmarks, one update delivered to a two-way value, before and after
in one run: 896 bytes on .NET 10 and 916 on .NET Framework 4.7.2 both times, and 436 ns to 427 and 978 ns to 963, which
is less than the same code moved against itself in an earlier run.

Fixed: with BindingScheduler.Immediate, a chain of more than 32 notifications whose handlers each send no longer throws
DeferredChainLimitException. The scheduler ran each notification after the transaction that caused it released its
lock. A handler that sends, writes a two-way value, or executes a command opened a new transaction inside that run, and
the notification of that transaction ran inside it again, one level deeper for each hop. SodaFlow.Core 6.0.0 refuses a
new transaction 32 such levels deep, so the 33rd hop threw, with a message about Transaction.Post, and a view that walks
pages from PropertyChanged threw at page 33. 4.0.4 ran such a chain to any length. Now a post made while the scheduler
runs a handler on the same thread waits until that handler returns, and the first run then runs the waiting handlers one
after another, at one level, as a dispatcher runs its jobs. A chain of any length runs, and the stack does not grow.
This changes when such a notification arrives: after the handler that caused it returns, and not before the send in that
handler returns. The notification of a send outside a handler still arrives before that send returns. A handler in the
chain that throws stops none after it, and the exception comes out of the call that started the chain once they have
finished, with two or more together in an AggregateException; before, it came out of the send in the handler. A chain
that never stops now never returns, as on a dispatcher, where before it threw at the 33rd hop.

Requires SodaFlow.Core 6.0.0, which adds the members this release calls. The floor of the dependency is the version of
SodaFlow.Core the package is built against, so SodaFlow.Core 6.0.0 has to be released first.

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
in [6.0.0, 7.0.0-0), where it ended at the next major, as in [6.0.0, 7.0.0). NuGet sorts a prerelease such as 7.0.0-rc.1
before 7.0.0, so the old range let a restore take a prerelease of the next major with no warning. Such a restore now
gives NU1608, as a restore of the next major itself does.

BREAKING: ITwoWayBindableValue<T> derives from IReadableBindableValue<T> and IWritableBindableValue<T>, where it derived
from IOneWayBindableValue<T>. A two-way value no longer converts to IOneWayBindableValue<T>, so code that gets that type
knows that no binding writes the value. Code that passed a two-way value where an IOneWayBindableValue<T> was wanted
changes the target type to IReadableBindableValue<T>, which takes either kind.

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
