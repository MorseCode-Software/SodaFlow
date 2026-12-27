---
title: Denotational semantics
---

# Denotational semantics

SodaFlow implements the **denotational semantics of Sodium**, with one exception. The updates of
a new `SwitchC` do not fire for its first value, in the transaction that builds the switch. The
specification gives a step there. This is a decision of SodaFlow 6.0.0, and `Values()` still gives
that value. See the [upgrade guide](upgrading.md).

That is a stronger claim than "it behaves similarly." Sodium is one of the few
FRP libraries with a written formal specification: every primitive has a precise
mathematical meaning, independent of any implementation. Stephen Blackheath wrote
that specification, along with an executable reference implementation in Haskell.
SodaFlow inherits the model and is tested against it.

## Why this matters

Each primitive is a function over a timeline of occurrences, so questions like
*"if two streams fire in the same transaction, what does `Merge` produce?"* have
an answer derived from the specification rather than from reading the source.
That holds for the edge cases too: simultaneous events, a stream that feeds
itself, and a `switch` that changes the graph mid-transaction. When SodaFlow and
the specification disagree, SodaFlow is wrong.

The guarantees in [Transactions](transactions.md) and [Switch](switch.md) rest on
the specification.

## The specification

The paper and its executable Haskell reference are published in the Sodium
repository:

| | |
| --- | --- |
| Paper | [*Denotational Semantics of Sodium 1.1*](https://github.com/SodiumFRP/sodium/blob/master/denotational/Denotational%20Semantics%20of%20Sodium%20-%201.1.pdf) |
| Executable reference | [`sodium.hs`](https://github.com/SodiumFRP/sodium/blob/master/denotational/sodium.hs) — the semantics as runnable HUnit cases |
| Core definitions | [`Denotational.hs`](https://github.com/SodiumFRP/sodium/blob/master/denotational/Reactive/Sodium/Denotational.hs) |

The specification describes **Sodium**, so it uses Sodium's names.

## Reading further

The paper is short and worth reading directly. For the informal treatment of the
same model, Blackheath and Jones'
[*Functional Reactive Programming*](https://www.manning.com/books/functional-reactive-programming)
(Manning) is the best reference both for the Sodium basics SodaFlow inherits and
for Functional Reactive Programming in general.
