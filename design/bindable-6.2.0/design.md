# 6.2.0: list and selection together, one job for each transaction, and work behind a dialog

One pull request on `fix/graph-exception-on-refused-refresh` (#628: the revert #627 and B143). It brings back B141 and
B163 (#505), B176 (#508), B192 and B177 (#615), and fixes R1, R2 and R3 of the review of #615. The tests of #505, #508,
#621, #615 (`ModalDialogTests`) and of the review (`ModalDialogReviewTests`) are in it.

A prototype of this design ran against all those tests; see "How this was checked" at the end. The prototype is a
check of the design, not the pull request.

## 1. Summary

Three things decide every case, and each one is cheap or only paid where it is needed.

1. **A job.** All the posts of one transaction to one `SynchronizationContextBindingScheduler` are one item of the
   context (B141, from #505), run with the refreshes of read-only values first (B163, from #505). A job that starts
   while another job of the thread is on the stack runs inside a message loop: it first runs the actions of the jobs
   below that are not refreshes and that wait (B192, from #615). The refreshes below wait until their action returns
   (R2, from #615's head).
2. **A write.** A write of a two-way value goes to the graph, as with 6.1.1, unless it is surely the answer of a
   control. It is that where all of these hold:
   - the value has a refresh in the queue for an update that no write of it made, and the cell holds a value different
     from the cached one (B176, from #508);
   - the innermost action of the thread is a refresh of this package's scheduler;
   - no message loop can be running between that refresh and the write. The scheduler is sure of that in three ways,
     and in no other:
     - **WPF's copies:** the job has a context of its own, and the write comes with it (from #615);
     - **queued before:** the refresh of the written value is in a batch that waited in the queue when the job started
       and that has not started. A message loop runs the items of its queue before the input of the user, so no loop
       ran (new; fixes R1 without a question);
     - **the question waits:** the job posted the question (from #615), and it has not run since the current handler
       of the notification began (new: a fence between handlers; fixes R2).
3. **The question** is posted only where a job needs it: an action that is not a refresh waits behind another action
   (B192, any context), or a writable refresh waits behind another action and the context gives the job no copy of its
   own (B177 and B163 on WinForms-like contexts). A question that runs inside the scheduler's own `Post` is not a loop
   (R3).

Three changes pay for the bookkeeping, so that every path allocates less and no measured path is slower:

- **The two-way refresh reads the newest update** where its transaction committed, in place of a sample in a new
  transaction. Each change of a cell is an update, so that value is the value of the cell. This replaces the kept sample
  of #508 and removes about 45 ns and 200 bytes from each two-way refresh and write.
- **The batch is used again.** A transaction no longer makes a `List<Action>` and its array (88 bytes, 608 for twenty
  actions).
- **A batched refresh registers no `Last` action.** This scheduler sends each batch, also after a failure, and tells
  each bindable of a batch that the context refused; the discard was only for schedulers from outside, which keep it.

Measured on .NET 10 against the tag `sodaflow-bindable-objectmodel-core-5.1.1` (6.1.1), section 5: every path allocates
less (88 to 752 bytes); the two-way update and write are 8% to 11% faster, a pair and the mixed batch 1% to 6%, twenty
values 15%, the answer that stays out 33%, the `ListenOn` row level or faster; **the one-way update is level (0.985 to
1.011 over the runs, inside the spread of 6.1.1's own code on the new core).** That row is the one to confirm with
thread cycles on Windows.

No case is worse than 6.1.1. What stays as in 6.1.1 (section 4, A to E): a selection with a scheduler from outside the
package (the selection cases that #508 had right with such a scheduler), the list set through `Dispatcher.Invoke`
(case 13), a write of a control in the same handler after a dialog closed, with no copies and a selection sent during
the job (21 and 22 with no copies), the field of a dialog that shows a value behind the handler (case 24, wrong in all
versions), and #508's test of an update that comes between two writes of a control in a job of one action with no
copies.

Simpler than the three together: no held writes (f40c390c), no kept sample and no sample in the write's transaction
(#508), no notification count for schedulers from outside (#505, #508), no marker interfaces (#505), no queue of
waiting actions filled at the start of each job (#615). What is new is small in idea: a number on each batch, and the
question asked again after a dialog closed.

## 2. The model

### 2.1 Jobs and batches

- **Batch.** Each post that a transaction makes to one `SynchronizationContextBindingScheduler` goes into the batch of
  that transaction: the refreshes of one-way values, two-way values and commands, and the actions of `ListenOn` and of
  `Post`. The batch goes to the context as one item after the after-last actions of the transaction. Where an after-last
  action waits behind the send (the post of `ListenOn`), the send moves to the end one time (`SendBatchLast` of #505). A
  failed transaction still sends its batch (its discard), as in 6.1.1.
- **Number.** A batch gets a number when it is made. Batches are made and sent inside transactions, which hold the lock
  of the process, so the numbers grow in the sequence of the sends, over all schedulers. The scheduler keeps the number
  of the newest batch sent (static) and of its newest batch that started (binding thread). A refresh in a batch returns
  that number to its bindable.
- **Other items.** A post with no transaction open is an item of its own (a refresh, such as the one after a write of
  the view, or an action). The question is an item of its own. A scheduler from outside the package gets each post, as
  in 6.1.1, and none of this applies to it.
- **Job.** Running one item is a job. Each job has a frame on a stack of the thread: its batch and the position in it,
  the context at its start and the one of the job before (for WPF's copies), whether the action that runs now is a
  refresh, the state of its question, and the number of the newest batch sent when it started. A job that starts while a
  frame is on the stack is **nested**: a message loop runs inside the action of the frame below.

### 2.2 The order inside a batch

As #505: first the actions before the first writable refresh, and every read-only refresh, in the sequence of the
posts; then the others in the sequence of the posts. Each action still finds at least the refreshes posted before it.
A batch whose read-only refreshes all come before its first writable refresh runs in the sequence of the posts with no
second pass. In place of the marker interfaces `IReadOnlyRefresh` and `IWritableRefresh`, the post passes a
`RefreshKind` and the batch keeps it beside the action, so a mixed batch needs no type test per action.

This is a rank: read-only 0, the rest 1. Option 2 of G110 adds rank 2 (section 8).

### 2.3 Jobs inside jobs (a dialog)

A nested job, and the question when it runs in a loop:

1. marks every frame below as "a loop ran" (their question no longer makes them sure);
2. runs the actions of the frames below that are not refreshes and that did not run, outermost first, each one taken
   from its slot before it runs (B192; R3: nothing runs twice);
3. then runs its own actions.

The refreshes of the frames below wait until the action on the stack returns, as at #615's head: if they ran in the
dialog, a control bound after the handler that opened it would get its selected item before its list (R2). The list
of #612 will finish its own operations first there (`RunRest`, section 8).

### 2.4 Is a write the answer of a control?

The setter of a two-way value keeps a write out of the graph (the cached value takes it, and the refresh in the queue
then gives the control the value of the graph) only where all of these hold. Every other write goes to the graph, as
in 6.1.1.

1. `refreshPosted == PostedForTheGraph`: an update that no write of this setter made has a refresh in the queue (#508;
   the write of this setter marks its own update with the writing thread).
2. The innermost frame of the thread runs a refresh (not a `ListenOn` handler, not a posted action, not the question).
3. The cell holds a value different from the cached one (#508). The value of the cell is the newest update where its
   transaction committed, or a sample where a transaction is open on this thread. Where neither is known (an update of
   another thread is in flight), the answer is "not different", and the write goes to the graph as in 6.1.1. That
   replaces #508's sample in the transaction of the write and its kept sample.
4. `SynchronizationContext.Current` is the context that the frame started with. A loop that sets its own context, as
   WPF does, runs otherwise.
5. Sure that no loop runs, by one of:
   - **(a) WPF's copies.** The frame's context is a copy that is not the captured context and not the context of the
     job before (#615's test, unchanged).
   - **(b) Queued before.** The refresh of this value is in batch *n*, the frame started when the newest batch sent was
     *m* ≥ *n*, and this scheduler has not started batch *n*. A message loop runs the items of its queue before the
     input of the user. A loop that ran since the job started would have run batch *n* before any input, so nothing that
     the user typed can find that refresh still waiting.
   - **(c) The question waits.** The frame posted the question and it has not run since the current handler began.
     While it waits, no loop ran in this handler: a loop would have run it before the first input.

(b) covers a job with one action, where no question is posted: R1, cases 17 and 18. It does not cover a refresh posted
after the job started (cases 6 and 7: the input of the dialog sends the update), nor a refresh in the rest of a job on
the stack (cases 3, 4, 11, 15): there, (a) or (c) decides.

### 2.5 When the question is posted, and the fences

A job posts the question at its start where:

- an action that is not a refresh comes after another action in the order of the batch (B192: a dialog of the first one
  must run it), in every context; or
- the frame has no copy of its own, and a writable refresh comes after another action, or the job is nested (B177 and
  B163 on contexts that make no copies).

One question of a scheduler is in the queue at a time; all frames that ask share it. When it runs inside a loop, every
frame on the stack learns that a loop ran. **Fences:** before the next action of a frame that asks, and, in a job that
asks, between two handlers of one `PropertyChanged`, a frame whose loop ran posts the question again. A dialog that one
handler opened has closed when that handler returns, so the next handler is sure again (R2). This is the only place
where the handlers run one at a time; elsewhere the event is raised as in 6.1.1.

If the question runs inside the call of `Post` that posts it, the context runs posts at once: that is not a loop, the
frame gets no question, and none of its writes is sure through it (R3). If the context refuses the question, the job
still runs, and none of its writes is sure through it.

### 2.6 The two-way refresh

The two-way value keeps the value and the outcome of its newest update in the slot that the one-way value already uses
(`SingleWriterSlot`). The refresh uses that value where the outcome is committed, and samples in every other case, as
before. Each change of the cell is an update, so a committed newest update is the value of the cell: the same claim
that #508's kept sample makes, used once more. The setter's rule 3 reads the same slot.

## 3. How each fault is fixed: traces

Contexts: "no copies" is a context that runs each job with the captured context (WinForms; the pump of the review);
"copies" is WPF.

**B141, one job for each transaction.** A one-way value listens before a `ListenOn` handler on the same cell. The
update posts the refresh (the batch is made, its send is an after-last action), and `ListenOn` adds its after-last
action behind it. The send finds an after-last action behind it and moves to the end; `ListenOn` posts into the same
batch; the batch goes as one item: [refresh, handler]. The handler waits behind a refresh, so the job posts the
question: two posts, where 6.1.1 made two items.

**B163, list and selection in one transaction, no dialog.** The batch holds [selected (writable), items (read-only)] in
either sequence; it runs items first. The selector gets its list, finds "b" gone, writes null. The setter: a refresh
for the graph waits, the cell holds "d" and the cache "b", the frame runs a refresh, the context is the frame's. With
copies, (a) is sure. With no copies, the writable refresh waits behind another action, so the job posted the question,
which waits: (c) is sure. The null stays out; the refresh of selected then gives "d".

**B176, two writes in one refresh (case 19).** The Avalonia box writes null, then its item again. The first write goes
to the graph where no different value is on its way (rule 1 or 3 fails), and posts a refresh for a write. The second
write finds `PostedForAWrite`, not `PostedForTheGraph`, so it goes to the graph too. **Case 20:** the selection fires
with the value it has; rule 3 finds no different value, and the null of the control goes to the graph.

**B177, text in a dialog, its update behind the handler in the same job (cases 3, 4).** The batch [open (read-only),
text (writable)]. Copies: the input of the dialog runs with the loop's context, rule 4 fails, the text goes to the
graph. No copies: the writable refresh waits behind the open refresh, so the job posted the question; the dialog's loop
runs it before the first input; the frame is marked; (c) fails; (b) fails (the batch of the text started); the text
goes to the graph. The refresh of the text then shows "typed".

**B177, the update comes in the same input (cases 6, 7).** The input sends "new" (a batch made after the job started),
then writes "typed". (b) fails because that batch was sent after the frame started; no question in a job of one
action; the text goes to the graph.

**B192, a `ListenOn` value behind the dialog (cases 1, 2).** The batch [open refresh, handler(1)] posts the question
(handler behind a refresh). The dialog's loop runs the question: it runs handler(1) from the frame below. An input
sends 2: its batch runs nested and first looks for waiting actions below (none left), then runs handler(2). Order:
handler 1, input, handler 2, closed.

**R1.** Job A [list] and job B [selected "new"] are both queued; A runs. Handler 1 of the list writes null. The cell
holds "new", the cache "old"; the frame runs a refresh; batch B (number *n*) was sent before A started and has not
started: (b) is sure. The null stays out. Handler 2 opens a dialog; it runs B nested; the refresh gives "new". The graph
got "new" only.

**R2.** The batch [items, selected] with no copies posts the question. Items raises its handlers one at a time (the job
asks). Handler 1 opens a dialog; the loop runs the question; the frame is marked. The dialog closes and handler 1
returns; the fence posts the question again. Handler 2, the selector, finds "b" gone and writes null: (c) is sure (the
new question waits). The null stays out; the refresh of selected gives "d"; the selector keeps "d".

**R3.** With a context whose `Post` runs the item at once, the question runs inside `Ask`, which posts it; it sees that
flag, returns, and the frame gets no question. A nested job takes each waiting action from its slot before it runs it,
and the outer loop skips empty slots, so each action runs once and nothing recurses. Both review tests pass, and #615's
test of the same.

## 4. The cases

Columns 6.1.1, #508 and "#615 head" are from the table in #615's description (its final head, c2138f0c), which came
from the author's case program. That program is not in the repository, so the other two columns come from tests:

- **#615 f40c390c:** `ModalDialogTests` (of the head) and `ModalDialogReviewTests` run against the library at f40c390c,
  and its own scheduler tests (all 43 pass there). "n/t" is a case that no test covers; I do not guess those.
- **Design:** the prototype passes every test named in the last column. A case with no test has the result that the
  rules of section 2 give, marked "(rule)".

The same tests against 6.1.1 (with B143) and #508 agree with the table of #615 where they cover a case, with one
exception noted at row 16: that test guards the order of the refreshes in the dialog, and 6.1.1 passes it.

| # | Case | Where | 6.1.1 | #508 | #615 f40c390c | #615 head | Design | Why, and the test |
|---|---|---|---|---|---|---|---|---|
| 1 | A `ListenOn` value behind the dialog comes before a later one (B192) | WPF, no copies | right | **wrong** | right | right | right | The nested job runs the waiting handler first. `AHandlerBehindADialogRunsBeforeTheJobOfALaterTransaction` (3 contexts) |
| 1 | same | own scheduler | right | right | right | right | right | As 6.1.1: each post is the scheduler's |
| 2 | A `ListenOn` handler behind the dialog runs while the dialog is open (B192) | WPF, no copies | right | **wrong** | right | right | right | The question runs it in the dialog. Same test ("handler 1" before "input") |
| 2 | same | own scheduler | right | right | right | right | right | As 6.1.1 |
| 3 | Text; its update is in the job of the handler (B177) | WPF, no copies | right | **wrong** | right | right | right | WPF: the loop's context (rule 4). No copies: the question ran (rule 5c fails). `ATextTypedInADialogReachesTheGraphWhenItsUpdateIsInTheSameJob` (5 cases) |
| 3 | same | own scheduler | right | right | right | right | right | As 6.1.1: no write stays out |
| 4 | As 3, and the first input also closes the dialog | WPF, no copies | right | **wrong** | right | right | right | The question runs before the first input. Same test (its one input writes and closes) |
| 4 | same | own scheduler | right | right | right | right | right | As 6.1.1 |
| 5 | Text; its update is in a later job | all | right | **wrong** | n/t | right | right (rule) | The later job runs in the dialog before the input, so the text has no refresh waiting |
| 6 | Text; its update comes in the same input, which also closes the dialog | all | right | **wrong** | **wrong** | right | right | Its batch was sent after the job started, so 5b fails. `…WhenItsUpdateIsInTheSameInput` (None, OneForAll, OneForEach; and own scheduler) |
| 7 | As 6, and the job of the handler has two actions | all | right | **wrong** | right | right | right | As 6. `…SameInput(None/OneForEach, True, False)` |
| 8 | As 4, with a scheduler captured below the priority of input | WPF | right | **wrong** | **wrong** | right | right | Rule 4. `ATextTypedBeforeTheQuestionRunsReachesTheGraphWhenTheContextMakesCopies` |
| 9 | Text in a dialog of a dialog | WPF, no copies | right | **wrong** | n/t | right | right (rule) | A nested job asks the question with no copies; WPF: rule 4. The order of handlers in two dialogs: `HandlersGetTheirValuesInSequenceInADialogOfADialog`, `TwoNestedDialogsRun…` |
| 9 | same | own scheduler | right | right | n/t | right | right | As 6.1.1 |
| 10 | A `ListenOn` handler in the dialog writes the text | all | right | **wrong** | right | right | right | The frame runs no refresh (rule 2). `AWriteOfAHandlerOfListenOnInADialogReachesTheGraph` (3) |
| 11 | A list and its selection in one transaction, no dialog (B163) | WPF, no copies | **wrong** | right | right | right | right | Read-only first; 5a (WPF) or 5c (the question waits). Scheduler tests of #505 and #508 |
| 11 | same | own scheduler | **wrong** | right | right | **wrong** | **wrong** | Same as 6.1.1, see A below. `ASchedulerThatPostsEachActionAloneSendsTheAnswerOfASelector` |
| 12 | As 11, the selection sent first | WPF, no copies | **wrong** | right | right | right | right | The batch puts the list first |
| 12 | same | own scheduler | **wrong** | **wrong** | **wrong** | **wrong** | **wrong** | Same as 6.1.1, see A |
| 13 | As 11, the list set in `Dispatcher.Invoke` | WPF | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see B |
| 14 | As 11, then a later handler opens a dialog | WPF, no copies | **wrong** | right | right | right | right | The write comes before the loop: 5a or 5c. `AnAnswerOfAControlStaysOutWhenADialogOpens(…, False)` (3) |
| 14 | same | own scheduler | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see A |
| 15 | As 11, and a handler before the control opens a dialog (R2) | WPF | **wrong** | right | n/t | right | right (rule) | 5a: after the dialog the job's own context is back |
| 15 | same (R2) | no copies | **wrong** | right | **wrong** | **wrong** | right | The fence asks again after the handler that opened the dialog: 5c. `ASelectorAfterAHandlerThatOpensADialogKeepsTheSelectionOfTheTransaction` |
| 15 | same | own scheduler | **wrong** | **wrong** | n/t | **wrong** | **wrong** | Same as 6.1.1, see A |
| 16 | As 15, and a job runs in the dialog | WPF, no copies | **wrong** | right | **wrong** | right / **wrong** (no copies) | right | As 15. `AnAnswerOfAControlStaysOutWhenADialogOpens(None/OneForEach, True)` checks that the refreshes behind the handler wait (f40c390c fails it; 6.1.1 passes it, as its control writes nothing there) |
| 16 | same | own scheduler | **wrong** | **wrong** | n/t | **wrong** | **wrong** | Same as 6.1.1, see A |
| 17 | A list, and its selection in the next transaction, no dialog | WPF | **wrong** | right | n/t | right | right | 5a, or 5b |
| 17 | same | no copies | **wrong** | right | n/t | **wrong** | right (rule) | 5b: the selection's batch waited in the queue (the mechanism of R1) |
| 17 | same | own scheduler | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see A |
| 18 | As 17, then a later handler opens a dialog (R1) | WPF | **wrong** | right | **wrong** | right | right | `AnAnswerOfAControlStaysOutInAJobWithOneActionWhenTheContextMakesCopies(False)` |
| 18 | same (R1) | no copies | **wrong** | right | **wrong** | **wrong** | right | 5b. `AnAnswerOfAControlInAJobWithOneActionStaysOutWhenALaterHandlerOpensADialog` |
| 18 | same | own scheduler | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see A |
| 19 | The control clears and selects its item again (B176) | all | right | right | right | right | right | Rule 1: the first write posts a refresh for a write. #508's tests |
| 20 | The item leaves the list, and the selection fires with its old value (B176) | all | right | right | right | right | right | Rule 3. #508's tests |
| 21 | A list set after the dialog closed; no job ran in it | WPF | **wrong** | right | n/t | right | right (rule) | 5a |
| 21 | same | no copies | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see C |
| 21 | same | own scheduler | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see A |
| 22 | As 21, a job ran in the dialog | WPF | **wrong** | right | **wrong** | right | right | `AnAnswerOfAControlStaysOutInAJobWithOneActionWhenTheContextMakesCopies(True)` |
| 22 | same | no copies, own scheduler | **wrong** | right | n/t | **wrong** | **wrong** | Same as 6.1.1, see C and A |
| 23 | A `ListenOn` handler runs before a post that the handler of a value makes | all | right | right | n/t | right | right (rule) | The handler is in the batch; the post is an item behind it |
| 24 | A field of the dialog shows an update of the job of the handler | WPF, no copies | **wrong** | **wrong** | n/t | **wrong** | **wrong** | Same as 6.1.1, see D |
| 24 | same | own scheduler | right | right | n/t | right | right | As 6.1.1 |
| 25 | A context that runs a post at once: each action runs once (R3) | runs at once | right | right | **wrong** | right | right | The question in its own `Post` is no loop; slots are taken before they run. Both R3 tests of the review, and `EachActionRunsOneTimeWithAContextThatRunsAPostAtOnce` |
| 26 | A context that runs items on many threads: each action runs once | many threads | right | right | n/t | right | right (rule) | Frames are per thread; an item runs one at a time, so the fields of the scheduler see one item at a time. Not tested here |
| R1 | = 18, no copies | | | | **wrong** | **wrong** | right | |
| R2 | = 15, no copies | | | | **wrong** | **wrong** | right | |
| R3 | = 25 | | | | **wrong** | right | right | |
| X | An update of the graph comes between two writes of a control, in a job of one action (#508's `AWriteAfterAnUpdateOfTheGraphThatCameAfterTheFirstWriteStaysOut`) | no copies | **wrong** | right | right | right only with a second action (the test was changed) | **wrong** | Same as 6.1.1, see E |
| X | same | WPF | **wrong** | right | n/t | right | right (rule) | 5a |

No row is right with 6.1.1 and wrong with the design (condition 2). The design is right wherever #615's head is right
(for row X, #615's head needs its changed test; with #508's test as written it gives 6.1.1's result too), and it adds
15, 16, 17 and 18 with no copies (R1 and R2 among them).

**Why some cases stay as in 6.1.1 (condition 4).** These are the selection cases that #508 had right and the design
does not:

- **A. A scheduler from outside the package (11, 14, 15/16 for #508 only where it had them, 17, 18, 21, 22).** #508
  kept the null out by counting the notifications that run (`RaiseAndCount`). That count cannot tell a control from the
  user: with such a scheduler a handler can open a dialog, and what the user types in it is inside a notification too
  (B177 for that scheduler, #508's own wrong rows 6 and 7). The scheduler gives no job, no copy and no item order that
  this package knows, so neither 5a, 5b nor 5c can apply. The count also cost about 2% on each refresh with such a
  scheduler (#505's comment). So a write with such a scheduler always goes to the graph, as with 6.1.1, and #615's
  head decided the same.
- **B. 13, the list set through `Dispatcher.Invoke` in the handler (WPF).** `Invoke` on the same thread runs with a
  context that is not the job's. That looks the same as a nested loop, which is what keeps B177 right with WPF. Telling
  the two apart needs the question on every WPF job with a writable refresh behind another action, which is the cost
  that condition 3 rules out.
- **C. 21 and 22 with no copies, where the control writes in the same handler that opened and closed the dialog, and
  the selection was sent during the job.** 5b does not apply (its batch came after the job started); the question
  cannot be asked again inside one handler; so the write goes to the graph. If the control writes in a later handler or
  a later action, the fence makes it sure, and the case is right.
- **D. 24.** The refreshes behind the handler must wait for it to return, or R2 comes back. Wrong in all versions.
- **E. X, with no copies and one action.** The update came during the job, from the handler itself or from another
  thread. 5b does not apply, and the job has no question. #615's head kept it right only by asking the question in every
  job of two or more actions, which costs on the 20-value and pair rows. With WPF it stays out (5a).


## 5. Cost

### 5.1 Where the cost goes, path by path

Every job pays a frame (one thread-static read, about fifteen stores, `SynchronizationContext.Current`) and the batch
numbers (a static increment under the transaction lock, a static store at the send, a store at the start). Every job
saves the `List<Action>` and its array (88 bytes, more for a large batch), the enumerator, and the `Last` registration
of each refresh: this scheduler sends each batch also after a failure and tells each bindable of a batch that the
context refused, so the discard of the bindable is not needed with it (a scheduler from outside still registers it).

| Path | What the design adds | What it removes |
|---|---|---|
| One-way update | The frame and numbers; a type test and a field read in `RaiseValueChanged` | The list and its array, the `Last` registration, the second `GetCurrentTransaction` in `Post` |
| Two-way update | As one-way; the update writes the slot (one interlocked increment) | As one-way, and the sample in a new transaction in the refresh (about 45 ns, 112 bytes) |
| Two-way write | #508's read of the cause and the writer mark (a store, a `try`/`finally`) | As two-way update: the write's update posts into a reused batch, and its refresh reads the slot |
| Pair in one transaction | No copies: the question, an item that finds no frame and returns, and the handlers through a cached list. Copies: nothing more | One list, one sample transaction |
| Mixed batch | As pair, and the order array (reused) | As pair |
| 20 one-way values | One frame for twenty actions | The list's four growths (608 bytes) |
| Value with a `ListenOn` handler | The question (6.1.1 made a second item here, so the posts are equal) | One of the two lists |
| An answer that stays out | Rule 5: the slot, the frame, the numbers | The write to the graph that 6.1.1 made: a transaction, an update, a batch and a refresh |

### 5.2 Measured

**Method.** A Release console on .NET 10 (the net8.0 build of the libraries), with the same source for each build:
6.1.1 is the tag `sodaflow-bindable-objectmodel-core-5.1.1` built from source with its own core; "control" is the
bindable code of 6.1.1 on the base of this pull request (9efb0ca1), to show the core alone; "#615 head" is c2138f0c.
One process for each build in each round, the builds rotated, 4 × 30,000 operations of warm-up for each path, then the
best of five runs of 20,000 operations; `Stopwatch` time (Linux has no thread-cycle counter) and
`GC.GetAllocatedBytesForCurrentThread`. The context is a plain queue; "copies" puts a new copy of the context around
each item, as WPF does. The ratio is the median over rounds of the paired ratio to 6.1.1.

The machine is a shared container. In the later runs a third to a half of the processes ran in a slow mode (every path
about 60% slower for the whole process). The table drops a process whose one-way update is more than 15% above the
best of its run, and gives the number of processes kept; the raw medians are in the files and say the same, with wider
spread. The harness sees what #615's own table saw for its head: `ListenOn` +5% to +8%, the mixed batch +6% to +11%.

| Path | 6.1.1 (ns) | Design, run 4 (final), no copies / copies | Design, run 3, no copies / copies | #615 head, run 3, no copies / copies | Control, run 2 | Bytes: 6.1.1 → design (no copies; copies +40) |
|---|---|---|---|---|---|---|
| One-way update | 549 / 559 | 0.985 / 1.009 | 0.992 / 1.011 | 1.023 / 1.029 | 0.995 / 0.990 | 640 → 552 |
| Two-way update | 620 / 634 | 0.888 / 0.896 | 0.899 / 0.899 | 1.037 / 1.028 | 1.017 / 0.986 | 752 → 552 |
| Two-way write | 660 / 669 | 0.902 / 0.917 | 0.932 / 0.921 | 1.067 / 1.044 | 0.996 / 0.991 | 752 → 552 |
| Pair in one transaction | 1042 / 1039 | 0.958 / 0.962 | 0.949 / 0.929 | 1.051 / 1.000 | 1.013 / 1.004 | 1168 → 968 |
| Mixed batch (two-way, then one-way) | 1007 / 998 | 0.950 / 0.992 | 0.966 / 0.939 | 1.106 / 1.058 | 0.997 / 1.006 | 1136 → 936 |
| 20 one-way values | 2644 / 2682 | 0.851 / 0.850 | 0.821 / 0.826 | 0.958 / 0.954 | 0.993 / 0.989 | 2680 → 2072 |
| One-way value with a `ListenOn` handler | 880 / 910 | 0.991 / 0.997 | 0.961 / 0.988 | 1.048 / 1.083 | 0.991 / 0.997 | 1120 → 944 |
| An answer of a control that stays out | 1515 / 1534 | 0.667 / 0.661 | 0.661 / 0.656 | 0.738 / 0.726 | 0.990 / 0.990 | 1720 → 968 |
| Processes kept | | 49 of 96 | 61 of 96 | (same run) | 78 of 96 | |

Run 3 and run 2 are of the form before the last change (a short path for a job of one action with no job below); run 4
is the final form. A run of the one-way row alone (30 rounds, 129 of 180 processes kept) gave 1.007 with no copies and
1.002 with copies, and the control 1.010 and 1.007.

**Reading.** Every row allocates less than 6.1.1. Every row with a two-way value, 20 values and the answer that stays
out are faster in every run. The `ListenOn` row is level or faster. **The one-way update is level: 0.985 to 1.011 over
the runs, which is inside the spread of the control (6.1.1's own bindables on the new core).** The first form of the
prototype was 3.3% slower there in a quiet run (16 of 16 rounds); three changes brought it level: the test of WPF's copy
only where it is needed, no `Last` registration for a batched refresh, and the short path for one action. I cannot
show it below 1 on this machine. If a run with thread cycles on Windows shows it above, the frame of a job of one
action with no job below can shrink to the stores that a write needs (its context, its sent number, "refresh").

### 5.3 Not measured

The question on a real dispatcher (a `BeginInvoke` on WinForms, a `DispatcherOperation` on WPF), net472, construction.

## 6. Known limits

1. **The assumption behind 5b and the question.** A message loop runs the items that wait in its queue before the next
   input of the user. That holds for WinForms (posted messages come before input messages), for WPF at the default
   priority (and WPF tells through its copies anyway), and for the pumps of the tests. A context that makes no copies
   and runs its posts below the priority of input would break it: 5b could keep out a value that the user typed while
   the update of that field waited in the queue from before the job, and the question could arrive after an input. This
   is #615's assumption for the question, applied once more; Avalonia's priorities should be checked with the probe.
2. **The cost of the question on a real dispatcher with no copies.** On WinForms a job with a writable refresh behind
   another action (a pair, a list and its selection) posts one more item: one more `BeginInvoke` and `PostMessage`. The
   plain queue of the timing shows almost nothing of that. On WPF the question is posted only where a `ListenOn` handler
   (or another posted action) waits behind another action, and 6.1.1 made two items there.
3. **Handlers one at a time only for `PropertyChanged` of the values, and only in a job that asks.** A dialog that one
   `CanExecuteChanged` handler of a command opens, followed by a control's write in the next handler of the same event,
   is not sure, and the write goes to the graph (6.1.1). A framework that puts all its bindings of an object behind one
   handler (WPF's `PropertyChangedEventManager`) gives one step for all of them; WPF has copies, so that only matters
   for such a framework on a context with no copies.
4. **An update of another thread in flight at the write.** Where the newest update of the value is not yet committed
   and no transaction is open, rule 3 does not know the cell, and the write goes to the graph (6.1.1). #508 took a
   sample in the transaction of the write there; that costs a special path for a race.
5. **The cases A to E above** stay as in 6.1.1.
6. **Size.** Each bindable gets two reference fields (the cached invocation list, 16 bytes). Each two-way value gets the
   slot object (about 40 bytes) and two fields in place of one. The first raise in a job that asks makes the
   invocation array once for each set of handlers. A scheduler keeps one spare batch (two small arrays). Construction
   was not timed.
7. **Not measured here:** net472 (net472 cannot run on Linux), real WinForms and WPF pumps, Avalonia.

## 7. What is reused, and what changes

**From #505, as is:** the batch of a transaction and `SendBatchLast` with `TransactionInternal.HasAfterLastActions`
(B141); the order of the batch (its two passes); the single entry `PostRefresh` with a kind; its tests in
`SynchronizationContextBindingSchedulerTests`; the order paragraph of `bindable.md` and the XMLDoc.
**From #505, changed:** the kind travels with the action in the batch (`RefreshKind[]` beside `Action[]`) in place of
the interfaces `IReadOnlyRefresh` and `IWritableRefresh`; the batch is a reused object in place of a `List<Action>`; the
counter `runningRefreshes` becomes the frame; the notification count for schedulers from outside goes (as in #615).

**From #508, as is:** `PostedForAWrite` and `PostedForTheGraph`, the mark of the writing thread
(`WriteAsTheWriter`, `WriteAfterRelease`), rule 3 (a different value on its way), the refresh that keeps its cause when
it posts again, its tests, and its text in `bindable.md` and the 5.1.2 note.
**From #508, changed:** the kept sample (`keptSample`, `keptSampleUpdate`, `TakeKeptSampleOrSample`), the sample in the
transaction of the write (`WriteAsTheWriterAfterASample`, `SampleAndWrite`, `sendStarted` and the catch filter) go. The
slot of the newest update replaces them for the setter and for the refresh, and a write whose update is in flight goes
to the graph.

**From #615, as is:** the question and its guard for a context that runs a post at once; the test for WPF's copies; a
nested job runs the waiting actions that are not refreshes first, and the refreshes wait; `ModalDialogTests` (all 39
cases pass with no change); its changes to the counts in `SynchronizationContextBindingSchedulerTests` and to
`ASchedulerThatPostsEachActionAlone…`; most of its text in `CONTRIBUTING.md` and `bindable.md`.
**From #615, changed:** the `JobStack` with a `Waiting` queue, which took every waiting action at the start of each
mixed job, becomes frames that point into the batch, and waiting actions are found only when a job nests. The question
is posted only where a job needs it (not for every job of two or more actions with no copies), and again after a loop
(the fences). Rule 5b is new. Each frame keeps its own question state (#615 kept it for the top job and cleared the one below at
the end of a nested job). `IsAnswerOfAControl` takes the number of the written value's batch.

**Tests:** all of #505, #508 (with #615's count changes), #621, #615 and the review. One test changes: #508's
`AWriteAfterAnUpdateOfTheGraphThatCameAfterTheFirstWriteStaysOut` (row X). #615 added a second read-only value to it;
that does not make this design ask the question. The proposal is to assert 6.1.1's result for one action with no copies,
and to add the same case with WPF copies, which stays out (see question 2).

**Size.** The prototype's library diff against the base is about +650 and -65 lines of code without comments and
empty lines (the scheduler class is about 560 such lines, against 114 in 6.1.1 and 347 at #615's head; #615 counted
+446 and -41 for the three pull requests together). It has fewer ideas than the
three together (no held writes, no kept sample, no notification count, no marker interfaces), but the batch object, the
frames and the fences are code. A pull request would be close to the size of #505, #508 and #615 together.

## 8. The follow-ups

**Option 2 of G110 (#616): easy.** Add `RefreshKind.ErrorsValue` with rank 2. `Batch.Add` marks a batch out of order
when an action of rank 0 or 1 comes after an errors refresh; `MakeOrder` adds a third pass for rank 2. An errors refresh
is a refresh for rule 2 and is not writable, so it posts no question. In a dialog, the refreshes behind the handler wait
until it returns, the errors last, so `ErrorsChanged` still comes after the value. One point for #616: its plan says
that the setter's correction of a refused write is a writable refresh in the transaction of the write. In 6.1.1, and
here, that refresh is posted after the transaction of the write closes (a separate item) where the graph refused the
write without an update. For option 2 the setter should post it from inside that transaction (from `WriteToGraph`), so
that it joins the batch before the errors refresh. That is a few lines in #616's pull request, not in this one.

**The list of #612, `RunRest` and the rule of a control's answer: easy.** `IPostedRefresh` gets `RunRest()`, empty for
the values (an internal interface on net472 has no default methods, so each class has an empty one). The frame keeps
the target of the refresh that runs (one store for each action). A nested job and the question call `RunRest()` on the
running refresh of each frame below, outermost first, before they run the waiting actions; the list raises its
remaining operations there. That is the rule "an action on the stack finishes its own rest before the rest of the
batch". The list posts through `PostRefresh` with its kind (read-only), so a write in one of its `CollectionChanged`
handlers is in a refresh for rule 2, and the list calls `Fence()` between its events in a job that asks, as the values
do between handlers. With a scheduler from outside the package no write stays out, for the list too, so it has no
state to share there.

## 9. Open questions for the owner

1. **Rule 5b and its assumption** (a loop runs the queued items before input; limit 1). It fixes R1, 17 and 18 with no
   question at all. Is the assumption acceptable for contexts with no copies, as it is for #615's question?
2. **Row X.** Change #508's test to assert 6.1.1's result for one action with no copies and add a WPF-copies variant;
   or ask the question in every job of two or more actions with no copies (#615's rule), at the cost #615 measured on
   the pair and 20-value rows?
3. **The three cost changes** (the two-way refresh reads the newest committed update; the batch is reused; a batched
   refresh registers no `Last` action) carry the "not slower" claim. The first form of the prototype, with the first
   two but not the third and not the short path for one action, was 3.3% slower on the one-way row; the rows with a
   two-way value keep a margin of about 45 ns only through the first. The design was not measured without them. In
   this pull request, or in a pull request of their own first? If first, the bar for this one moves.
4. **The question on WinForms** (limit 2): accept from this design, or measure on Windows with a real pump first?
5. **The one-way row** is level within the noise of this Linux machine (5.2). Is a run with thread cycles on Windows,
   as for #505, #508 and #615, required before merge?
6. **Handlers one at a time** (16 bytes a bindable), or a count of handlers kept by custom event accessors in its place
   (4 bytes, more code)?
7. **The page and CONTRIBUTING.md** promise one job for each transaction again (removed by #627). Keep #615's text with
   rule 5b and the fences added?

## 10. How this was checked

The prototype is a detached worktree of `fix/graph-exception-on-refused-refresh` (9efb0ca1) with:
`Transaction.HasAfterLastActions` (#505); `RefreshKind` in `IPostedRefresh.cs`; a new `SynchronizationContextBindingScheduler`
(batch object, frames, numbers, question, fences); `BindableValueBase` (handlers one at a time in a job that asks);
`OneWayBindableValue` and `BindableAction` (post with a kind); `TwoWayBindableValue` (#508's causes and writer mark,
the slot of the newest update, rule 5 through `IsAnswerOfAControl`, B143 unchanged). Tests: #621's
`SynchronizationContextBindingSchedulerTests` (with #505 and #508) with #615's count changes and B143's two tests,
`ModalDialogTests` of #615's head, `ModalDialogReviewTests`. Nothing was committed or pushed. The diff is kept beside
this file: `prototype-library.patch` (library) and `prototype-full.patch` (with the tests), against 9efb0ca1; the timing
console is in `timing/`, the raw results in `results-run1.tsv`, `ab2.tsv`, `ab3.tsv`, `ab4.tsv`, `ab1way.tsv`.

- `dotnet build … -c Release -warnaserror -m:1`: the library (net8.0) and the three bindable test projects (net10.0):
  no warning.
- **Core bindable tests, net10.0: 226 of 227 pass.** The one that fails is row X (#508's
  `AWriteAfterAnUpdateOfTheGraphThatCameAfterTheFirstWriteStaysOut`), as the design says. The C# wrapper tests (51)
  and the F# wrapper tests (25) pass.
- **`ModalDialogTests` and `ModalDialogReviewTests` (47 tests), same files against each version:** design 47;
  6.1.1 with B143: 35; #508: 17; #615 at f40c390c: 28 (it fails R1, R2, both R3 tests, the same-input text cases, and
  the copies cases of one action, among others).
- **Mutants of the prototype** (its first form, before the three cost changes), each built, each run on the whole
  core suite. Each fails at least one test besides row X, but the lever:

  | Mutant | Fails |
  |---|---|
  | No rule 5b (queued before) | R1 |
  | Rule 5b without "sent before the job started" | 6 text tests of #615 (the update comes in the same input; the first job of a thread; two contexts on a thread) |
  | No fences (handlers raised as one) | R2 |
  | No question for a writable refresh behind another action | 10 tests: R2, the four B163 tests of #505, `AnAnswerOfAControlStaysOutWhenADialogOpens(None, False)`, `AJobPostsAQuestionOnlyWhereItNeedsOne(None, False, 2)`, and three scheduler tests of #508 |
  | The two-way refresh always samples (lever off) | none: the lever changes only the cost |
  | The two-way refresh trusts the slot also where the update did not commit | 3 tests of failed transactions and the write that the graph threw on |

- **Not run:** net472 and net6.0 test targets, Inspect-Code, docfx, real WPF, WinForms or Avalonia controls, the
  author's case program of #615 (not in the repository).
