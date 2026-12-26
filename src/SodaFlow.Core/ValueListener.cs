using System;

namespace SodaFlow;

// A listener on the value of a behavior. It gives the current value in the transaction of the
// listen, and then each update, to Consume. It calls Consume one time in a transaction, with the
// last value of that transaction. Behavior.Value is this with an output stream as the consumer.
// A switch uses it with no stream: each behavior that the switch selects gets one, and its
// consumer sends into the output of the switch. Before, each selection built a Value and a
// listener on it. The Value was a stream, a listener, a handler, and two closures, and the
// selection used none of them.
//
// The ranks are the ranks of Value. The updates arrive at a bare node that links into the node
// of the consumer. The first arrival in a transaction queues the send on the node of the
// consumer, which ranks above the node of the arrivals. Thus, the send runs after the last
// arrival of the transaction, and a second arrival in the same transaction replaces the value
// before the send. The initial value arrives from an action at rank zero. A new node ranks below
// all other nodes. Thus, the initial value also arrives when a caller listens during a drain. A
// listen in a loop reads the behavior after the loop has its definition, for the same cause. A
// transaction that fails before the send runs discards the send and clears the value. An
// arrival queues the send only when no value waits.
//
// Consume also gets whether the value is only the initial value: no update arrived in the
// transaction before the send. Value sends the initial value, as Values says. The first
// selection of a switch does not: the switch already holds that value as its initial value, and
// a send would be a firing of Updates in the transaction that builds the switch.
internal abstract class ValueListener<T> : StreamAction<T>
{
    // The action of the link that gives the consumer its rank. The node of the arrivals never
    // sends, thus nothing calls it.
    private static readonly Action<TransactionInternal, T> NoAction = static (_, _) => { };

    private readonly Node<T> arrivals = new();
    private readonly Node target;
    private T? accum;
    private bool accumValid;

    // True while each arrival of the transaction was the initial value.
    private bool onlyTheInitialValue;

    // A switch that links again selects with no initial value, because its behavior has that value.
    protected ValueListener(TransactionInternal transaction, Behavior<T> sourceBehavior, Node target, bool giveInitial)
    {
        this.Source = sourceBehavior;
        this.target = target;

        // The link gives the node of the consumer its rank. The send does not use it.
        this.arrivals.Link(transaction: transaction, action: NoAction, target: target);

        if (giveInitial)
        {
            transaction.Prioritized(new InitialEntry(this));
        }

        sourceBehavior.Updates()
            .Listen(target: this.arrivals, transaction: transaction, action: this, suppressEarlierFirings: false);
    }

    protected Behavior<T> Source { get; }

    // True while a value arrived and its send did not run. This class uses a field and not an
    // auto-property. With an auto-property, the JIT made slower code for each value of a switch.
    // ReSharper disable once ConvertToAutoPropertyWithPrivateSetter - The field is faster here.
    protected bool ValuePending => this.accumValid;

    protected abstract void Consume(TransactionInternal transaction, T value, bool onlyTheInitialValue);

    // A transaction that failed discarded the initial value, or a send, before Consume got it. A
    // value or a send that ran and threw is not discarded. Only a switch does something here. See
    // BehaviorSwitch in BehaviorExtensionMethodsInternal.
    protected virtual void ValueDiscarded()
    {
    }

    /// <inheritdoc />
    // The arrival of one update.
    public override void Fire(TransactionInternal transaction, T value) =>
        this.Arrive(transaction: transaction, value: value, initial: false);

    // The arrival of one update, or of the initial value.
    private void Arrive(TransactionInternal transaction, T value, bool initial)
    {
        this.accum = value;

        if (!this.accumValid)
        {
            this.accumValid = true;
            this.onlyTheInitialValue = initial;
            transaction.Prioritized(new SendEntry(this));
        }
        else
        {
            // The initial value arrives one time. Thus, a second arrival is an update, or the initial
            // value after an update.
            this.onlyTheInitialValue = false;
        }
    }

    private void Send(TransactionInternal transaction)
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - accum has a value when a send is queued.
        T value = this.accum!;
        bool initial = this.onlyTheInitialValue;
        this.Clear();
        this.Consume(transaction: transaction, value: value, onlyTheInitialValue: initial);
    }

    private void Clear()
    {
        this.accumValid = false;
        this.onlyTheInitialValue = false;
        this.accum = default;
    }

    private sealed class InitialEntry(in ValueListener<T> listener) : TransactionInternal.Entry
    {
        private readonly ValueListener<T> listener = listener;

        public override void Execute(TransactionInternal transaction) =>
            this.listener.Arrive(
                transaction: transaction,
                value: this.listener.Source.SampleNoTransaction(),
                initial: true);

        public override void Discard(Exception cause) => this.listener.ValueDiscarded();
    }

    private sealed class SendEntry(in ValueListener<T> listener) : TransactionInternal.Entry(listener.target)
    {
        private readonly ValueListener<T> listener = listener;

        public override void Execute(TransactionInternal transaction) => this.listener.Send(transaction);

        public override void Discard(Exception cause)
        {
            this.listener.Clear();
            this.listener.ValueDiscarded();
        }
    }
}
