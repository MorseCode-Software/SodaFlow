using System;
using System.Collections.Generic;

namespace SodaFlow;

/// <summary>
///     The timer system of each language package. It reads the clock at the start
///     of each transaction, sends the time, and sends the alarms that are due.
/// </summary>
/// <remarks>
///     <para>
///         Alarms get to the graph through a transaction hook that the constructor
///         installs. When a transaction starts, the hook reads the current time,
///         runs each timer that is due, and sends the alarms. It sends the alarms
///         at one time together, and the alarms at different times in different
///         transactions.
///     </para>
///     <para>
///         Each package has its own public timer system, with its own optional
///         type, and passes each member to this object. The implementation arrives
///         through <see cref="ITimerSystemImplementationInternal{T,TTimer}" />, and
///         <see cref="At{TDeadline}" /> takes a function that reads the optional
///         type. Before, each package had a copy of this code, and the two copies
///         drifted.
///     </para>
/// </remarks>
/// <typeparam name="T">The type used to express a point in time.</typeparam>
/// <typeparam name="TTimer">The type of the handle that cancels a timer.</typeparam>
// ReSharper disable once InheritdocConsiderUsage - The type documents itself.
internal sealed class TimerSystemInternal<T, TTimer> : IDisposable
{
    private readonly IComparer<T> comparer;

    // In the sequence of the time of each event, and of its arrival for one time. An implementation
    // runs a callback out of its lock, and it can run timers on more than one thread. Thus, the
    // events can get to this set in a different sequence from their times.
    private readonly SortedSet<Event> eventQueue;

    // Gets each exception of a send in the start hook. That send runs at the start of a
    // transaction that some other code opened, and has nothing to do with it.
    private readonly Action<Exception> handleException;

    private readonly ITimerSystemImplementationInternal<T, TTimer> implementation;

    // The transaction hook. Dispose removes it, and the hook then runs in no transaction after that.
    private readonly IDisposable startHook;

    private readonly BehaviorSink<T> timeBehaviorSink;

    // The last value that the hook sent to Time, which is the time of the transaction that is open.
    // The hook writes it, and the commit of a deadline reads it. The two run with the transaction
    // lock.
    private T lastTime;

    // The arrival number of the next event. Only code that holds the lock on eventQueue uses this.
    private long nextEventSeq;

    /// <summary>
    ///     Starts <paramref name="implementation" />, and installs the transaction
    ///     hook.
    /// </summary>
    /// <param name="implementation">The clock and the wait.</param>
    /// <param name="comparer">Puts two times in order.</param>
    /// <param name="handleException">
    ///     Called with each exception from a wait for a timer, from a timer that
    ///     fires, and from a cancel at a new deadline.
    /// </param>
    internal TimerSystemInternal(
        ITimerSystemImplementationInternal<T, TTimer> implementation,
        IComparer<T> comparer,
        Action<Exception> handleException)
    {
        this.implementation = implementation;
        this.comparer = comparer;
        this.handleException = handleException;
        this.eventQueue = new SortedSet<Event>(new EventComparer(comparer));
        this.implementation.Start(handleException);

        // The caller gets no object to dispose when this constructor throws. Thus, a throw after the start
        // stops the implementation here. Before, a clock that threw at its first read left a thread with no
        // owner, and that thread read the clock again with no wait.
        try
        {
            this.lastTime = this.implementation.Now;
            this.timeBehaviorSink = new BehaviorSink<T>(this.lastTime);
            this.startHook = TransactionInternal.OnStartImpl(this.OnStart);
        }
        catch (Exception)
        {
            TransactionInternal.AfterReleaseImpl(this.implementation.Stop);

            throw;
        }
    }

    /// <summary>Gets the behavior of the current time.</summary>
    internal Behavior<T> Time => this.timeBehaviorSink;

    /// <summary>
    ///     Removes the transaction hook, and stops the implementation. This drops an
    ///     event that is due and not sent. A second call does nothing.
    /// </summary>
    /// <remarks>
    ///     In a transaction, the stop occurs when the transaction releases its
    ///     lock. The removal of the hook occurs at once. Thus, no alarm gets to the
    ///     graph after this call, also before the stop.
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage - This says what a disposal of a timer system stops.
    public void Dispose()
    {
        this.startHook.Dispose();

        // The stop waits for the timer thread to end, and an alarm on that thread opens a
        // transaction. In a transaction, that wait occurs while this thread holds the lock that
        // the timer thread waits for, and the two threads stop. Thus, the stop waits for the
        // release of the lock. With no transaction open, it occurs at once.
        TransactionInternal.AfterReleaseImpl(this.implementation.Stop);
    }

    /// <summary>
    ///     Gives a stream that fires at the time that <paramref name="deadlineCell" />
    ///     holds. A change of the cell that commits cancels the timer that the
    ///     previous value set, if that time is after the time of the transaction.
    /// </summary>
    /// <remarks>
    ///     The timer follows the cell through a transaction that fails. The cell
    ///     then keeps the deadline it had, and the alarm fires at that deadline.
    /// </remarks>
    /// <param name="deadlineCell">The time of the alarm, or no time.</param>
    /// <param name="read">Gives the time in a value of the cell.</param>
    internal Stream<T> At<TDeadline>(Cell<TDeadline> deadlineCell, Func<TDeadline, MaybeInternal<T>> read)
    {
        // A commit keeps the timer that it replaces where that deadline came before the transaction.
        // The new deadline can be at the same time. The two events then come in one transaction, and
        // the alarm fires one time.
        //
        // A wait on the alarm lives while a timer is set, or while a source of the cell can give a
        // new time. See AlarmReference.
        KeepListenersAliveImplementation waits = new();
        AlarmNode alarmNode = new();

        StreamSink<T> alarmStreamSink =
            new(
                keepListenersAlive: KeepListenersAliveInternal.Combine(
                    first: waits,
                    second: deadlineCell.KeepListenersAlive),
                coalesce: static (first, _) => first,
                node: alarmNode);

        // The timers of this At share one reference to the alarm.
        DeadlineTimer<TDeadline> timer =
            new(
                system: this,
                alarmReference: new AlarmReference(alarmStreamSink: alarmStreamSink, waits: waits),
                alarmNode: alarmNode,
                deadlineCell: deadlineCell,
                read: read);

        // The listen and the attach are in one transaction. See UnsafeAttachListener in Stream. The
        // timer is the action of the listen, thus each firing gives the timer its transaction.
        return TransactionInternal.Apply(
            code: static (transaction, _, state) =>
            {
                state.Timer.Build(transaction);

                return state.Alarm.AttachListenerInternal(
                    state.Deadline.Value(transaction)
                        .Listen(
                            target: Node<TDeadline>.Null,
                            transaction: transaction,
                            action: state.Timer,
                            suppressEarlierFirings: false));
            },
            state: (Alarm: alarmStreamSink, Deadline: deadlineCell, Timer: timer));
    }

    private void OnStart()
    {
        T t = this.implementation.Now;
        this.implementation.RunTimersTo(t);

        // This runs at the start of each transaction in the process, and most of them have no
        // event due. That path allocates nothing here: the list exists only when events are due.
        // No lambda in this method or in TakeDueEvents captures a variable. C# makes the closure of
        // a captured variable when control enters its scope, not when the lambda runs. Thus, a
        // capture here cost a closure at each start, also with no event due.
        List<Event>? ahead;

        while (this.TakeDueEvents(time: t, ahead: out ahead) is { } events)
        {
            T eventTime = events[0].Time;

            // An implementation removes a timer and then runs its callback out of its lock. A
            // transaction can start between the two and send a time after the time of the event.
            // The event then gets to the set after that time. Its alarm fires at its own time, and
            // Time does not go back. An event at the time that Time holds sends nothing.
            if (this.comparer.Compare(x: eventTime, y: this.lastTime) > 0)
            {
                this.SendTime(eventTime);
            }

            // A listener of an alarm that throws fails the transaction of the alarm, and the
            // alarm goes, as the sends of each failed transaction go. The exception goes to the
            // handler. Before, it left the hook, and failed the transaction that started.
            try
            {
                TransactionInternal.Apply(
                    code: static (_, _, due) =>
                    {
                        foreach (Event ev in due)
                        {
                            ev.Alarm.SendImpl(ev.Time);
                        }

                        return UnitInternal.Value;
                    },
                    state: events);
            }
            catch (Exception e)
            {
                this.handleException(e);
            }
        }

        if (ahead != null)
        {
            this.SetTimersAgain(ahead);
        }

        // The clock itself can go back, for example at the end of daylight saving time. Time
        // follows the clock then, as the clock is the authority for the current time. A clock that
        // did not move sends nothing: the updates of Time are its changes, as for each other
        // behavior. Before, this sent at each transaction, and each listener of the updates ran
        // with the value that Time held.
        if (this.comparer.Compare(x: t, y: this.lastTime) != 0)
        {
            this.SendTime(t);
        }
    }

    // A listener of Time that throws fails the send, and Time keeps its value. The exception goes
    // to the handler, and the transaction that started continues. The last time stays as it was,
    // thus the next transaction sends the time again.
    private void SendTime(T t)
    {
        try
        {
            this.timeBehaviorSink.SendImpl(t);
            this.lastTime = t;
        }
        catch (Exception e)
        {
            this.handleException(e);
        }
    }

    // Each event that is after the time of the clock, because the clock went back. The timer of such an
    // event fired on the timer thread before the clock went back. The start hook of its transaction then
    // read a time before the event. The event gets its own timer again, thus it fires when the clock gets
    // to its time. A change of the deadline after this revokes that timer, as it revokes each other timer.
    // Before, the event stayed in the queue with no timer, and only a transaction of other code sent it.
    private void SetTimersAgain(List<Event> ahead)
    {
        foreach (Event ev in ahead)
        {
            try
            {
                ev.Timer.SetAgain();
            }
            catch (Exception e)
            {
                this.handleException(e);
            }
        }
    }

    // The earliest events at or before time, which are all at one time, removed from the set. Null
    // where no event is due. The set is in the sequence of time, thus these are its first events.
    // Count and Min are properties of the set. FirstOrDefault is the LINQ method, which boxes the
    // enumerator of the set at each call, and this runs at each start of a transaction. The loop
    // below runs only when events are due, which is rare. It is a loop and not TakeWhile, because
    // the lambda of TakeWhile captured first, and that closure came at each call.
    //
    // OnStart calls this until it gives null. Each call removes the events of one time, thus the calls
    // remove the due events first. The last call finds no due event. Each event that is still in the set is
    // then after time, because the clock went back after its timer fired, which is rare. The last call removes
    // these events and gives them in ahead. For example, the set holds events at 5, 20, and 30, and the clock
    // went back to 10. The first call gives the event at 5. The second call gives null, and the events at 20
    // and 30 in ahead. Ahead is null in each call that gives events, and where no event is in the set.
    private List<Event>? TakeDueEvents(T time, out List<Event>? ahead)
    {
        ahead = null;

        lock (this.eventQueue)
        {
            if (this.eventQueue.Count == 0)
            {
                return null;
            }

            // ReSharper disable once NullableWarningSuppressionIsUsed - The set holds at least one event, thus
            // Min is not null.
            Event first = this.eventQueue.Min!;

            if (this.comparer.Compare(x: first.Time, y: time) > 0)
            {
                ahead = [.. this.eventQueue];
                this.eventQueue.Clear();

                return null;
            }

            List<Event> events = [];

            // ReSharper disable once ForeachCanBeConvertedToQueryUsingAnotherGetEnumerator - TakeWhile makes a closure.
            foreach (Event ev in this.eventQueue)
            {
                if (this.comparer.Compare(x: ev.Time, y: first.Time) != 0)
                {
                    break;
                }

                events.Add(ev);
            }

            foreach (Event ev in events)
            {
                this.eventQueue.Remove(ev);
            }

            return events;
        }
    }

    // The timer of one At. Only code in a transaction uses this object, thus the transaction lock
    // guards its fields.
    //
    // A change of the deadline sets the new timer in the transaction, and does not wait for the
    // commit. SetTimer throws on a stopped implementation. In the transaction, that throw fails
    // the transaction and the cell keeps its deadline. A throw after the commit comes when the
    // cell holds the new deadline, and that deadline then has no timer.
    //
    // The revoke of the previous timer waits for the commit. Before, the listener canceled it
    // immediately. When the transaction then did not commit, the cell kept its deadline with no
    // timer. The alarm fired at the deadline that did not commit.
    //
    // A failure discards the sends of a transaction, and not the graph that it made. Thus, an At
    // that a failed transaction made stays in the graph. However, the failure discards the first
    // deadline, or the step that gives it, and no timer is set. The cell does not change after that, thus no
    // change sets a timer. Thus, the timer reads the cell in the transaction that the failure opens.
    private sealed class DeadlineTimer<TDeadline>(
        in TimerSystemInternal<T, TTimer> system,
        in AlarmReference alarmReference,
        in AlarmNode alarmNode,
        in Cell<TDeadline> deadlineCell,
        in Func<TDeadline, MaybeInternal<T>> read) : StreamAction<TDeadline>, ILastAction, IAfterFailure
    {
        // The node of the alarm sink. The commit gives it the committed timer. See AlarmNode.
        private readonly AlarmNode alarmNode = alarmNode;

        private readonly Cell<TDeadline> deadlineCell = deadlineCell;
        private readonly Func<TDeadline, MaybeInternal<T>> read = read;
        private readonly TimerSystemInternal<T, TTimer> system = system;
        private readonly AlarmReference alarmReference = alarmReference;

        // The timer of the deadline that the cell holds.
        private MaybeInternal<AlarmTimer> current;

        // True after the first commit that this timer joins. After that commit, the timer agrees with the
        // committed deadline of the cell. A failure does not change the cell or the timer, thus the timer
        // does not read the cell again.
        private bool isCommitted;

        // The time that the implementation refused in the open transaction. See AfterFailure.
        private MaybeInternal<T> refused;

        // True while the transaction that changed the deadline is open.
        private bool isChanged;

        // True after the value of the cell in the open transaction. Build sets isChanged before that
        // value, thus isChanged does not show it. See Change.
        private bool hasValue;

        // The timer of the deadline that the open transaction gave.
        private MaybeInternal<AlarmTimer> pending;

        // The transaction that makes the At commits or discards this timer, also where the cell does
        // not give its first value in it. A body that throws before that step leaves no change.
        internal void Build(TransactionInternal transaction)
        {
            this.isChanged = true;
            transaction.Last(this);
        }

        // Each value of the cell, in the transaction that gives it.
        public override void Fire(TransactionInternal transaction, TDeadline value) =>
            this.Change(transaction: transaction, deadline: value);

        // The value stream of the cell gives one value in a transaction. AfterFailure gives the only
        // value of its transaction, because the steps after a failure send no value. Thus, a second
        // value is a bug in SodaFlow. The step throws, and does not continue with no sign. A second
        // value needs a revoke of the pending timer. Code that makes a second value possible must
        // add that revoke here. Before, the revoke was here, but no path ran it.
        private void Change(TransactionInternal transaction, TDeadline deadline)
        {
            if (this.hasValue)
            {
                throw new InvalidOperationException(
                    "A deadline timer got two values in one transaction. This is a bug in SodaFlow.");
            }

            this.hasValue = true;

            if (!this.isChanged)
            {
                this.isChanged = true;
                transaction.Last(this);
            }

            if (!this.read(deadline).TryGetValue(out T time))
            {
                return;
            }

            try
            {
                this.pending =
                    MaybeInternal.Some(
                        AlarmTimer.Create(
                            system: this.system,
                            time: time,
                            alarmReference: this.alarmReference));
            }
            catch (Exception)
            {
                this.refused = MaybeInternal.Some(time);

                throw;
            }
        }

        // The commit sets each field before the revoke. The revoke calls the implementation, which can
        // throw. The exception goes to the handler, thus the commit does not throw. Before, the cancel
        // came first. A throw then left the timer with a pending timer that did not commit, and the
        // timer did not register for a commit again.
        void ILastAction.Commit(TransactionInternal transaction)
        {
            MaybeInternal<AlarmTimer> replaced = this.current;

            this.current = this.pending;
            this.pending = MaybeInternal<AlarmTimer>.None;
            this.isChanged = false;

            // The node of the alarm sink keeps the committed timer, thus the release of a dropped alarm
            // revokes it. See AlarmNode.
            this.alarmNode.Committed = this.current.TryGetValue(out AlarmTimer committedTimer) ? committedTimer : null;
            this.hasValue = false;
            this.isCommitted = true;
            this.refused = MaybeInternal<T>.None;

            if (!replaced.TryGetValue(out AlarmTimer replacedTimer))
            {
                return;
            }

            // The time decides, and not the sequence of the timer thread and this commit. A deadline
            // at or before the time of this transaction came before the change. Thus, its alarm is a
            // true alarm, also where its event arrives after the commit. A deadline after that time
            // did not come before the change. Thus, its alarm does not fire, also where its event is
            // in the queue. Before, a commit kept a queued event and dropped each arrival after it.
            if (this.system.comparer.Compare(x: replacedTimer.Time, y: this.system.lastTime) <= 0)
            {
                return;
            }

            try
            {
                replacedTimer.Revoke();
            }
            catch (Exception e)
            {
                this.system.handleException(e);
            }
        }

        // The discard sets each field before the revoke, as the commit does. The revoke calls the
        // implementation, which can throw. That exception goes to the caller after the cause.
        void ILastAction.Discard(TransactionInternal transaction)
        {
            MaybeInternal<AlarmTimer> revoked = this.pending;

            this.pending = MaybeInternal<AlarmTimer>.None;
            this.isChanged = false;
            this.hasValue = false;

            if (this.isCommitted)
            {
                this.refused = MaybeInternal<T>.None;
            }
            else
            {
                TransactionInternal.AfterFailureImpl(this);
            }

            if (revoked.TryGetValue(out AlarmTimer revokedTimer))
            {
                revokedTimer.Revoke();
            }
        }

        // Where the cell reads a loop that the failed body did not define, the cell has no value.
        // The timer then stays with no deadline. See SwitchFailure.SampleOuter.
        //
        // A stopped implementation refuses each time, and an implementation can refuse a time that
        // it cannot wait for. The failed transaction gave that exception. A second refusal of the
        // same time adds nothing to it, thus the timer does not set that time again.
        void IAfterFailure.AfterFailure(TransactionInternal transaction)
        {
            // Only a timer that did not commit comes here. Discard queues the timer only while
            // isCommitted is false. RunAfterFailure runs it in the same lock, before a different
            // commit, and a firing of the deadline cell waits for Close. Thus, a committed timer here
            // is a bug in SodaFlow. The step throws, and does not return with no sign. A committed
            // timer that set a new timer can give a second alarm, where the previous timer fired
            // before its cancel. The throw sets no timer, and RunAfterFailure gives the exception to
            // the caller after the cause.
            if (this.isCommitted)
            {
                throw new InvalidOperationException(
                    "A deadline timer that committed is in the after-failure queue. This is a bug in SodaFlow.");
            }

            MaybeInternal<T> refusedTime = this.refused;
            this.refused = MaybeInternal<T>.None;

            if (!SwitchFailure.SampleOuter(this.deadlineCell).TryGetValue(out TDeadline value))
            {
                return;
            }

            if (refusedTime.TryGetValue(out T refusedValue) &&
                this.read(value).TryGetValue(out T time) &&
                this.system.comparer.Compare(x: refusedValue, y: time) == 0)
            {
                return;
            }

            this.Change(transaction: transaction, deadline: value);
        }
    }

    // One timer that At set. A transaction that fails revokes the timer that it set, and a
    // revoked timer sends no alarm. A cancel is not sufficient for that. The implementation can
    // fire the timer on its own thread while the transaction is open. The event is then in the
    // queue before the transaction fails. A commit revokes the timer that it replaces where that
    // deadline is after the time of the transaction.
    //
    // A revoke sets a flag, and an arrival after the flag sends no alarm. Thus, a revoked timer
    // does not fire, also where the implementation fires it after its cancel.
    //
    // The implementation holds the callback of each timer until the timer fires or until its cancel.
    // Thus, the timer does not hold the alarm sink. See AlarmReference. An event in the queue holds
    // the sink, thus a due alarm gets to the graph.
    private sealed class AlarmTimer
    {
        private readonly TimerSystemInternal<T, TTimer> system;
        private readonly AlarmReference alarmReference;

        // The handle from the implementation. Only code in a transaction uses this.
        private MaybeInternal<TTimer> handle;

        // True after a revoke. Arrive reads it and Revoke writes it, each with the lock on
        // eventQueue.
        private bool isCanceled;

        // The event of the callback, from the arrival until SetAgain. It stays after the event leaves the queue, thus it
        // also shows that the callback ran. Code that holds the lock on eventQueue uses this.
        private MaybeInternal<Event> queued;

        private AlarmTimer(
            TimerSystemInternal<T, TTimer> system,
            T time,
            AlarmReference alarmReference)
        {
            this.system = system;
            this.Time = time;
            this.alarmReference = alarmReference;
        }

        // The deadline of this timer.
        internal T Time { get; }

        // The implementation can run the callback before it gives the handle. The callback does
        // not use the handle, thus that is safe.
        internal static AlarmTimer Create(
            TimerSystemInternal<T, TTimer> system,
            T time,
            AlarmReference alarmReference)
        {
            AlarmTimer timer = new(system: system, time: time, alarmReference: alarmReference);
            timer.handle = MaybeInternal.Some(system.implementation.SetTimer(time: time, callback: timer.Arrive));

            return timer;
        }

        // Revokes the timer of a dropped alarm, on the cleanup thread. An exception goes to the handler of the
        // system, because no caller waits for the sweep.
        internal void RevokeAtRelease()
        {
            try
            {
                this.Revoke();
            }
            catch (Exception e)
            {
                this.system.handleException(e);
            }
        }

        // The flag and the removal of the queued event are in one lock, thus no arrival comes
        // between them. The cancel is out of the lock, because it calls the code of the
        // implementation. The flag comes before the cancel. Thus, a cancel that throws, or that
        // does not stop the timer, also stops its alarm.
        internal void Revoke()
        {
            lock (this.system.eventQueue)
            {
                this.isCanceled = true;

                if (this.queued.TryGetValue(out Event ev))
                {
                    this.system.eventQueue.Remove(ev);
                }
            }

            if (this.handle.TryGetValue(out TTimer timer))
            {
                this.system.implementation.Cancel(timer);
            }
        }

        // Sets the timer again at its own time, for an event that the clock went back from. The event
        // left the queue, thus the timer has no queued event. A revoke sets the flag in a transaction, and
        // the start hook that calls this holds the transaction lock. Thus, no revoke comes between the test
        // of the flag and the new handle.
        internal void SetAgain()
        {
            lock (this.system.eventQueue)
            {
                this.queued = MaybeInternal<Event>.None;

                if (this.isCanceled)
                {
                    return;
                }
            }

            this.handle =
                MaybeInternal.Some(this.system.implementation.SetTimer(time: this.Time, callback: this.Arrive));
        }

        private void Arrive()
        {
            lock (this.system.eventQueue)
            {
                // A second call of the callback sends nothing. The callback opens a transaction, and the start hook of
                // that transaction calls RunTimersTo again. An implementation that goes through a copy of its due
                // timers then fires the later ones two times.
                //
                // No code can listen to a sink that the garbage collector took. Thus, its alarm goes
                // nowhere, and the timer sends nothing.
                if (this.isCanceled
                    || this.queued.HasValue()
                    || this.alarmReference.AlarmStreamSink is not { } alarmStreamSink)
                {
                    return;
                }

                // The number breaks a tie between two events of one time. A wrap puts a new event before
                // each older event, thus the increment checks for an overflow.
                Event ev = new(
                    timer: this,
                    seq: checked(this.system.nextEventSeq++),
                    alarmStreamSink: alarmStreamSink);

                this.queued = MaybeInternal.Some(ev);
                this.system.eventQueue.Add(ev);
            }

            // A transaction that opens and closes runs the hook, which sends the events in the queue.
            TransactionInternal.RunVoidImpl(static () =>
            {
            });
        }
    }

    // What the timers of one At hold of its alarm: a weak reference to the sink, and a strong
    // reference to the set of the waits on it.
    //
    // The sink holds the listener that it attaches, and that listener holds the graph of the
    // deadline cell. Before, a timer held the sink, and each change of the deadline set the next
    // timer before the last one fired. Thus, an At that no code used stayed in memory, and set a
    // timer at each change, while its deadline stayed after the time of the clock.
    //
    // ListenOnceAsync gives its caller nothing to hold. Thus, a timer that is set must hold each
    // wait, and a wait holds the sink. With only the weak reference, a collection took the wait, and
    // its task did not complete. The set is empty when no code waits, and then holds no graph.
    private sealed class AlarmReference(
        in StreamSink<T> alarmStreamSink,
        in KeepListenersAliveImplementation waits)
    {
        // ReSharper disable once UnusedMember.Local - The reference itself keeps the waits alive.
        private readonly KeepListenersAliveImplementation waits = waits;
        private readonly WeakReference<StreamSink<T>> weakAlarmStreamSink = new(alarmStreamSink);

        // Null after the garbage collector took the sink.
        internal StreamSink<T>? AlarmStreamSink =>
            this.weakAlarmStreamSink.TryGetTarget(out StreamSink<T>? alarmStreamSink) ? alarmStreamSink : null;
    }

    // The node of the alarm sink of one At. The registry holds the node, and its sweep calls Release after a
    // collection took the sink. Release revokes the committed timer then. Before, nothing revoked it, and the
    // scheduler held the timer, the AlarmReference, and the callback until the deadline. With far deadlines
    // and alarms that come and go, that memory grew as the rate times the time to the deadline.
    //
    // Release runs on the cleanup thread, with no transaction open. The commit writes Committed in a
    // transaction, while the sink is alive. Release runs only after a collection took the sink and the
    // deadline timer, which come after each commit. A collection stops each managed thread, thus Release
    // sees the last write.
    private sealed class AlarmNode : StreamNode<T>
    {
        // The timer of the deadline that the cell holds, or null for no deadline.
        internal AlarmTimer? Committed;

        public override void Release()
        {
            base.Release();

            this.Committed?.RevokeAtRelease();
        }
    }

    // The event holds its timer and not a copy of the time, thus the timer can set itself again. See
    // SetTimersAgain. The field takes the place of the time, thus an event is not larger than before for
    // a time of eight bytes or more.
    private sealed class Event(in AlarmTimer timer, in long seq, in StreamSink<T> alarmStreamSink)
    {
        internal readonly StreamSink<T> Alarm = alarmStreamSink;

        internal readonly long Seq = seq;

        internal readonly AlarmTimer Timer = timer;

        internal T Time => this.Timer.Time;
    }

    // In the sequence of time, and in the sequence of arrival for one time.
    private sealed class EventComparer(in IComparer<T> comparer) : IComparer<Event>
    {
        private readonly IComparer<T> comparer = comparer;

        public int Compare(Event? x, Event? y)
        {
            if (ReferenceEquals(objA: x, objB: y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int timeComparison = this.comparer.Compare(x: x.Time, y: y.Time);
            return timeComparison != 0 ? timeComparison : x.Seq.CompareTo(value: y.Seq);
        }
    }
}
