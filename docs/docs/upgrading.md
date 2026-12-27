# Upgrading

Each major version of SodaFlow has a guide of its own. Find the version that your project has, and
follow each guide from there, in order.

| Your project has | Follow, in order |
| --- | --- |
| SodaFlow 5.x, SodaFlow.Collections 2.x, SodaFlow.Bindable.ObjectModel 4.x, or SodaFlow.Functional 3.x | [Upgrading from 5.x to 6.0](upgrading-6.md), then [Upgrading from 6.x to 7.0](upgrading-7.md) |
| SodaFlow 6.x, SodaFlow.Collections 3.x, SodaFlow.Bindable.ObjectModel 5.x, or SodaFlow.Functional 4.x | [Upgrading from 6.x to 7.0](upgrading-7.md) |

The F#, async, and core packages have the version of the package that they go with. For example,
SodaFlow.FSharp, SodaFlow.Core, and SodaFlow.Async have the version of SodaFlow. Each guide has a
table of the versions that go together.

You can make the changes of more than one guide in one step, and build once at the end. The
compiler finds more of them when you first update to the last 6.x release and build there. That
release warns about some of the members that 7.0 removes, and it says what to write in their place.
