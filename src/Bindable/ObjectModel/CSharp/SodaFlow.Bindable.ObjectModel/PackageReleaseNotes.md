5.2.0

Requires SodaFlow.Bindable.ObjectModel.Core 5.2.0 or later, which ships in the same release, SodaFlow 6.2.0 or later,
and SodaFlow.Functional 4.x. CreateSelection takes the SingleSelection of SodaFlow 6.2.0, and CreateIsSelected takes the
MultipleSelection of SodaFlow.Core 6.2.0.

Added: BindableFactory.CreateSelection(selection) shows a SingleSelection<T> to a selector control as an
IBindableSelection<T>. Bind Items to the list of the control and Selected to its selected item. Selected is null for no
selection, and SelectedMaybe gives the same selection as a Maybe<T>. The pick of the user goes to the selection, and a
view model reads it from SelectedCell. More than one bindable can show one selection. The member is on the class, and
not on IBindableFactory. (#639)

Added: CreateIsSelected of the factory class shows if one value of a MultipleSelection is selected, as a two-way
property. Bind it to the check box of a row. A write selects or deselects that value and no other one. (#644)

Changed: the package requires SodaFlow.Bindable.ObjectModel.Core 5.2.0 or later. That version keeps the exception of the
graph where the setter of a two-way value threw and the context then refused the post of its refresh, as a WinForms
control does after its handle is gone. With no handler of failed writes, the setter then throws an AggregateException,
and not only the refusal. That version also runs a handler of ListenOn and a bindable value of one transaction in one
job, in the order of the posts, and gives a handler of ListenOn its values in the order of the transactions while a
modal dialog is open. (#628, #640)

Fixed: a new list and a new selection that the graph sent in one transaction could end with no selection. With the list
and the selection as two bindables, a control that got the new list first wrote null for its old item, and that null
reached the graph after the new selection. A SingleSelection shown with CreateSelection keeps the new selection. To
move a view model to it, replace CreateOneWay(itemsCell) and CreateTwoWay(selectedCellSink) with
SingleSelection.Create(itemsCell, initialSelection, selectionsStream) and factory.CreateSelection(selection). The
selection is then a Maybe<T>: send the choices of the graph to the selections stream, and read the selection from
SelectedCell. (#639)

5.1.2

Requires SodaFlow.Bindable.ObjectModel.Core 5.1.2 or later, which ships in the same release, SodaFlow 6.x, and
SodaFlow.Functional 4.x.

Changed: only the lowest versions that the package accepts, which are now SodaFlow.Bindable.ObjectModel.Core 5.1.2 and
SodaFlow 6.1.2. The code is as in 5.1.1. SodaFlow.Core 6.1.2 fixes a regression of 6.1.1, where the exception of a loop
block that samples its loop too early did not reach the code that sent, and a transaction with two switches that did not
end. No code has to change.

5.1.1

Requires SodaFlow.Bindable.ObjectModel.Core 5.x, SodaFlow 6.x, and SodaFlow.Functional 4.x, which ship in the same
release.

Changed: only the documentation of ListenOn, which is shorter. The code is as in 5.1.0. No code has to change.

5.1.0

Requires SodaFlow.Bindable.ObjectModel.Core 5.x, SodaFlow 6.1.0 or later, and SodaFlow.Functional 4.x, which ship in
the same release. ListenOn calls the ListenOn of SodaFlow 6.1.0.

New: ListenOn, for a Stream and a Cell, takes an IBindingScheduler, such as the one given to the BindableFactory. It is
the ListenOn of SodaFlow 6.1.0 with the scheduler's Post as the post function, so the handler runs on the UI thread
after the transaction has ended, sees the values in order, gets no value from a transaction that fails, and can send to
a sink. A scheduler whose Post throws does not undo the transaction, as with the ListenOn of SodaFlow. Use it in place
of a Listen handler that calls Dispatcher.Invoke, which deadlocks with any transaction the UI thread opens, such as the
one of a command.

Changed: code that gives a null CellSink to CreateTwoWay now gets ArgumentNullException for sink, where it got
ArgumentException with no parameter name. ArgumentNullException is an ArgumentException, thus a catch of
ArgumentException still catches it. Each public member of BindableFactory now throws ArgumentNullException at the call
when a reference argument that must not be null is null, and the exception names that argument. The other members did
this already. This covers the members of SodaFlow.Bindable.ObjectModel. The members of
SodaFlow.Bindable.ObjectModel.Core are not covered. Code that gives no null argument runs as before.

The message of a command with a Maybe parameter that refuses its parameter names the type of the parameter that the
binding supplied: "... must be of type System.Int32, SodaFlow.Functional.Maybe`1[...], or null, but it is
System.String." Each other command gets the same addition from SodaFlow.Bindable.ObjectModel.Core 5.1.0.

Changed: the package does not depend on System.ValueTuple. The ValueTuple types are part of every framework
that this package targets, and on each of them the System.ValueTuple package gives only an empty marker.

An application on .NET Framework 4.6.2 to 4.7 now gets System.ValueTuple.dll from the .NET Standard support files
of the .NET SDK, and not from the System.ValueTuple package. Most applications do nothing about this. If the
app.config of the application has a binding redirect for System.ValueTuple that was written by hand, remove the
redirect, or add a reference to version 4.6.2 of the System.ValueTuple package to the application.

5.0.0

Requires SodaFlow.Bindable.ObjectModel.Core 5.x, SodaFlow 6.x, and SodaFlow.Functional 4.x, which ship in the same
release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: CreateOneWayToSource is gone, in both overloads, with IOneWayToSourceBindableValue behind it. A value the
view writes and also shows is a two-way value: CreateTwoWay on a CellSink, or on a Cell with a StreamSink for the
edits. Something the view only sends is a bindable action whose CommandParameter carries the value. The core package's
notes say why the write-only value went.

BREAKING: IBindableFactory shows no null for a default. Each of its six members that took an optional comparer or an
optional enablement cell is now two members: one without the argument, and one that requires it. A call that omits the
argument, or names it, compiles as before, and an omitted argument still gives the default comparer or a command that
is always enabled. A class that implements the interface now writes twelve members where it wrote six. A call that
passes null on purpose no longer compiles under nullable annotations, and the member that requires the argument throws
ArgumentNullException for a null at run time. Omit the argument instead.

BREAKING: BindableFactory is sealed. It has no virtual member, and a test replaces IBindableFactory, not the class, so
class MyFactory : BindableFactory no longer compiles; implement IBindableFactory, or wrap a BindableFactory, instead.

Changed: CreateBindableAction<T> on a StreamSink<T> no longer builds a command that no view can execute. The compiler
selects a different overload for a StreamSink<Unit> and for a StreamSink<Maybe<T>>, but a method that is generic in T,
or a call with the type argument written, reaches this one with those types. For Unit, BindableFactory now builds the
command that ignores its CommandParameter, where it built one that accepted only a Unit. For a Maybe<T>, it throws
ArgumentException at the call, where it built a command that threw at each Execute for a null and for a value of the
inner type. Call the overload for StreamSink<Maybe<T>>, with no type argument.

In SodaFlow.Bindable.ObjectModel.Core 5.0.0, a transaction that posts to the binding thread through
SynchronizationContextBindingScheduler no longer runs the transaction start hooks a second time, which made a
TimerSystem read its clock and send Time twice. In the same release, a one-way bindable value and a command's CanExecute
no longer show a value from a transaction that failed. Also in that release, a refresh, a two-way write, or a command
that a nested message loop delivers into a transaction that then fails is no longer lost, and a command disposed before
its deferred send no longer fires. That package's notes have the details of each.

Fixed, through SodaFlow.Bindable.ObjectModel.Core 5.0.0: with BindingScheduler.Immediate, a chain of more than 32
notifications whose handlers each send no longer throws DeferredChainLimitException. A notification caused by a send in
a handler now arrives after that handler returns, as on a dispatcher. That package's notes have the details.

Added: a BindableFactory constructor that also takes a handler of failed writes, an Action<BindableWriteFailure>. A
two-way value from that factory gives a write that the graph threw on to the handler, on the binding thread, instead of
throwing it there, so an application can report it and carry on. By then the graph has discarded the failed transaction
and the control shows the cell's value again. A handler that throws sends its exception to the binding thread, as
before. An exception from a PropertyChanged or CanExecuteChanged handler does not go to it, and the constructor without
a handler behaves as before.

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

4.0.4

No change in API or behavior. This release raises the dependency floor, so that a new install gets
SodaFlow.Bindable.ObjectModel.Core 4.3.0. In that release, a command sends nothing when its enablement cell is false at
the moment it sends, even if CanExecute had not caught up with the cell yet. That package's notes have the details.

NuGet resolves the lowest version a range allows, so a fresh install of 4.0.3 would go on resolving core 4.2.0. A
consumer who references the core package directly gets the change either way.

4.0.3

No change in API or behavior. This release raises the dependency floor, so that a new install gets
SodaFlow.Bindable.ObjectModel.Core 4.2.0. In that release, SynchronizationContextBindingScheduler sends everything one
transaction posts to the binding thread as a single item, so a control gets related values, such as a list and its
selected item, together. That package's notes have the details.

NuGet resolves the lowest version a range allows, so a fresh install of 4.0.2 would go on resolving core 4.1.0. A
consumer who references the core package directly gets the change either way.

4.0.2

No change in API or behavior. This release raises the dependency floor, so that a new install gets
SodaFlow.Bindable.ObjectModel.Core 4.1.0. In that release, a throw from the graph on a write through a bindable reaches
the binding thread rather than the binding engine, and a two-way value no longer keeps reporting a value the graph
refused. That package's notes have the details.

NuGet resolves the lowest version a range allows, so a fresh install of 4.0.1 would go on resolving core 4.0.1. A
consumer who references the core package directly gets the change either way.

4.0.1

No change in API or behavior. This release raises the dependency floor, so that a new install gets
SodaFlow.Bindable.ObjectModel.Core 4.0.1, which lets a bindable be built from a looped cell. That package's notes have
the details.

NuGet resolves the lowest version a range allows, so a fresh install of 4.0.0 would go on resolving core 4.0.0. A
consumer who references the core package directly gets the fix either way.

The other floors move up to the versions already released: SodaFlow from 5.0.0 to 5.0.1, and SodaFlow.Functional from
3.0.1 to 3.0.2.

4.0.0

BREAKING: the extension methods are gone - ToOneWay, ToTwoWay, ToOneWayToSource and ToBindableAction, with
BindableExtensionMethods, the class that held them. A bindable comes from an IBindableFactory, and from nothing else:
CreateOneWay, CreateTwoWay, CreateOneWayToSource and CreateBindableAction take the same arguments, less the scheduler.
Each extension method took a scheduler of its own, which let a view model pass one different from the one it was given,
or none.

BREAKING: new BindableFactory (scheduler) requires a scheduler, and throws ArgumentNullException for null. Null used to
mean that each bindable found one for itself; BindingScheduler.Default, which that search read, is gone too. Build one
factory at startup, on the UI thread:

new BindableFactory (SynchronizationContextBindingScheduler.Capture ())

and give it to each view model through its constructor, where BindingScheduler.Default = ... used to be. A test gives
BindingScheduler.Immediate. SodaFlow.Bindable.ObjectModel.Core's notes say why there is no fallback now.

Requires SodaFlow 5.x, SodaFlow.Bindable.ObjectModel.Core 4.x and SodaFlow.Functional 3.x. SodaFlow 5.0.0 has breaking
changes of its own - ListenOnce is weak now, among others - and its notes list them.

3.0.2

Adds the package icon that nuget.org shows beside this package.

One exception message is built with a target-typed new and with its concatenation laid out differently. The message
itself is unchanged.

Every package here ships this release together, so the dependency versions move with it.

3.0.1

No code change. This release exists to move a dependency floor, so that a new install gets the fix in
SodaFlow.Bindable.ObjectModel.Core 3.0.1.

A two-way bindable did not raise PropertyChanged for a write made through it, so only the control that made the write
ever learned of the new value. Bind a checkbox and a slider to the same property and the slider can never follow the
checkbox. See that package's notes for why, and for what is announced now.

Strictly, this release is not what delivers the fix. The dependency was already a range, and 3.0.1 satisfies it, so a
consumer who upgrades the core package directly gets the fix whether or not they take this. But NuGet resolves the
lowest version a range allows, so a fresh install of 3.0.0 would go on resolving core 3.0.0 and never see it. Moving the
floor is what makes the fixed version the one a consumer gets by default.

3.0.0

BREAKING: ToOneWayToSource takes its optional parameters in the order the other factories use, scheduler before
comparer. A call which passed a comparer positionally - ToOneWayToSource (myComparer) - now binds it to the scheduler
parameter and stops compiling. The types differ, so this is a compiler error rather than a silent misbinding; name the
argument, or move it along one.

ToOneWayToSource takes an optional scheduler, matching the other three. It schedules nothing - nothing flows back out to
the view - but it identifies the binding thread, which is what lets Value throw when it is touched from another one.
BindableFactory passes its own scheduler through. See SodaFlow.Bindable.ObjectModel.Core for what the check does and
what it costs.

BREAKING: the factory methods are renamed from To to Create, on both BindableFactory and IBindableFactory:
ToBindableAction, ToOneWay, ToOneWayToSource and ToTwoWay become CreateBindableAction, CreateOneWay,
CreateOneWayToSource and CreateTwoWay. They construct rather than convert, and now say so. The ToBindableAction and
ToOneWay extension methods keep their names, since those do read as conversions of the thing they extend.

BREAKING: BindableExtensionMethods.BindableAction is gone, replaced by BindableMaybeAction<T>, alongside a new
ToBindableAction overload taking a StreamSink<Maybe<T>> so that an action can carry a parameter which may be absent.

BREAKING: requires SodaFlow 4.x, SodaFlow.Bindable.ObjectModel.Core 3.x and SodaFlow.Functional 3.x. See those packages
for what moved; the Execute change in the core one is the one to read, because it is the only break here that a compiler
will not point at.

Requires System.ValueTuple 4.6.2, where it required 4.4.0. Nothing here uses it differently: this repository named two
versions of it, one in the shipping projects and one in the test projects, and now names a single version in both. A
consumer does nothing about this; NuGet resolves the higher floor.

2.0.0

No code change. This release exists to move a dependency, and is a major version because of what moving it does to a
consumer.

Dependencies between these packages are now declared as ranges bounded at the next major, so NuGet refuses a pairing
which would fail rather than resolving it and leaving the failure until the code runs. This package now requires
SodaFlow 3.x, SodaFlow.Bindable.ObjectModel.Core 2.x and SodaFlow.Functional 2.x.

That ceiling is why this is not a minor version. Taking this release obliges a consumer to take those majors as well,
and one who names SodaFlow or SodaFlow.Functional directly, or who uses anything removed there, cannot adopt it without
changing their own code. A version they cannot adopt is not a minor one.

1.0.0

First release.

Exposes an FRP graph to a XAML binding engine, so a view model can hold cells and streams and let WPF or Avalonia bind
to them directly.

cell.ToOneWay ()                a cell as a read-only observable property cell.ToTwoWay (editsSink)       the view
writes, the graph stays authoritative cellSink.ToTwoWay ()            the same, where the sink is the whole graph
sink.ToOneWayToSource (...)     control state pushed into the graph sink.ToBindableAction (...)     an ICommand enabled
by a Cell<bool>

The binding path is {Binding SomeProperty.Value} - the property name raised on PropertyChanged is always "Value".

A two-way value is optimistic: it shows the write immediately so it does not fight the caret, then reconciles against
the cell once the graph settles, correcting anything the graph normalized or rejected.

Bindables may be constructed on any thread, so a view model needs no knowledge of the binding thread. Every one of them
is IDisposable and holds a weak subscription, so a bindable that becomes unreachable without being disposed is collected
rather than rooted for the lifetime of the sink it observes. Writes never reach a sink from inside a callback.

BindableFactory takes an IBindingScheduler by constructor injection, which is how a test substitutes
BindingScheduler.Immediate for a real dispatcher.

Depends on SodaFlow, SodaFlow.Bindable.ObjectModel.Core and SodaFlow.Functional, so installing this brings the FRP
operations along with it.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
