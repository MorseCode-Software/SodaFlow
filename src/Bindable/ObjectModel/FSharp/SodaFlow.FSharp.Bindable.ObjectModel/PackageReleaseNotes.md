5.1.0

Requires SodaFlow.Bindable.ObjectModel.Core 5.2.0 or later, which ships in the same release, and SodaFlow.FSharp 6.2.0
or later. CreateSelection takes the SingleSelection of SodaFlow.FSharp 6.2.0, and CreateIsSelected takes the
MultipleSelection of SodaFlow.Core 6.2.0.

Added: factory.CreateSelection selection shows a SingleSelection<'T> to a selector control as an IBindableSelection<'T>,
with Items, Selected (null for no selection), and SelectedOption ('T option). CreateSelection is a member of the
BindableFactory class: make the factory with its constructor, and not with BindableFactory.create. (#639)

Added: CreateIsSelected of the factory class does the same as CreateIsSelected of SodaFlow.Bindable.ObjectModel. (#644)

Changed: the package requires SodaFlow.Bindable.ObjectModel.Core 5.2.0 or later. That version keeps the exception of the
graph where the setter of a two-way value threw and the context then refused the post of its refresh, as a WinForms
control does after its handle is gone. With no handler of failed writes, the setter then throws an AggregateException,
and not only the refusal. That version also runs a handler of ListenOn and a bindable value of one transaction in one
job, in the order of the posts, and gives a handler of ListenOn its values in the order of the transactions while a
modal dialog is open. (#628, #640)

Fixed: a new list and a new selection that the graph sent in one transaction could end with no selection, where the
list and the selection were two bindables. A SingleSelection shown with CreateSelection keeps the new selection. (#639)

5.0.2

Requires SodaFlow.Bindable.ObjectModel.Core 5.1.2 or later, which ships in the same release, and SodaFlow.FSharp 6.x.

Changed: only the lowest versions that the package accepts, which are now SodaFlow.Bindable.ObjectModel.Core 5.1.2 and
SodaFlow.FSharp 6.1.2, where 5.0.1 took 5.1.0 and 6.1.0. The code is as in 5.0.1. SodaFlow.Core 6.1.2 fixes a regression
of 6.1.1, where the exception of a loop block that samples its loop too early did not reach the code that sent, and a
transaction with two switches that did not end. No code has to change.

5.0.1

Requires SodaFlow.Bindable.ObjectModel.Core 5.x and SodaFlow.FSharp 6.x, as 5.0.0 did. An update to this version also
moves a project to SodaFlow.Bindable.ObjectModel.Core 5.1.0 and SodaFlow.FSharp 6.1.0 or later, where 5.0.0 took 5.0.0
and 6.0.0 or later.

The message of a command with an option parameter that refuses its parameter names the type of the parameter that the
binding supplied: "... must be of type System.Int32, Microsoft.FSharp.Core.FSharpOption`1[...], or null, but it is
System.String." Each other command gets the same addition from SodaFlow.Bindable.ObjectModel.Core 5.1.0.

5.0.0

Requires SodaFlow.Bindable.ObjectModel.Core 5.x and SodaFlow.FSharp 6.x, which ship in the same release.

Upgrading from an earlier major version: https://morsecode-software.github.io/SodaFlow/docs/upgrading.html lists each
change to make, for this package and the others.

BREAKING: IBindableAction, IBindableFactory, and BindableFactory move from SodaFlow.Bindable.ObjectModel to
SodaFlow.FSharp.Bindable.ObjectModel, the name of this package. The C# package SodaFlow.Bindable.ObjectModel has three
types with the same full names, so a C# project that saw both packages could name none of them. The types of
SodaFlow.Bindable.ObjectModel.Core, such as IOneWayBindableValue<'T> and SynchronizationContextBindingScheduler, stay in
SodaFlow.Bindable.ObjectModel, so a file that names one of them opens both. An F# assembly built on 4.x must be built
again.

BREAKING: ToOneWayToSource is gone, in both overloads, with IOneWayToSourceBindableValue behind it. A value the
view writes and also shows is a two-way value: CreateTwoWay on a CellSink, or on a Cell with a StreamSink for the
edits. Something the view only sends is a bindable action whose CommandParameter carries the value. The core package's
notes say why the write-only value went.

BREAKING: BindableFactory is sealed. It has no virtual member, and a test replaces IBindableFactory, not the class, so
a type that inherits BindableFactory no longer compiles; implement IBindableFactory, or wrap a BindableFactory, instead.

BREAKING: the members of IBindableFactory take the names of the C# members. ToOneWay, ToTwoWay, ToBindableAction,
and ToBindableOptionAction are now CreateOneWay, CreateTwoWay, CreateBindableAction, and CreateBindableOptionAction.
They make a bindable and do not convert one, as the C# names say. Rename each call; the parameters did not change.

Changed: CreateBindableAction builds a command that works for each sink that reaches it. For a StreamSink<'T option> it
builds the command of CreateBindableOptionAction, where it built one that threw at each Execute for a null and for a
value of the inner type. For a StreamSink<unit> that reaches it from a function that is generic in 'T, it builds a
command that ignores its CommandParameter, where it built one that accepted only a unit. CreateBindableOptionAction, and
CreateBindableAction with a sink whose type is StreamSink<unit> at the call, are still the calls to write.

In SodaFlow.Bindable.ObjectModel.Core 5.0.0, a transaction that posts to the binding thread through
SynchronizationContextBindingScheduler no longer runs the transaction start hooks a second time, which made a
TimerSystem read its clock and send Time twice. In the same release, a one-way bindable value and a command's CanExecute
no longer show a value from a transaction that failed. Also in that release, a refresh, a two-way write, or a command
that a nested message loop delivers into a transaction that then fails is no longer lost, and a command disposed before
its deferred send no longer fires. That package's notes have the details of each.

Fixed, through SodaFlow.Bindable.ObjectModel.Core 5.0.0: with BindingScheduler.Immediate, a chain of more than 32
notifications whose handlers each send no longer throws DeferredChainLimitException. A notification caused by a send in
a handler now arrives after that handler returns, as on a dispatcher. That package's notes have the details.

Added: a BindableFactory constructor that also takes a handler of failed writes, a BindableWriteFailure -> unit. A
two-way value from that factory gives a write that the graph threw on to the handler, on the binding thread, instead of
throwing it there, so an application can report it and carry on. By then the graph has discarded the failed transaction
and the control shows the cell's value again. A handler that throws sends its exception to the binding thread, as
before. An exception from a PropertyChanged or CanExecuteChanged handler does not go to it, and the constructor without
a handler behaves as before. BindableFactory.createWithWriteFailureHandler takes the scheduler and the handler, and
gives the factory as an IBindableFactory, as BindableFactory.create does.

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

Added: BindableFactory.create, which takes a scheduler and gives the factory as an IBindableFactory. F# implements an
interface explicitly, so a BindableFactory has no member to call until it is cast; create does the cast. The
constructor stays.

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

The floor on SodaFlow.FSharp moves up from 5.0.0 to 5.0.1, the version already released.

4.0.0

BREAKING: the functions of the Bindable module are gone - oneWay, twoWay, twoWayCS, oneWayToSource, oneWayToSourceCS,
toBindableAction and each of their WithComparer, WithScheduler, WithValue, AndIsEnabledCell and other forms. A bindable
comes from an IBindableFactory, and from nothing else: ToOneWay, ToTwoWay, ToOneWayToSource and ToBindableAction take
the same arguments, less the scheduler. Each function that took a scheduler let a view model pass one different from the
one it was given, and each one that did not let the bindable find one for itself.

Adds ToBindableOptionAction to IBindableFactory, the command whose CommandParameter can be null, a 'T, or a 'T option.
Only the removed toBindableActionWithOptionalValue functions built it before.

BREAKING: BindableFactory takes a scheduler, where the scheduler was optional, and throws ArgumentNullException for
null. Build one factory at startup, on the UI thread:

BindableFactory (SynchronizationContextBindingScheduler.Capture ())

and give it to each view model. A test gives BindingScheduler.Immediate. SodaFlow.Bindable.ObjectModel.Core's notes say
why there is no fallback now.

Requires SodaFlow.FSharp 5.x and SodaFlow.Bindable.ObjectModel.Core 4.x. SodaFlow.FSharp 5.0.0 has breaking changes of
its own - listenOnce is weak now, among others - and its notes list them.

3.0.2

Adds the package icon that nuget.org shows beside this package. No source file changed since 3.0.1.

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

BREAKING: three functions are renamed, because their arguments are now in the order the rest of the module uses -
scheduler before comparer. oneWayWithComparerAndScheduler, twoWayWithComparerAndScheduler and
twoWayCSWithComparerAndScheduler become oneWayWithSchedulerAndComparer, twoWayWithSchedulerAndComparer and
twoWayCSWithSchedulerAndComparer, taking their arguments in that order too.

One-way-to-source gains the scheduler variants the other three already had: oneWayToSourceWithScheduler,
oneWayToSourceWithSchedulerAndComparer, oneWayToSourceCSWithScheduler and oneWayToSourceCSWithSchedulerAndComparer. A
scheduler is what identifies the binding thread, so passing one is what lets that bindable's Value throw when it is
touched from another - see SodaFlow.Bindable.ObjectModel.Core.

Otherwise this release moves to SodaFlow.Bindable.ObjectModel.Core 3.x and SodaFlow.FSharp 4.x, and would be a major for
either alone.

Worth reading that package's notes rather than skipping this: Execute now rejects null for every type argument, and
being a behavior change behind an unchanged signature, it is the kind that surfaces at runtime rather than at compile
time.

BREAKING: requires FSharp.Core 11.0.100, where it required 4.5.2. A consumer still on FSharp.Core 4.x cannot take this
release. Nothing in this package's own code turns on anything that changed between those versions - it compiles against
11.0.100 unaltered - but the floor is written into the package, so the requirement is real whether or not the code
exercises it. It moves because the shipping projects and the test projects now compile against one version of
FSharp.Core instead of disagreeing about it.

2.0.0

No code change. This release exists to move a dependency, and is a major version because of what moving it does to a
consumer.

Dependencies between these packages are now declared as ranges bounded at the next major, so NuGet refuses a pairing
which would fail rather than resolving it and leaving the failure until the code runs. This package now requires
SodaFlow.FSharp 3.x and SodaFlow.Bindable.ObjectModel.Core 2.x.

That ceiling is why this is not a minor version. Taking this release obliges a consumer to take those majors as well,
and one who names SodaFlow.FSharp directly, or who uses anything removed there, cannot adopt it without changing their
own code. A version they cannot adopt is not a minor one.

1.0.0

First release.

Exposes an FRP graph to a XAML binding engine, so a view model can hold cells and streams and let WPF or Avalonia bind
to them directly.

Bindable.oneWay cell a read-only observable property Bindable.twoWay cell editsSink the view writes, the graph decides
Bindable.twoWayCS cellSink the same, where the sink is the graph Bindable.oneWayToSource sink initial control state
pushed into the graph Bindable.toBindableAction sink an ICommand carrying no parameter
Bindable.toBindableActionWithValue sink an ICommand carrying its parameter

Each has WithComparer, WithScheduler and WithComparerAndScheduler variants; the command functions take AndIsEnabledCell
to drive enablement from a Cell<bool>. BindableFactory takes an optional IBindingScheduler for injection, which is how a
test substitutes BindingScheduler.Immediate for a real dispatcher.

The binding path is {Binding SomeProperty.Value} - the property name raised on PropertyChanged is always "Value".

A two-way value is optimistic: it shows the write immediately so it does not fight the caret, then reconciles against
the cell once the graph settles, correcting anything the graph normalized or rejected.

Bindables may be constructed on any thread, so a view model needs no knowledge of the binding thread. Every one of them
is IDisposable and holds a weak subscription, so a bindable that becomes unreachable without being disposed is collected
rather than rooted for the lifetime of the sink it observes. Writes never reach a sink from inside a callback.

Depends on SodaFlow.FSharp and SodaFlow.Bindable.ObjectModel.Core, so installing this brings the FRP operations along
with it.

Full notes: https://github.com/MorseCode-Software/SodaFlow/releases
