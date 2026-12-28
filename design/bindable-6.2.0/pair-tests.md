# Tests of the declared selection (the pair)

This is the list that the build of the pair starts from. It follows `declared-selection.md`: the narrow rule, the
delayed notification of open point (i) (decided yes), and the list of the last `Items` raise that ended. Open point
(ii) was decided no. Its rows are documented limits here.

Each test gives four things:
- the source: a row of the table in `declared-selection.md`, a scenario of the review's `Scenarios.cs`, or a fault
  P1 to P5, H3, or H5;
- the setup: the scheduler, the model of the control, and the dialog where there is one;
- what is expected: the graph, the box, and the writes where they matter;
- the planted fault that the test must catch.

The names are sentences in PascalCase, as in `BindableListTests`.

## The models that the tests share

- **Schedulers.**
  - `Immediate`.
  - **Queue:** `SynchronizationContextBindingScheduler` on a context that queues and makes no copies.
  - **Copies:** the same, but each item runs with a copy of the context, as WPF does.
  - **Outside:** an `IBindingScheduler` of the test that posts each action as an item of its own.
- **Box models.** Each one binds `Items` and `Selected` the way a control does.
  - **Selector:** refuses an item that its list does not hold, and writes null for it. On a new list that does not hold
    its item, it writes null.
  - **Avalonia selector:** as the selector, but on each new list it writes null and then its old item again (P3).
  - **First-item box:** on each new list, it writes the first item of that list.
  - **Filtered box:** gets the list through a function that drops some items. It is not `Items`.
  - **Late-commit box:** keeps a pick and writes it only when a refresh "takes the focus" from it, in the raise of that
    refresh.
- **Dialog:** a nested pump, as in the review's `ModalDialogTests`, that runs the items that wait and then the inputs.
- **Graph log:** the values that the selection cell got, in order.

## 1. The window

1. `AWriteInTheRaiseOfItemsIsInTheWindow`
   - Source: rule 1, "one transaction, d second".
   - Setup: Queue, selector, a new list without the old item, and a new selection d.
   - Expected: the box's null stays out, and the graph log is [d]. The box ends at d.
   - Fault: the window ignores the raise of `Items`.
2. `AWriteInTheRaiseOfSelectedIsInTheWindow`
   - Source: rule 3, second branch.
   - Setup: Queue, selector, and `Selected` raises d while the box's list does not hold d. The newest list holds d. The
     delay of section 3 is off for this one case: the pair gets the list on the screen that is behind.
   - Expected: the box's null stays out.
   - Fault: the window ignores the raise of `Selected`.
3. `AWriteOutsideBothRaisesGoesToTheGraph`
   - Source: "user clears", with no list waiting.
   - Setup: Queue, selector, and the box writes null from an input.
   - Expected: the graph log is [null]. The box is null.
   - Fault: the window also holds outside the raises.
4. `TheWindowEndsWhenTheRaiseEndsAlsoAfterAThrow`
   - Source: by reading.
   - Setup: Queue, selector, and a handler of `Items` that throws. After the job, the box writes null from an input.
   - Expected: that null goes to the graph.
   - Fault: no finally around the raise counter.
5. `AWriteOfADifferentThreadIsNotInTheWindowOfTheBindingThread`
   - Source: the thread check of `Pair.cs`.
   - Setup: Queue. While `Items` raises, a second thread writes `Selected`.
   - Expected: the access check throws, as for each two-way value. It is not taken as an answer.
   - Fault: the window is not per thread.

## 2. The three conditions

6. `ANullStaysOutWhereTheGraphHasAValidNewSelection`
   - Source: rule 1 and 2, case 11.
   - Setup: Queue, selector, one transaction with [a, d] and d.
   - Expected: the graph log is [d], and the box ends at d.
   - Fault: rule 2 is off, so the null is sent.
7. `ANullGoesToTheGraphWhereTheGraphsSelectionIsNotInItsList`
   - Source: B176 case 2, "the selected row leaves".
   - Setup: Queue, selector, and a list without b while the selection cell keeps b.
   - Expected: the graph log is [null], and the box is null.
   - Fault: rule 1 does not test the graph's selection against its own list.
8. `ANullGoesToTheGraphWhereTheGraphsSelectionIsWhatThePairShowedBefore`
   - Source: rule 1, second part, and "the list keeps the selection" with a new list object.
   - Setup: Queue, selector, and a new list that holds b. The selection stays b.
   - Expected: no write stays out. The graph log has whatever the box wrote, as with 6.1.1.
   - Fault: rule 1 does not compare with "before".
9. `TheOldItemAgainStaysOutLikeANull`
   - Source: P3, L1.
   - Setup: Queue, Avalonia selector, and one transaction with [a, b, c, d] and d.
   - Expected: both null and b stay out. The graph log is [d], and the box ends at d.
   - Fault: rule 2 takes only null.
10. `APickOfADifferentItemInTheRaiseOfItemsGoesToTheGraph`
    - Source: C10, the wider form's loss.
    - Setup: Queue, selector, a dialog in a handler of `Items` before the box, and the user picks c and then b.
    - Expected: the graph log ends with the user's picks (b), as with 6.1.1.
    - Fault: the wider form, with no rule 2 in the raise of `Items`.
11. `AWriteOfTheGraphsSelectionGoesToTheGraph`
    - Source: rule 1, "w is the graph's selection".
    - Setup: Queue, selector, and the box writes d in the raise of `Items`.
    - Expected: it is sent, or it is harmless as equal. The graph log has no null.
    - Fault: a write equal to the graph's selection stays out, and the pair then gives it again and loops.
12. `TheGraphsNewestListIsTheCopyFromItsUpdate`
    - Source: the decision "a copy of the newest list".
    - Setup: Queue, and a counter of the samples of the items cell.
    - Expected: a write in the window takes no sample where the newest update committed.
    - Fault: the pair samples the items cell for each write in the window.
13. `TheGraphsNewestListIsASampleWhereItsUpdateDidNotCommit`
    - Source: PR 1's form.
    - Setup: Queue, and a second thread holds open a transaction that updates the list.
    - Expected: the decision uses the list after that transaction. A transaction that fails gives the list from before.
    - Fault: the copy is trusted when its outcome is not known.
14. `TheComparerOfThePairDecidesWhatTheListHolds`
    - Source: "equal rows, new objects", and "no Equals".
    - Setup: Queue, selector, items that are equal by a comparer of the test but are new objects, and a selection by
      reference.
    - Expected: membership follows the comparer of the pair.
    - Fault: the default comparer is used in place of the given one.
15. `AListThatHoldsNullTakesANullAsAnItem`
    - Source: "the list holds null".
    - Setup: Queue, selector, and the list [null, a, d] with selection d.
    - Expected: the box's null for the list is not "not in the list". It stays out only by rule 2 as "before". The box
      ends at d.
    - Fault: null is always taken as "not in the list".

## 3. The delayed notification of (i)

16. `ASelectionWaitsForTheListThatHoldsIt`
    - Source: N1.
    - Setup: Queue, selector. A handler of `Items` commits a second transaction ([a, e], e) between the two refreshes of
      the first one.
    - Expected: the box ends at e and the graph at e. With 6.1.1 the box is null.
    - Fault: no delay.
17. `ASelectionThatAJobInADialogGivesWaitsForTheEndOfTheRaiseOfItems`
    - Source: 16c.
    - Setup: Outside, selector, and a handler of `Items` before the box that opens a dialog. A job in the dialog gives e,
      and then d.
    - Expected: the box ends at d, and the graph at d. The box gets d only after its list.
    - Fault: no delay, or a raise again after the list, which Avalonia's binding drops as equal.
18. `ADelayedSelectionIsRaisedOneTime`
    - Source: by reading.
    - Setup: as 17, with two selections while the list waits.
    - Expected: one notification of `Selected` at the end of the raise of `Items`, with the newest value.
    - Fault: one notification for each selection that waited.
19. `WhileASelectionWaitsThePairShowsWhatItShowedBefore`
    - Source: the delay.
    - Setup: as 16, and a handler of the test reads `Selected.Value` in the raise of `Items`.
    - Expected: the old value, until the delayed raise.
    - Fault: the getter gives the new selection during the delay.
20. `ASelectionThatNoComingListHoldsIsRaisedAtOnce`
    - Source: "selection z is not in the list".
    - Setup: Queue, selector, and a selection that the newest list does not hold either.
    - Expected: `Selected` raises at once. The box refuses it, and its null goes to the graph, as with 6.1.1.
    - Fault: the delay waits for a list that never comes.
21. `AWriteOfTheUserDuringTheDelayGoesToTheGraphAndTheDelayedRaiseShowsIt`
    - Source: the delay with a pick in a dialog.
    - Setup: as 17, and the user picks a (in both lists) in the dialog.
    - Expected: a reaches the graph. The delayed raise shows the graph's value at its end.
    - Fault: the delayed raise shows the selection from before the pick.

## 4. The list of the last raise that ended

22. `ABoxBehindADialogStillHasTheOldListWhileItemsRaises`
    - Source: the decision on "the list on the screen".
    - Setup: Queue, selector, and a handler of `Items` before the box opens a dialog. In the dialog a job gives `Selected`
      a value that only the new list holds.
    - Expected: the pair takes the old list as the list on the screen. The selection waits (section 3), the box ends
      at it, and the box writes no null that goes to the graph.
    - Fault: the list on the screen is the `Items` bindable's value, which is new when its refresh starts.
23. `TheListOnTheScreenChangesWhenTheOutermostRaiseOfItemsEnds`
    - Source: by reading.
    - Setup: `Immediate`. A handler of `Items` sends a new list, so a second raise of `Items` follows the first.
    - Expected: the list on the screen is the list of the raise that ended last.
    - Fault: it is set at the start of the raise.
24. `TheValueBeforeIsTakenAtTheStartOfTheOutermostRaiseOfItems`
    - Source: rule 1, "before".
    - Setup: as 23.
    - Expected: "before" is the value that the pair showed when the first raise began.
    - Fault: a nested raise takes "before" again.

## 5. What stays as in 6.1.1

25. `ATextBoxBesideAPairSendsWhatTheUserTypedWhenThePairsListTakesTheFocus`
    - Source: the review's text box rows, F1.
    - Setup: Queue and Copies, a late-commit text box on a plain two-way value, and a pair whose list raise takes the
      focus.
    - Expected: the text reaches the graph, also with an update of the text in the same job.
    - Fault: the pair's window reaches a value outside the pair.
26. `ATextBoxBesideAPairSendsWhatTheUserTypedInADialogOfThePairsList`
    - Source: the review's text box rows.
    - Setup: Queue, and a dialog in a handler of `Items` where the user types.
    - Expected: the text reaches the graph.
    - Fault: as 25.
27. `ACodeClearOutsideTheWindowGoesToTheGraph`
    - Source: C3 and C4, P2.
    - Setup: Queue, selector, and code that sets `Selected.Value = null` from a posted action, outside both raises.
    - Expected: the graph log is [null].
    - Fault: the first rule's wide window.
28. `ACodeClearInAHandlerOfSelectedGoesToTheGraph`
    - Source: C4.
    - Setup: Queue, selector. The user picks c, and a handler of `Selected` clears it one time.
    - Expected: the graph log is [c, null], as with 6.1.1.
    - Fault: rule 3's second branch takes each raise of `Selected`.
29. `AHandlerOfSelectedThatRefusesAnItemDoesNotLoop`
    - Source: P1, C5 and C6.
    - Setup: Queue, and a handler of `Selected` that writes null for c. The user picks c, or the graph sends c.
    - Expected: one null. The graph log is as with 6.1.1, and the context holds no item at the end.
    - Fault: the first rule's post again after a write stayed out.
30. `AHandlerOfSelectedThatRefusesAnItemDoesNotNestWithASchedulerThatRunsAtOnce`
    - Source: C7.
    - Setup: a scheduler that runs a post at once where it has access, and the handler of 29.
    - Expected: at most a depth of 1, and no stack overflow.
    - Fault: as 29.
31. `AUserPickWithNoListWaitingGoesToTheGraph`
    - Source: "user picks c".
    - Setup: Queue, selector, and an input picks c.
    - Expected: the graph log is [c].
    - Fault: the window is open outside the raises.
32. `AUserPickThatTheWaitingListHoldsGoesToTheGraph`
    - Source: "user picks c, the list waits and holds c".
    - Setup: Queue. A transaction ([a, c, d], d) waits, and an input picks c.
    - Expected: c is in the graph log. The end is as with 6.1.1.
    - Fault: a pick outside the window stays out.
33. `ACodePickOfAnItemThatTheListDoesNotHoldYetGoesToTheGraph`
    - Source: C8.
    - Setup: Queue, and a handler of `Items` sets `Selected.Value = "new"`, which the newest list does not hold.
    - Expected: as with 6.1.1.
    - Fault: rule 1 does not need the graph's selection in its list.
34. `APlainTwoWayValueStillSendsEachWrite`
    - Source: §5 of `declared-selection.md`.
    - Setup: B163's case with `CreateOneWay` and `CreateTwoWay`, and no pair.
    - Expected: the null goes to the graph, as with 6.1.1. B163 is unchanged for an application that changes nothing.
    - Fault: the pair's logic reaches plain values.

## 6. Documented limits

These hold the behavior that the page documents. They are not wanted results.

35. `AFirstItemBoxKeepsTheBehaviorOf611`
    - Source: P4, first-item rows.
    - Setup: Queue, first-item box, and one transaction ([a, d], d).
    - Expected: graph a and box a, as with 6.1.1. The page names these controls.
    - Fault: the wider form for each pair.
36. `AFirstItemBoxWithADialogInAHandlerOfItemsKeepsTheBehaviorOf611`
    - Source: 16b and 16c on first-item boxes.
    - Setup: as 17 with a first-item box.
    - Expected: the value that the delay gives (16c: a/a, 16b: b/b). The test pins it, and its comment says that the
      control is not supported.
    - Fault: none planted. This is a guard against a silent change.
37. `AFilteredBoxEndsAtNullForAnAddedAndSelectedItem`
    - Source: (ii), L1 and L2 on the filtered box.
    - Setup: Queue, filtered box (drops d), and [a, b, c, d] with d.
    - Expected: graph null and box null. The page says that the list must be `Items`.
    - Fault: none planted. This is a guard. A change toward proposal (ii) fails it on purpose.
38. `AUserClearInADialogOfItemsWhileANewSelectionComesStaysOut`
    - Source: H3, C9.
    - Setup: Queue, selector, a dialog in a handler of `Items`, the user clears in it, and a new valid selection d is
      in the same change.
    - Expected: graph d and box d. CONTRIBUTING.md names this.
    - Fault: none planted. This is a guard of the documented limit.

## 7. Schedulers

39. `ThePairKeepsTheSelectionWithImmediate`
    - Setup: `Immediate`, both orders of the sends.
    - Expected: d/d.
    - Fault: the window depends on a job of `SynchronizationContextBindingScheduler`.
40. `ThePairKeepsTheSelectionWithAContextThatMakesCopies`
    - Setup: Copies, both orders.
    - Expected: d/d.
    - Fault: the pair reads the synchronization context.
41. `ThePairKeepsTheSelectionWithASchedulerFromOutside`
    - Setup: Outside, both orders.
    - Expected: d/d.
    - Fault: as 39.
42. `ThePairGivesTheSelectionAgainWithNoPostOfItsOwn`
    - Source: P1 and P5.
    - Setup: Queue, and a counter of the context's posts, in case 11 and case 12 (selection first).
    - Expected: no post more than the plain values make.
    - Fault: the first rule's post.
43. `AGivenAgainSelectionDoesNotRunInADialogBeforeTheBoxHasItsList`
    - Source: P5.
    - Setup: Queue, Avalonia selector, and a dialog in a handler of `Items` before the box.
    - Expected: the box ends at d.
    - Fault: the selection is given again from a post that a nested pump runs.
44. `TwoPairsOnOneSchedulerAreIndependent`
    - Setup: Queue, two pairs in one transaction, and a dialog in a handler of the first pair's `Items`.
    - Expected: each keeps its own selection. The window of one pair does not hold for the other.
    - Fault: a static window.

## 8. Disposal

45. `DisposeOfThePairDisposesItsTwoValues`
    - Expected: no notification after it. A write after it throws, as for a two-way value.
    - Fault: one of the two is not disposed.
46. `ADisposeInARaiseOfItemsEndsTheWindowAndRaisesNoDelayedSelection`
    - Setup: Queue, and a handler of `Items` disposes the pair while a selection waits.
    - Expected: no raise of `Selected` after the dispose, and no throw.
    - Fault: the delayed raise runs after the dispose.
47. `DisposeOfThePairStopsItsListenerOfTheItemsCell`
    - Setup: a weak reference to the pair after its dispose.
    - Expected: the cell holds no reference to the pair.
    - Fault: the listener of the copy of the newest list stays attached.

## 9. Threads

48. `AnotherThreadThatSendsBothKeepsTheSelection`
    - Source: "another thread sends both".
    - Setup: Queue, and a second thread sends 20 transactions of ([a, dN], dN).
    - Expected: the box and the graph end at d19.
    - Fault: the copy of the newest list is read with no barrier.
49. `AnotherThreadThatSendsWhileTheLoopRunsKeepsTheSelection`
    - Source: "another thread sends while the loop runs", H5.
    - Setup: Queue, selector, and a second thread sends 30 times while the test pumps.
    - Expected: the box and the graph end at the last value. For first-item boxes this is H5: the test records the
      result for the library, and it does not assert it until the rerun that H5 asks for.
    - Fault: as 48.
50. `ACopyOfTheNewestListFromAFailedTransactionIsNotUsed`
    - Setup: Queue, and a transaction that updates the list and fails after the pair's listener ran.
    - Expected: the pair decides with the list from before.
    - Fault: the copy is trusted by its value alone, with no outcome.

## 10. Control programs that only the Windows review can run

These are marked **WINDOWS REVIEW**. They use the review's gui and ava programs, with the pair of the library in place
of `Pair.cs`.

- **W1.** Real WPF `ListBox`, `ComboBox`, `TabControl`, and `DataGrid`, net10.0 and net481: every row of the table in
  `declared-selection.md`, both orders of the sends, and both orders of the listeners.
- **W2.** Real WinForms `ListBox` and `ComboBox` with a `BindingSource`, and with a direct `DataSource` (first-item, a
  documented limit), net10.0 and net481: the 346 rows. At most the 1 or 2 known differences from 6.1.1.
- **W3.** WPF and WinForms dialogs (`ShowDialog`, `MessageBox`, `DoEvents`, a WinForms dialog in WPF) in a handler of
  `Items`. Picks, clears, and typed text in the dialog, by `WM_CHAR` and by `SendMessage`. The results are as in
  sections 2, 5, and 6 (H3).
- **W4.** A text box beside a pair that commits on `LostFocus` or on validation. The pair's raises take the focus in
  both frameworks, and the text reaches the graph each time (F1).
- **W5.** WPF with `IsSynchronizedWithCurrentItem` and with a collection view: as 6.1.1 (documented).
- **W6.** Avalonia 11.3 and 12.1 headless, `ListBox`, `ComboBox`, `SelectingItemsControl`, and `DataGrid`, with the
  review's ava program: N1 and 16c must end with the box at the graph's selection.
- **W7.** H5, the race row, several runs on each framework.
- **W8.** The case of section 4 (a box behind a dialog that still has the old list), with real `ShowDialog` in WPF and
  WinForms.

## Counts

| Group | Tests |
|---|---|
| 1. The window | 5 |
| 2. The three conditions | 10 |
| 3. The delayed notification | 6 |
| 4. The list of the last raise that ended | 3 |
| 5. What stays as in 6.1.1 | 10 |
| 6. Documented limits | 4 |
| 7. Schedulers | 6 |
| 8. Disposal | 3 |
| 9. Threads | 3 |
| Total | 50 |
| Windows review programs | 8 |

## What the list shows to be unclear in the design

1. **Rule 3's second branch and the delay.** With the delay, `Selected` raises a selection that the list on the screen
   does not hold only when no newer list holds it. Rule 1 then keeps nothing out, because the graph's selection is
   not in its list. Is the second branch still needed? Test 2 needs the delay off to reach it. Decide to drop the
   branch, or name the case that still needs it.
2. **What `Selected.Value` gives during the delay.** Test 19 says the old value, and that is what the box must read.
   But view-model code that reads `Selected.Value` then sees a value that a plain two-way value does not give. The
   page must say so, or the getter must give the graph's value to code and the old one only to the box. The second
   cannot be told apart.
3. **What the delayed raise shows after a write in the delay.** Test 21 takes the graph's value at the end. The rule
   does not say it.
4. **"No refresh of `Selected` waits".** To give the selection again only where none waits, the pair needs the
   waiting state of its two-way value. That is internal to the library. A pair built from public parts, as in
   `Pair.cs`, compares values, which is not the same. The library form should read the flag.
5. **The outermost raise.** Rule 1's "before", the end of the window, the list on the screen, and the delayed raise
   all speak of "the raise of `Items`". With `Immediate` or a handler that sends, raises can follow or nest (tests 23
   and 24). The rule should say "the outermost raise" for each of them.
6. **The comparer.** The pair has a comparer of `T` for membership and for "before". `Items` is a one-way value of the
   list, and it compares lists by reference. A new list object that is equal raises, which test 8 relies on. The API
   has one comparer. Should it also be the comparer of `Items`? I think not, but the design should say it.
7. **The copy of the newest list.** It comes from the pair's own listener of the items cell, with PR 1's outcome form.
   The design does not say whether that listener is extra, or the `Items` value's own update, which is internal. This
   decides the cost of an update of the pair and the leak test 47.
8. **Disposal during a delay or a raise** (test 46). The design does not say it.
9. **H5.** Its expectation is open until the rerun (test 49, W7).
