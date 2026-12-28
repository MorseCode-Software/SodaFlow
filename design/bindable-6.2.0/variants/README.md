# Variants of the 6.2.0 prototype

Each folder holds a variant of the prototype in `../prototype-library.patch`. Each patch applies to 9efb0ca1, the base of
this branch (`git apply`). `prototype-library.patch` changes the library only. `prototype-full.patch` also holds the
tests: those of the design, of #621, of the review, of `ModalDialogTests`, and of the first pull request (below).

The variants hold the three changes of the first pull request (local branch `perf/bindable-refresh-from-the-slot`,
not pushed): the two-way refresh reads the newest committed update, the batch is used again, and a batched refresh
registers no last action. The second pull request comes on top of the first.

## v1-short-frame

The prototype, with the form of the first pull request and four changes for the one-way update, the own scheduler,
and the construction:

1. The two-way refresh reads the newest update in the form of the first pull request (the outcome, then the value, then
   the outcome again), and not through a `SingleWriterSlot` object. The two counts of posts are ints.
2. A job of one action with no job below uses one frame of the thread, and writes only what a write reads: the
   scheduler, the context and the context before, the kind of the action, and the sent number. No free list, no batch
   in the frame, no scan of the jobs below.
3. `BindableValueBase` keeps its handlers in one field: null, the one handler, or a set of two or more. A raise with one
   handler makes one type test and reads nothing of the scheduler. Only a set looks at the fences. The two fields of
   the invocation list are gone.
4. The writer mark of #508 is a thread-static field, not a field of each two-way value. The batch numbers are ints that
   can wrap, compared by difference.

#508's `AWriteAfterAnUpdateOfTheGraphThatCameAfterTheFirstWriteStaysOut` is now
`…StaysOutWhereTheContextTells`: with no copies it asserts the result of 6.1.1, and with WPF copies the write stays out.

Tests (net10.0): the core bindable tests, 235, pass. Construction bytes on .NET 10 (make and dispose, with the timing
console in `../timing`): one-way value 520, two-way value 576, command 552, all the same as 5.1.1.

## v2-no-question-for-a-writable-refresh

v1, with no question for a writable refresh behind another action (`v2-against-v1.patch` is the one change). A job asks
only where an action that is no refresh waits behind another action, or where it runs inside a job, with no copy of its
own. On WinForms, a pair in one transaction then posts one item, as with 5.1.1.

The price, with a context that makes no copies (WinForms, and Avalonia within one priority): the answer of a control in
the rest of a job goes to the graph, as with 6.1.1. That is cases 11, 12, 14, 15 (R2), and 16. The first job of a WPF
thread too, because it cannot tell its own copy. These 11 tests fail, and they would need to assert 6.1.1's result:
`ASelectorAfterAHandlerThatOpensADialogKeepsTheSelectionOfTheTransaction` (R2),
`AnAnswerOfAControlStaysOutWhenADialogOpens(None, False)` and `(OneForEach, False)`,
`AJobPostsAQuestionOnlyWhereItNeedsOne(None, False, 2)`, the four cases of
`AListAndItsSelectionOfOneTransactionBothArriveAtASelector`,
`ASelectorThatClearsAndSelectsAgainGetsTheNewSelectionOfTheGraph`,
`AWriteInsideATransactionStaysOutWhileTheGraphHasANewSelection`, and
`EachBindableUpdatesAgainAfterTheContextRefusesARefreshThatWaitedForATransaction`.
Text typed in a dialog stays right (cases 3 to 10): a write that the scheduler is not sure of goes to the graph.
