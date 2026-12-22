using System;

namespace SodaFlow;

internal static partial class BehaviorExtensionMethodsInternal
{
    // SwitchB and SwitchC. The switch listens to the value of the outer behavior, and each value it
    // gets selects a behavior. A selection listens to the value of that behavior, and the switch
    // follows it until the next selection. The switch is a ValueListener on the outer behavior, and a
    // selection is a ValueListener on the selected behavior. Before, the switch built a Value and a
    // listener on it for the outer behavior. Each selection built the same for the behavior it
    // selected. The Value, the listener on it, and the closures of the handler and of the last action
    // were most of the cost of a switch.
    //
    // SwitchC selects the behavior of each cell through the select function. Before, it mapped the
    // outer cell to a cell of behaviors and switched on that, which built a cell that only the switch
    // read.
    //
    // The switch is the derivation of the behavior that it gives. Before, it sent into an output
    // stream, and a lazy hold kept the value. A hold cannot unlink, because its value then becomes
    // stale. With no listener on the updates, the switch unlinks from the outer behavior and from the
    // selection after one value. A read then selects from the outer behavior as it is now.
    private sealed class BehaviorSwitch<T, T2>
        : ValueListener<T2>, IDerivation<T>, IDemandOwner, IDemandOwnerWithSelection, IAfterFailure, ILastAction
    {
        private readonly MutableListener currentListener = new();
        private readonly SwitchKeepListenersAlive keepListenersAlive;
        private readonly Func<T2, Behavior<T>> select;
        private DerivedCore<T> core;

        // True from a link again in the drain until the switch selects. See IDemandOwner.Relinking.
        private bool selectsAfterTheRelink;

        // The transaction in which the switch last consumed an outer value, and the transaction in
        // which it last stopped its selection to break a cycle. See TryBreak.
        private long consumedIn;
        private long suspendedIn;

        private BehaviorSwitch(
            TransactionInternal transaction,
            Behavior<T2> outerBehavior,
            Func<T2, Behavior<T>> select,
            SwitchKeepListenersAlive keepListenersAlive,
            DemandStreamNode<T> node)
            : base(transaction: transaction, sourceBehavior: outerBehavior, target: node, giveInitial: true)
        {
            this.keepListenersAlive = keepListenersAlive;
            this.select = select;
            this.core = new DerivedCore<T>(keepListenersAlive: keepListenersAlive, node: node);
        }

        /// <inheritdoc />
        public IKeepListenersAlive KeepListenersAlive => this.core.KeepListenersAlive;

        /// <inheritdoc />
        public bool IsUnlinked => this.core.IsUnlinked;

        /// <inheritdoc />
        public long SourceVersion =>
            this.core.TryGetSourceVersion(out long version)
                ? version
                : this.core.KeepSourceVersion(
                    Math.Max(val1: this.Source.Version, val2: this.select(this.Source.SampleNoTransaction()).Version));

        /// <inheritdoc />
        // The selection is an input also, read from the outer behavior after the outer behavior. In a
        // chain of switches, each selection is the switch before it.
        public int InputCount => 2;

        /// <inheritdoc />
        public bool SourceVersionIsKept => this.core.TryGetSourceVersion(out _);

        /// <inheritdoc />
        public bool HasKeptValue => this.core.TryGetSourceVersion(out long version) && this.core.HasCached(version);

        /// <inheritdoc />
        public IDerivedInput InputAt(int index) =>
            index == 0 ? this.Source : this.select(this.Source.SampleNoTransaction());

        // SwitchB holds the switch in a behavior, and SwitchC holds it in a cell.
        internal static BehaviorSwitch<T, T2> Create(
            TransactionInternal transaction,
            Behavior<T2> outerBehavior,
            Func<T2, Behavior<T>> select)
        {
            DemandStreamNode<T> node = new();

            BehaviorSwitch<T, T2> @switch = new(
                transaction: transaction,
                outerBehavior: outerBehavior,
                select: select,
                keepListenersAlive: new SwitchKeepListenersAlive(outerBehavior.KeepListenersAlive),
                node: node);

            // The outer link is first, thus the node finds the switch as its owner. The registry stops
            // the two links when no behavior and no stream holds the switch.
            node.Attach(stream: @switch, listener: @switch.GetListenerWithWeakReference());
            node.Attach(stream: @switch, listener: @switch.currentListener.GetListenerWithWeakReference());

            return @switch;
        }

        /// <inheritdoc />
        public void Bind(Behavior<T> behavior) => this.core.Bind(behavior);

        // The committed value of the selection from the committed outer value. An update in this
        // transaction comes after this, through the listeners of the switch.
        /// <inheritdoc />
        public T Initial() => this.select(this.Source.SampleNoTransaction()).SampleNoTransaction();

        /// <inheritdoc />
        // The stream holds the switch, and the switch holds the selection.
        public Stream<T> CreateUpdates(TransactionInternal transaction) =>
            this.core.CreateUpdates(transaction: transaction, retainedListener: this);

        /// <inheritdoc />
        public T Pull()
        {
            long version = this.SourceVersion;

            if (this.core.Cached(version).TryGetValue(out T cached))
            {
                return cached;
            }

            T value = this.select(this.Source.SampleNoTransaction()).SampleNoTransaction();
            this.core.SetCached(version: version, value: value);

            return value;
        }

        // The behavior takes its value from the outer behavior, and the switch selects again. The
        // selection gives no initial value, because the behavior has that value now. The switch uses the
        // selection immediately, and not at the commit. No previous selection has a link to keep, and a
        // transaction that fails keeps the listener that linked the switch again. An outer update in
        // this transaction comes again through the outer link, and selects after this.
        //
        // The outer behavior gives its committed value here. A different switch can link this switch
        // again while the two change places, and that committed value then selects a cycle. Thus, the
        // switch selects in an entry on its own node. Each outer update arrives below that node. If an
        // update arrived, the switch selects from it, and the entry selects nothing. The last phase has
        // no drain, thus there the switch selects immediately.
        void IDemandOwner.Relinking(TransactionInternal transaction)
        {
            this.core.Relinking();

            if (transaction.InLastPhase)
            {
                this.SelectFromTheOuter(transaction);

                return;
            }

            // The unlink stopped the previous selection. The release forgets it, thus a failure before
            // the entry runs finds a switch with no selection, and selects after the failure.
            this.currentListener.Release();
            this.selectsAfterTheRelink = true;
            transaction.Prioritized(new SelectionAfterTheRelink(this));
        }

        private void SelectFromTheOuter(TransactionInternal transaction)
        {
            Selection selection = new(
                transaction: transaction,
                @switch: this,
                sourceBehavior: this.select(this.Source.SampleNoTransaction()),
                giveInitial: false,
                initial: false);

            this.Use(selection);
        }

        private void SelectAfterTheRelink(TransactionInternal transaction)
        {
            if (!this.selectsAfterTheRelink)
            {
                return;
            }

            this.selectsAfterTheRelink = false;

            if (!this.ValuePending && !this.core.IsUnlinked)
            {
                this.SelectFromTheOuter(transaction);
            }
        }

        // The transaction failed before the switch selected after its link again. The failure keeps
        // that link. See IAfterFailure.AfterFailure.
        private void DiscardTheRelink()
        {
            if (this.selectsAfterTheRelink)
            {
                this.selectsAfterTheRelink = false;
                this.SelectAfterTheFailure();
            }
        }

        void IDemandOwner.Unlinked(TransactionInternal transaction) => this.core.Unlinked(transaction);

        // The transaction that made the switch failed before the first selection committed. The switch
        // stays in the graph, but the failure discards the initial value, its send, or the selection
        // that Consume made. Selection.Discard gives the last case. In each case, the switch selects in
        // the transaction that the failure opens, before the lock is free. A step that runs and throws
        // fails the transaction itself, and the switch does not select again. A switch that has a
        // selection gives nothing. Thus, a failed update of the outer behavior opens no transaction.
        protected override void ValueDiscarded() => this.SelectAfterTheFailure();

        // The selection gives no initial value, as a selection after a new link does not, because the
        // behavior has that value. More than one discard can give the switch, thus the second time
        // finds the selection of the first. A switch with no link selects when it links again. See
        // IDemandOwner.Relinking. Where the outer behavior reads a loop that the failed body did not
        // define, the outer behavior has no value. The switch then stays with no selection. See
        // SwitchFailure.SampleOuter.
        void IAfterFailure.AfterFailure(TransactionInternal transaction)
        {
            if (this.currentListener.HasListener || this.core.IsUnlinked)
            {
                return;
            }

            if (SwitchFailure.SampleOuter(this.Source).TryGetValue(out T2 outer))
            {
                this.Use(
                    new Selection(
                        transaction: transaction,
                        @switch: this,
                        sourceBehavior: this.select(outer),
                        giveInitial: false,
                        initial: false));
            }
        }

        private void SelectAfterTheFailure()
        {
            if (!this.currentListener.HasListener)
            {
                TransactionInternal.AfterFailureImpl(this);
            }
        }

        // The selection that Relinking makes. Its node links before the node of the switch, as the node
        // of an input does. Then the listen of the selection finds it linked, and does not link a chain of
        // switches with one call for each switch.
        IDemandNode? IDemandOwnerWithSelection.UnlinkedSelection =>
            this.select(this.Source.SampleNoTransaction()).Updates().Node is IDemandNode { IsUnlinked: true } node
                ? node
                : null;

        // An update of the outer behavior stops the selection before any switch links its new
        // selection. Each outer update arrives below the node of each switch. Thus, two switches that
        // change places in one transaction both stop their previous selection before either one
        // links. Otherwise, the new link of one switch and the previous link of the other make a
        // cycle, and the graph after the transaction has none. The new selection gives its value to
        // the switch in this transaction. A transaction that fails selects again from the outer
        // behavior, which keeps its previous value. See ILastAction.Discard.
        public override void Fire(TransactionInternal transaction, T2 value)
        {
            if (this.currentListener.HasListener)
            {
                this.currentListener.Release();
                transaction.Last(this);
            }

            base.Fire(transaction: transaction, value: value);
        }

        // The selection commits in its own last action.
        void ILastAction.Commit(TransactionInternal transaction)
        {
        }

        // A function of the outer cell or a link that throws can fail the transaction before the new
        // selection queues its own discard. Thus, the switch selects again here.
        void ILastAction.Discard(TransactionInternal transaction) => this.SelectAfterTheFailure();

        // The first selection, from the initial value of the outer behavior, is the initial
        // selection. Its initial value is the initial value of the switch, which Initial already
        // gives. Thus, it does not give that value to the core, and Updates of the switch does not
        // fire in the transaction that builds it, as Updates of each other cell does not. Before, it
        // gave the value. An update in that transaction, of the outer behavior or of the selected one,
        // still arrives, as does each later selection. A selection after a new link gives no initial
        // value at all.
        protected override void Consume(TransactionInternal transaction, T2 value, bool onlyTheInitialValue)
        {
            this.selectsAfterTheRelink = false;
            this.consumedIn = transaction.Id;

            transaction.Last(
                new Selection(
                    transaction: transaction,
                    @switch: this,
                    sourceBehavior: this.select(value),
                    giveInitial: true,
                    initial: onlyTheInitialValue));
        }

        // A new link in the drain made a cycle through this selection. A selection that a newer
        // selection of this transaction replaces stops now, and not at the commit. Its last arrival
        // came before the switch consumed, because its arrivals rank below the node of the switch.
        // Thus, the stop loses no value. A failure gives the switch its previous selection again.
        // See Selection.Discard.
        //
        // The selection of a switch that consumed nothing in this transaction also stops. Its outer
        // value can still change. Each node on the path of the cycle ranks above the node of the new
        // link, which runs now. Thus, no value of this selection ran yet. The switch selects in an
        // entry on its own node, after each arrival of its outer behavior. A switch stops its
        // selection one time in a transaction. Thus, a real cycle meets this switch again, and
        // throws. The set that keeps listeners alive does not change until the switch selects.
        private bool TryBreak(TransactionInternal transaction, Selection selection)
        {
            if (!this.currentListener.Holds(selection))
            {
                return false;
            }

            if (this.consumedIn == transaction.Id)
            {
                this.currentListener.Release();

                return true;
            }

            if (this.suspendedIn == transaction.Id)
            {
                return false;
            }

            this.suspendedIn = transaction.Id;
            this.currentListener.Release();
            this.selectsAfterTheRelink = true;
            transaction.Prioritized(new SelectionAfterTheRelink(this));

            return true;
        }

        // The selection after a link again. See IDemandOwner.Relinking.
        private sealed class SelectionAfterTheRelink(in BehaviorSwitch<T, T2> @switch)
            : TransactionInternal.Entry(@switch.core.Node)
        {
            private readonly BehaviorSwitch<T, T2> @switch = @switch;

            public override void Execute(TransactionInternal transaction) =>
                this.@switch.SelectAfterTheRelink(transaction);

            public override void Discard(Exception cause) => this.@switch.DiscardTheRelink();
        }

        // The set stops the previous listener, which the mutable listener holds. The keep-alive set
        // moves its listeners to the root of the new behavior at the same time.
        private void Use(Selection selection)
        {
            this.currentListener.SetListener(selection);
            this.keepListenersAlive.SetInner(selection.Selected.KeepListenersAlive);
        }

        // The new behavior gets its listener now, thus its value arrives in this transaction. The
        // previous listener stays until the commit. A transaction that fails discards the update of the
        // outer behavior. Thus, it must discard the switch too: the discard removes the new listener and
        // keeps the previous one.
        //
        // The previous listener cannot send a stale value after this point. Its arrivals link into the
        // node of the switch, thus they have a lower rank. The drain ran them before this selection,
        // which the switch makes on its node. A dependency of an inner behavior on the switch is a
        // cycle, which Link refuses. FailedTransactionTests holds the two cases.
        private sealed class Selection(
            in TransactionInternal transaction,
            in BehaviorSwitch<T, T2> @switch,
            in Behavior<T> sourceBehavior,
            in bool giveInitial,
            in bool initial)
            : ValueListener<T>(
                    transaction: transaction,
                    sourceBehavior: sourceBehavior,
                    target: @switch.core.Node,
                    giveInitial: giveInitial),
                ILastAction,
                ICycleBreak
        {
            private readonly bool initial = initial;
            private readonly BehaviorSwitch<T, T2> @switch = @switch;

            internal Behavior<T> Selected => this.Source;

            bool ICycleBreak.TryBreak(TransactionInternal transaction) =>
                this.@switch.TryBreak(transaction: transaction, selection: this);

            // An unlink in the last phase sometimes comes before this commit. The selection then has a
            // link that nothing else removes, thus it removes that link. The next link of the switch
            // selects again.
            void ILastAction.Commit(TransactionInternal transaction)
            {
                if (this.@switch.core.IsUnlinked)
                {
                    this.Dispose();
                    return;
                }

                this.@switch.Use(this);
            }

            // A selection that the failure discards before its commit. Where the switch has no other
            // selection, this was the first selection, and the switch selects after the failure.
            void ILastAction.Discard(TransactionInternal transaction)
            {
                this.Dispose();
                this.@switch.SelectAfterTheFailure();
            }

            protected override void Consume(TransactionInternal transaction, T value, bool onlyTheInitialValue)
            {
                if (this.initial && onlyTheInitialValue)
                {
                    return;
                }

                this.@switch.core.Arrive(transaction: transaction, value: value);
            }
        }
    }
}
