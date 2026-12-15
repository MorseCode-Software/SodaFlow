# Contributing to SodaFlow

This file is for people who work on SodaFlow itself: how parts of the libraries work inside, how they are tested, and
how the packages are released. To use SodaFlow, start with the
[documentation](https://morsecode-software.github.io/SodaFlow/) instead. How to build and test the repository is in the
[README](README.md#building).

## Listener lifetimes inside the library

The [Listener lifetimes](docs/docs/lifetimes.md) page gives the rule a user follows. This is the machinery behind it.

### The machinery behind a combinator

`Listen` gives a handle that holds the stream, so the subscription lives exactly as long as the caller keeps the
handle. `ListenOnceAsync` has no handle to give, so it roots its listener in the keep-alive set of each root the stream
has, until the first firing or a cancellation. The listener holds the stream in turn, so the two form a cycle that the
collector reclaims together when the roots go. Neither permanently roots a stream by itself.

A combinator needs one more kind of subscription, and none of it is public. It binds *some other* listener to *a chosen*
stream's lifetime, and has it actively unlistened (its node disconnected from upstream) when that stream is collected,
rather than merely becoming unreachable. That is how a combinator keeps its own wiring alive. `Switch` subscribes to the
outer cell to learn when the branch changes, and to whichever inner stream is currently selected. The caller holds
neither, only the stream `Switch` returns. Both subscriptions are therefore attached to that returned stream, so they
live exactly as long as the result does. `Operational`, `LoopedStream`, and `TimerSystem` do the same thing.

To stop those listeners after the stream is gone, the library keeps a weak view of each one, which can unlisten it
without holding the stream. The inner subscription of `Switch` is replaced on every branch change, but attaching a
fresh listener each time would grow the attached-listener list of the stream without bound, so one listener whose
target can be re-pointed is attached once.

Application code never gets into that situation, which is why this machinery is internal rather than merely discouraged:
building a primitive this way needs the `Listen` overload taking a node, which is `internal`, and a handler that sends,
which throws. Earlier versions exposed parts of it: `AttachListener`, the weak view through
`GetListenerWithWeakReference`, `MutableListener`, and `Cleanup`. SodaFlow.Core 6.0.0 removed the last of them from the
public surface.

### Verifying it

These invariants are enforced by `SodaFlow.Tests.Memory`, which asserts them using weak references, the listener set
of the node, and the registry count of the manager, with no profiler. If you change cleanup behavior, those tests are
the specification.

## Conformance with the denotational semantics

The [Denotational semantics](docs/docs/semantics.md) page says that SodaFlow is tested against the specification.
`DenotationalSemanticsTests` transcribes the Haskell reference cases into both language surfaces, the same cases in
each, case for case, and asserts that SodaFlow produces the specified occurrences:

| | |
| --- | --- |
| C# | `src/CSharp/SodaFlow.Tests/DenotationalSemanticsTests.cs` |
| F# | `src/FSharp/SodaFlow.FSharp.Tests/DenotationalSemanticsTests.fs` |

They cover `Never`, `MapS`, `Snapshot`, `Merge`, `Filter`, `SwitchS`, `Updates`, `Split`, `Constant`, `Hold`, `MapC`,
`Apply`, and `Sample`, the primitives the paper defines, plus the .NET additions `Value`, `ListenC`, `ConstantLazy`,
`SwitchC`, and `SampleLazy`.

Each test drives a simulated timeline: streams are given fixed occurrences at integer times, the transaction at each
time is run, and the observed output list is compared against the value the specification requires.
`Test_Merge_TestCase` in C#, and `Merge: Test Case` in F#, for instance, pins down exactly what simultaneous
occurrences produce, which is the case most libraries leave undefined.

## Reactive collections

What the [Reactive collections](docs/docs/collections.md) page promises a user, and the costs it gives, rest on the
design below. None of it is public.

### What a stage holds

Each stage of a view keeps its own snapshot current with one graph node, and each change makes one small object, which
holds the two maps behind the visible keys of that stage.

Each collection and each view keeps one index from key to cell, and a change looks its keys up there. That is what
makes an edit of one row cost the same whether a hundred rows are bound or ten thousand. A cell that nothing holds any
more is skipped, even before the garbage collector reclaims it. The index is paid for when a cell is made: a few
hundred bytes for each cell.

The weak cache of `StateCell` is the one member where the split between the core and the language surfaces could
have cost something. The cache stays in the core and takes the projection from the wrapper, so neither surface pays
for an extra graph node. It is keyed by the projection as well as the key. Each language surface holds one projection
per cell type, and a cache belongs to the projection that filled it, so the C# and F# surfaces over one collection
cannot be handed each other's cells.

### How the chain stays incremental

Each stage keeps its own ordered key set and applies the operations from above.

| Stage | On upstream insert or remove | On upstream update | On upstream move |
| --- | --- | --- | --- |
| `Filter` | Test, add or drop | May enter, leave, or move | May enter, leave, or move |
| `SortBy` | Add or drop | Re-file, O(log n) | Re-file, O(log n) |
| `Take` | Re-window | Forwarded if inside the window | Re-window |

A re-file is one add of the key at its new sort value, with no removal first. When the comparer finds the new value
equal to the one filed, the add returns the key set it was given, so the usual update, one that leaves the sort value
alone, copies neither tree and needs no second position lookup.

`ViewUpdate` is what makes chaining work. A stage that saw no positional consequence still has to tell the stage below
that an item changed, because that stage may sort or filter on exactly the state that just moved.

An upstream move says the same thing, which is why it is re-filed rather than ignored. A re-file that moves a key
reports the move alone, so the move is the only operation carrying the new sort value of the key, and a stage below
has to file against it exactly as it would against an update. The `StateCell` of the row fires on one too, for the
same reason: the value is what moved the row.

That is the only thing a move ever means. A move caused by the order itself changing would break a filter below it,
which re-files a moved key under the order it already holds and so would keep the old one. It would also cost everything
else below it: every stage would re-file each moved key, and the `StateCell` of every moved row would fire, for values
that did not change. Thus, a stage whose order changes resets instead, and the stages below re-file what they hold under
the new order.

`Filter` preserves upstream order without tracking positions in the upstream list: it asks the key set of the upstream
for a new set under *the same order*, holding the members it kept. That keeps it O(log n) per changed key instead of
needing rank queries over a subsequence.

Re-filing a key on update stores the sort value it was filed under, so the old entry is removed with the comparison
that placed it. Otherwise, you are hunting a sorted set for an entry whose sort position has already moved underneath
it.

A state edit can never move a key in an order that makes its sort value from the key or from the identity. The order of
the root, the order of arrival, is such an order, and so is each filter directly above it. In such an order, a stage
skips the removal and the add that would find that out, which is worth about a tenth of an edit and a fifth of its
allocation, as `KeyedCollectionViewBenchmarks` measured it.

### Observing through a view

Observing through a view costs nothing over observing the collection directly, and that is only because of how it is
built. The natural implementation, lifting the cell of the collection against the keys of the view, costs about twice
an ordinary edit, because every observer becomes a node the propagation walks whenever the view moves at all, and a
reorder counts as moving. Holding membership per observer and calming it wins back about a quarter of that. The
library does neither. A view keeps its own index from key to cell, exactly as the collection does, so a change of the
view reaches only the cells of the keys it names and goes no further.

An edit of many keys in one transaction is the other case. Each cell that a change reaches asks the change whether an
operation names its key, and a change that names more keys than have cells reaches every cell. A scan of the
operations would make a wide edit against many observers pay for every observer against every operation, with almost
every comparison finding nothing. Thus, a `CollectionViewChange` with at least
`MinimumOperationsForIndex` operations builds a dictionary of its keys once it has answered `LookupsBeforeIndex` lookups
by a scan. Both constants are 8. A wide edit through a view therefore costs close to the same edit on the collection,
where the item change always answers from a dictionary.

### Optionality

`SodaFlow.Collections.Core` has no optional type of its own, and depends on neither `SodaFlow.Functional` nor anything
else beyond `SodaFlow.Core`. It answers in `TryGetItem`, `TryGetState`, `TryGetNewState`, and an internal index lookup
returning `-1`, and each language surface puts its own optional type back on top: `SodaFlow.Collections` adds
`Maybe<T>`, and `SodaFlow.FSharp.Collections` adds `option`. The sentinel does not escape: the only `IndexOf` either
surface exposes is the one answering `Maybe<int>` or `int option`.

It is the same reason `SodaFlow.FSharp` does not depend on `SodaFlow.Functional`, applied one layer down: nothing that
installs the F# collections package acquires `Maybe<T>`, which F# has no use for.

### Storage

`StateMap<TKey, TState>` is the seam where the storage strategy is chosen. `ImmutableStateMap` is the default: an
`ImmutableDictionary`, which is an AVL tree of hash buckets. An update is O(log n) and allocates only the path from
the root, about seventeen nodes per edit at 100k items. Measure before replacing it.

The contract an implementation must honor is that **a value returned by an instance never changes for the lifetime of
that instance**. SodaFlow reads the pre-transaction value of a cell during a transaction, so a snapshot that aliases
storage you have since mutated will silently report the future. An in-place strategy therefore has to version its
storage and serve older instances from a log, rather than handing back the live map.

`Fold` reads `Pairs` for its first value, not `Keys` with a lookup for each, which measured three times slower at every
size.

## Packages and releases

The [Which package do I install?](docs/docs/packages.md) page tells a user which packages to take and how their
versions relate. This is how the repository produces them.

### Why a wrapper and its core move together

`SodaFlow.Core` exposes its real work through `internal` members. Every wrapper, `SodaFlow`, `SodaFlow.FSharp`, and each
async, bindable, and collections assembly, reaches them through `InternalsVisibleTo`, which
`src/SodaFlow.Core/AssemblyInfo.cs` lists. Thus, a change to those internals binds the wrappers to one particular core
even when no public API moved. When that happens, the whole group takes a major version together, and the version
range on each dependency is what keeps an old wrapper off a newer core. The packing gives each dependency on a package
of this repository the range from the version it was built against up to, but not including, the next major of that
package or any prerelease of it, such as `[6.1.0, 7.0.0-0.0)`. The `AddUpperBoundToProjectReferenceVersions` target in
`src/Directory.Build.props` writes that range, and its comment gives the reason.

Each `PackageReleaseNotes.md` opens its newest section with one line that names the major of each package of this
repository it depends on, in one form: `Requires SodaFlow.Core 6.x and SodaFlow.Functional 4.x, which ship in the same
release.`

An F# function that reaches one of those internal members, or any other member a caller cannot see, carries
`[<MethodImpl(MethodImplOptions.NoInlining)>]` so that the F# compiler never inlines it into code that cannot see that
member, and no other public method of a wrapper, F# or C#, carries it. Any other method of an F# wrapper that reaches
such a member without the attribute must be one that a caller cannot inline: a constructor, or a method that a caller
cannot name, such as an interface implementation. `WrapperInliningTests` holds these rules for each wrapper package, in
that package's own test project: `SodaFlow`, `SodaFlow.Collections`, `SodaFlow.Async`, `SodaFlow.Bindable.ObjectModel`,
`SodaFlow.FSharp`, `SodaFlow.FSharp.Collections`, `SodaFlow.FSharp.Async`, and `SodaFlow.FSharp.Bindable.ObjectModel`.
The F# test projects share the IL reader in `WrapperInlining`, in `SodaFlow.FSharp.Tests.Assertions`.

In the C# wrappers `SodaFlow`, `SodaFlow.Async`, `SodaFlow.Bindable.ObjectModel`, and `SodaFlow.Collections`, and in the
core add-ons `SodaFlow.Async.Core` and `SodaFlow.Collections.Core`, each public member checks each reference argument
that must not be null before it does any other work, with `ThrowHelper.ThrowIfNull`, or with `?? throw` where the check
must be in an expression. Thus, a null fails at the call with an `ArgumentNullException` that names the argument, and
not later inside the core. A constructor that chains to another constructor passes the argument on, and the constructor
that it reaches checks it under the same name. Where the argument does not reach such a constructor, the chaining
constructor checks it in its initializer with `?? throw`, because the chained constructor runs before its body. An
argument whose type is a type parameter is not checked, because null can be a correct value of it. `NullArgumentTests`,
in the test project of each of these packages, calls each public member with each such argument null in turn. The test
projects share that check in `src/TestNullArguments.cs`.

A list argument whose elements are cells, streams, behaviors, or listeners is also checked for a null element, with
`Elements` in `SodaFlow.Core`. The member then throws an `ArgumentException` that names the argument and the index. The
operation in Core copies the list at the call and checks the copy, so the member still reads a sequence only once and
makes no second copy. Each `Impl` method in Core that takes such a list from a public member takes a `paramName` for the
check. `MergeImpl` also has an overload without one, which does not check. Only SodaFlow calls it, with lists that it
makes itself. `NullElementTests` covers each such C# member, and the F# tests cover `liftAll`, `mergeAll`, and
`orElseAll`.

`SodaFlow.Functional` follows the same rule, with a `ThrowHelper` of its own, because it does not use `SodaFlow.Core`.
Its `async` members check in a member that is not `async`, and await in a static local function, so the exception comes
at the call and not in the returned task. `FunctionalNullArgumentTests`, in `SodaFlow.Tests`, runs the check for it.

### Versions and tags

Each package versions independently from its own git tag prefix, via [MinVer](https://github.com/adamralph/minver).
Each packable project sets its own `MinVerTagPrefix`. Pushing `sodaflow-async-1.1.0` releases `SodaFlow.Async` at 1.1.0
and leaves every other package exactly where its own last tag put it.

| Package | Tag prefix |
| --- | --- |
| `SodaFlow` | `sodaflow-` |
| `SodaFlow.Core` | `sodaflow-core-` |
| `SodaFlow.Functional` | `sodaflow-functional-` |
| `SodaFlow.FSharp` | `sodaflow-fsharp-` |
| `SodaFlow.Async` | `sodaflow-async-` |
| `SodaFlow.Async.Core` | `sodaflow-async-core-` |
| `SodaFlow.FSharp.Async` | `sodaflow-fsharp-async-` |
| `SodaFlow.Bindable.ObjectModel` | `sodaflow-bindable-objectmodel-` |
| `SodaFlow.Bindable.ObjectModel.Core` | `sodaflow-bindable-objectmodel-core-` |
| `SodaFlow.FSharp.Bindable.ObjectModel` | `sodaflow-fsharp-bindable-objectmodel-` |
| `SodaFlow.Collections` | `sodaflow-collections-` |
| `SodaFlow.Collections.Core` | `sodaflow-collections-core-` |
| `SodaFlow.FSharp.Collections` | `sodaflow-fsharp-collections-` |

The analyzer and its code fixes are not packages, so they are not in the table. They ship inside `SodaFlow`, take its
`sodaflow-` prefix, and get the full version of each release as their assembly version, so that an IDE sees each release
of the analyzer as a different assembly.

A package with no tag on the commit being built keeps the version its last tag gave it, so a release only publishes
what actually moved.

### Trimming and native AOT

The `net8.0` build of each C# package runs the .NET trim, AOT, and single-file analyzers and fails on any warning, so
code that needs reflection can't reach a release unnoticed.

### How to release

A release pushes one tag for each package that changed, and the tag build of each tag publishes that one package to
nuget.org. The push is the release: nuget.org lets a version be unlisted, but never deleted or used again, so the checks
below come before it.

#### Before the first tag

1. Choose one commit on `main` whose build on GitHub is green, and tag every package of the release on that commit. A
   package declares each dependency at the version that the dependency has on the same commit, so tags on different
   commits can pair a package with a dependency that was built from other source. A patch of an earlier major comes
   from a maintenance branch in place of `main`; see [A patch of an earlier major](#a-patch-of-an-earlier-major).
2. Run `dotnet cake --target=Pack` on that commit. It builds and tests first. It fails for a package whose newest
   section of release notes is longer than nuget.org accepts, for any warning from the pack, and for a package with a
   stable version that depends on a prerelease. With `--tag`, and in a tag build, that last check covers only the
   package of the tag, which is the one package that the tag build publishes.
3. For each tag, run `dotnet cake --target=Verify-Release-Order --exclusive --tag=<tag>`. It fails for a tag that names
   no package, and for a package that compiles against a package here whose folder changed after that package's last
   tag, and it lists the packages to release first, in order. It does not see a change outside the folders of the
   projects, such as one in `src/Directory.Build.props`, so decide by hand which packages such a change releases.
4. Rehearse in a separate clone, and never push from it. Put every tag of the release on the commit there, run
   `dotnet cake --target=Pack`, and then, for each tag in the order below,
   `dotnet cake --target=Publish --tag=<tag> --nuget-source=<folder>`. Publish refuses a URL for a rehearsal, so
   nothing reaches nuget.org. Before each push into the folder, `Verify-Published-Dependencies` checks that the folder
   already has each dependency of the package from this repository, as it checks nuget.org in a real release.

#### The order

The tag of a package must be on GitHub before the tag of a package that compiles against it is pushed, because the tag
build reads the tags when it checks out, and `Verify-Release-Order` fails it when a dependency changed after the last
tag that it can see. The package must also be on nuget.org before the dependent publishes, because the
`Verify-Published-Dependencies` step fails the publish job otherwise. The project references give these waves:

- Wave 1, which compiles against no package of this repository: `SodaFlow.Core` and `SodaFlow.Functional`.
- Wave 2, which compiles against wave 1: `SodaFlow`, `SodaFlow.FSharp`, `SodaFlow.Async.Core`,
  `SodaFlow.Bindable.ObjectModel.Core`, and `SodaFlow.Collections.Core`.
- Wave 3, which compiles against waves 1 and 2: `SodaFlow.Async`, `SodaFlow.Bindable.ObjectModel`,
  `SodaFlow.Collections`, `SodaFlow.FSharp.Async`, `SodaFlow.FSharp.Bindable.ObjectModel`, and
  `SodaFlow.FSharp.Collections`.

A new reference between two packages can change the waves, and step 3 above shows it.

Push at most three tags at a time, with `git push origin <tag> <tag> <tag>`. GitHub creates no push event when more than
three tags are pushed at once ([Events that trigger
workflows](https://docs.github.com/en/actions/reference/workflows-and-actions/events-that-trigger-workflows#push)), so
`git push --tags` with more than three new tags starts no build and publishes nothing. This rule comes from GitHub's
documentation and was not tested here. A wave with more than three packages therefore takes more than one push. Each
Publish job waits for an approval in the `release` environment before it starts: open the run and choose "Review
deployments". Before the next wave, wait until each Publish job of the wave is green and nuget.org lists each version.
nuget.org validates and indexes a package for some minutes after it accepts the push.

#### When a tag build fails

The publish job is the last job, and it runs only when the build, the tests with coverage, and the inspection pass.
Thus, a run that went red before its Publish step published nothing, and the version is still free.

- A red "Verify release order" step lists the packages to release first. Tag them on the same commit, push those tags
  and wait for them as above, and then run the failed jobs again. For a tag that names no package, delete the tag and
  push the right one.
- A red "Verify the tagged commit is on main or on a maintenance branch" step means that the tag is on a commit that
  neither `main` nor a maintenance branch contains. Nothing was published. Delete the tag from GitHub and from your
  clone, and tag a commit of `main`. The step runs from the workflow file of the tagged commit, so it only stops a tag
  on a branch that already has the step. For a branch cut before 2026-12-08 and not updated from `main` since, the
  `release` environment is the guard; see [The settings that guard a release](#the-settings-that-guard-a-release).
- A red "NuGet login" step means that nuget.org refused to trade the job's token for a key, so nothing was published.
  The trusted publishing policy and the job disagree: the workflow file of the tagged commit does not name the
  `release` environment, or the policy names another one. For a tag on an old commit that is the guard at work, and
  the tag is the mistake. Otherwise correct the policy on nuget.org and run the failed jobs again.
- A red "Verify dependencies are published" step names each dependency that is not on nuget.org yet. Wait until
  nuget.org lists it, and run the failed jobs again.
- A red "Publish" step that names two versions pushed nothing: the package has a version that the tag does not name.
  That comes from a second tag of the same package on the same commit. Delete the tag that is wrong. A tag whose
  version is not a SemVer version, such as `6.0.2.0`, stops earlier, at "Verify release order": delete it, and push
  the right one.
- A red "Create GitHub Release" step comes after the push: the package is on nuget.org, and only its GitHub Release
  is missing. Run the failed jobs again. Publish skips the version that nuget.org already has, and the step makes the
  release.
- A red build, test, or inspection means that the commit needs a fix. Fix it on `main`, and move only the tags that did
  not publish: delete each one from GitHub and from your clone, tag the new commit, and push again in order. A tag that
  published stays where it is, and its fix goes into the next version of that package. `Verify-Release-Order` checks
  the moved tags against the tags that stay.

Running a publish job again after it pushed its package does no harm: Publish skips a version that nuget.org already
has.

#### After the release

- Check that nuget.org lists each version of the release.
- When nuget.org has indexed the new versions, move the samples to them in a change of their own: the pinned versions
  in the `ViewModels` project of each sample, the lock files that a restore of each sample rewrites, and the changes to
  the source of the samples that the breaking changes of the release need. `samples/Directory.Build.props` says why the
  lock file must go with the version. Also update each sample README that quotes a version.
- Move the `Release` form of `SodaFlow.Benchmarks.Blotter` to the new versions, in its project file and in its
  `packages.release.lock.json`, so that its comparison is against the new release.
- The next change to a package starts a new section at the top of its `PackageReleaseNotes.md`, with the next version on
  a line of its own. The pack takes the notes from the first line of the file to the next line that holds only a
  version.

#### A patch of an earlier major

A fix for a major that `main` has moved past cannot be a commit of `main`, so it is released from a maintenance
branch. Name the branch `release/` followed by a name that ends in `.x`: `release/5.x` for the packages as they were
at `SodaFlow.Core` 5, or `release/collections-2.x` for one package. The ending matters. The tag build accepts a tagged
commit only when it is on `main` or on a branch that matches `release/*.x`, and the other branches that start with
`release/` do not match.

- Cut the branch from the last tag of that major, push it, and send each fix to it through a pull request, as for
  `main`.
- Tag and release from a commit of the branch, with the same checks and in the same order as above.
  `Verify-Release-Order` and MinVer read the tags that the tagged commit can reach, which on the branch are the tags of
  the earlier major.
- A branch cut from a commit older than the `release` environment has a workflow file that does not name it, and
  nuget.org then gives its tag build no key. In the first pull request to the branch, bring
  `.github/workflows/build.yml`, and the targets of `build.cake` that it calls, up to those of `main`.
- The "Latest" mark stays on the later major; see [GitHub Releases](#github-releases).

No maintenance branch exists yet, so this path has not been used. Rehearse it in a separate clone, as in step 4 above,
before the first tag.

#### GitHub Releases

The publish job makes a GitHub Release for each tag, after nuget.org takes the package, so a release needs no step by
hand. The title is the package and its version, such as `SodaFlow.Core 6.0.0`, and the text is the release notes in the
package that the job pushed. A version with a prerelease label makes a prerelease. GitHub marks one release "Latest",
and that is the newest stable release of `SodaFlow`, the package that a new user installs. The releases of the other
packages are not marked, because each package releases on its own schedule. A stable release of `SodaFlow` takes the
mark only when its version is higher than that of the release that has it, so a patch of an earlier major leaves the
mark on the later major. If someone has moved the mark to a release of another package, the next release of
`SodaFlow` takes it back.

The tags from before the job made releases get theirs one time, from `Backfill-GitHub-Releases`. Run it on a clone of
`main` with every tag fetched and `gh` logged in with write access to the repository:

```bash
git fetch --tags origin
dotnet cake --target=Backfill-GitHub-Releases --exclusive
dotnet cake --target=Backfill-GitHub-Releases --exclusive --create=true
```

The first run makes nothing. It lists each release that it would make, with its title, its kind, and the length of its
text, and the tags that would get no release. The text of each release is the section of its version in the
`PackageReleaseNotes.md` of its package, found as the pack finds the newest section. A tag whose version has no
section gets no release. The second run makes the releases, in the order of the dates of their tags, and skips a tag
that already has its release, so a run again does no harm.

#### The publish job between releases

The publish job runs only for a tag, so a change to it, or to an action that it uses, is not tried until a release.
Before a release that follows such a change, a prerelease tag of `SodaFlow.Functional`, such as
`sodaflow-functional-<version>-rc.1`, runs the whole job, the exchange of the publishing key with nuget.org included.
`SodaFlow.Functional` depends on no package of this repository, so its checks have nothing to wait for. The packages
that depend on it pack at their stable versions in the same build. A tag build checks only the tagged package for a
dependency on a prerelease, so they do not stop it. Before the push, put the tag on the commit and run
`dotnet cake --target=Pack --tag=<tag>`, which makes the check of the tag build. Without `--tag`, Pack checks every
package and refuses the stable ones that now depend on the prerelease. The cost is a prerelease version that stays on
nuget.org, where it can be unlisted but not deleted.

#### The settings that guard a release

A pushed tag is the release, and the checks in the workflow file only run where the tagged commit has them: GitHub
runs the workflow file of the tagged commit, so a tag on an old commit runs an old file. These settings live outside
the files of the repository, so they hold for every commit. A repository admin makes them once, and nothing in the tree
shows whether they exist, which is why they are listed here.

1. **The `release` environment, with a required reviewer.** The publish job names it (`environment: release` in
   `build.yml`). In the repository's Settings, under Environments, create `release`, select "Required reviewers", and
   add the person who releases. Leave "Prevent self-review" off, or the person who pushed the tag cannot approve the
   job. Each publish job then waits for that approval before it starts. Create the environment before the first tag
   build from a workflow file that names it: GitHub creates an environment that a workflow names and that does not
   exist, and the one it creates has no protection rules. To also refuse any ref that is not a release tag, choose
   "Selected branches and tags" under "Deployment branches and tags" and add a tag rule for `sodaflow-*`.
2. **The environment in the trusted publishing policy.** On nuget.org, in the policy of the account that the "NuGet
   login" step names, set "Environment" to `release`. The policy then holds only for a job in that environment. This is
   what stops a tag on an old commit: its workflow file has no `environment` line, so it gets no key, whatever else
   that file lacks. Set it when the change that names the environment is on `main`, and not before: until then a tag
   build of `main` has no environment either.
3. **A ruleset for the release tags.** A tag ruleset that targets `sodaflow-*` and restricts who may create, update,
   and delete a matching tag, with the person who releases on its bypass list. Then no other account can start a
   release or move a tag that published.

The first release after a change to any of these is its test, because only a tag runs the publish job. Do it with a
prerelease tag, as in [The publish job between releases](#the-publish-job-between-releases).

## Internal members the language packages build on

`SodaFlow.Core` and `SodaFlow.Collections.Core` give their work to the language packages through `internal` members, as
[Why a wrapper and its core move together](#why-a-wrapper-and-its-core-move-together) says. A consumer of a package
cannot call the members below, so the release notes of the packages do not describe them.

### SodaFlow.Core

`SodaFlow.Core` holds the timer system that the C# and F# packages give: the hook that sends `Time` and the alarms at
the start of each transaction, the scheduling with its timer thread, and the clocks. All of it is internal. Each package
keeps its public types and passes their members to it, with its own optional type for `At`, as `Debounce` does. Thus,
the two packages share one copy, and they cannot drift.

A one-shot listener gives the outcome of the transaction of its firing, and `ListenOnceAsync` and `listenOnceAsync` use
it. It gives the value once that transaction has committed, and the exception of a transaction that fails after the
stream fired, also where the transaction fails before the listener runs. For that, a transaction that fails tells each
queued step that it discards which exception failed it, and a step that carried a firing passes that on to a listener
that asks for it. Only this listener asks.

`TransactionInternal.AfterLast` takes an action that runs after every last action, with an alternative for a transaction
that fails that runs after every discard. `TransactionInternal.Outcome` is a small object a transaction allocates on
first request, with three states: unknown until the transaction has run its last actions or started its failure path,
committed once the last actions have run, and failed from the start of the failure path, before any release or discard
runs. Together they let an action that a transaction hands to another thread learn, when it runs there, whether the
transaction committed, and read the cell when it cannot yet know. `SodaFlow.Bindable.ObjectModel.Core` uses them so that
a one-way bindable value never shows a value from a transaction that failed.

`ListenOnceImpl`, which the language packages give as `ListenOnce`, and the one-shot listener under `ListenOnceAsync`
get their handle inside the transaction that attaches them, so no firing on another thread can come between the two. The
handler ignores a second firing in one transaction, as `OnceImpl` does. No stream in the public API fires twice in one
transaction, so that part guards against a defect in this library rather than anything a caller can do.

`ListenOnceRootableImpl` gives an `IRootableListener`. It is a one-shot listener that is weak until `Root` is called and
is held by the stream after that, until its first firing or its `Dispose`. A `Root` after either of those does nothing.
The `listenOnceAsync` of `SodaFlow.FSharp` uses it so that an async that never runs leaves no listener behind.

`TransactionInternal.AfterReleaseImpl` runs an action on the calling thread once the outermost transaction has released
the transaction lock, including when that transaction failed. Outside a transaction it runs the action at once. Actions
that throw do not stop the ones after them, and their exceptions come after the transaction's own, so no failure is
lost. Every outermost transaction checks for such actions as it releases the lock. `SodaFlow.Async.Core` uses it to
start its operations outside the lock.

`ChooseInternal` maps and filters in one node, where a map followed by a `FilterSome` builds two. The `FilterSome` and
`Choose` of `SodaFlow` and the `filterSome` and `choose` of `SodaFlow.FSharp` use it, and so do the per-key cells of
`SodaFlow.Collections.Core`, where it takes about a kilobyte off each cell. A language package turns its own optional
type into `MaybeInternal` in the function it passes, which reads the value with no callback, so the node allocates
nothing at a firing. `FilterSomeInternal`, which takes this library's own optional type, allocates no closure at a
firing.

`MutableListener.SetListener` stops the listener that it replaces. A set of the listener that is already the target
stops nothing.

A last action runs after the transaction has drained its queues, so a prioritized step that it queued would have nothing
left to run it. A transaction whose last action queues such a step, sends, or samples fails with an
`InvalidOperationException` that says so, and the failure discards the step, so the next transaction starts clean.
Nothing in this library's own last actions does this; the check is there to make the mistake loud rather than silent. A
last action can queue a last action, which runs in the same drain, and a post, which runs after it.

The invariant checks of the internal priority queue, which no caller can reach, throw `InvalidOperationException`.
Nothing in the library throws a bare `Exception`.

### SodaFlow.Collections.Core

`StateCellImpl`, `IdentityCellImpl`, and `ItemCellImpl` take a `CellProjection`, which holds the two functions that make
a cell's value and is the key of its cache. Thus, the per-key cell caches are keyed by the projection that fills them,
not by the projected type alone, and two callers that project to one type with different functions do not share a cache.
The language packages each hold one projection per cell type.
