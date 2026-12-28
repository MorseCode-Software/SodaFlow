using System;

namespace SodaFlow.Bindable.ObjectModel;

internal static partial class BindableCoreExtensionMethods
{
    /// <summary>
    ///     The value of a cell when the transaction that builds a bindable closes.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A bindable cannot sample its cell in its constructor. The caller can
    ///         build the bindable in a loop, and there the cell has no value until the
    ///         loop closes. This type reads the value in the sample phase of the
    ///         building transaction. That phase occurs after the loop closes. The last
    ///         phase only publishes that value, because the last phase reads no value.
    ///     </para>
    ///     <para>
    ///         A <see cref="Read" /> before the last phase samples the cell. That occurs
    ///         only when code reads the bindable before the building transaction
    ///         closes. On a different thread, that sample waits for the transaction
    ///         lock. Then the read gives the published value. On the
    ///         building thread, it gets the value of the cell at that time. In the
    ///         loop block, it throws, as a sample of the looped cell throws there.
    ///         This type keeps no exception, thus a read after the loop closes gets
    ///         the value. <see cref="Lazy{T}" /> keeps the exception, and that is why
    ///         this type is not one.
    ///     </para>
    /// </remarks>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class InitialSample<T>(in Cell<T> cell) : ISampleAction, ILastAction
    {
        private readonly Cell<T> cell = cell;

        /// <summary>
        ///     This becomes true after <see cref="value" /> has its value. It is volatile,
        ///     thus a reader on a different thread that finds true also finds that value.
        /// </summary>
        private volatile bool sampled;

        // ReSharper disable once NullableWarningSuppressionIsUsed - Never read while sampled is false, and the sample phase writes it before the last phase sets sampled.
        private T value = default!;

        /// <summary>
        ///     True after the last phase of the building transaction published the
        ///     value. A bindable list reads it. Without the published value, the list
        ///     takes its first content and the changes after it in one transaction.
        /// </summary>
        internal bool IsPublished => this.sampled;

        /// <summary>
        ///     Makes a sample of <paramref name="cell" /> that gets its value when
        ///     <paramref name="transaction" /> closes.
        /// </summary>
        /// <remarks>
        ///     The sample action reads the value that the cell takes in this transaction,
        ///     and not the previous value. Thus, an update in the building transaction
        ///     needs no correction, and causes no notification. A lazy sample gives the
        ///     committed value, thus this type does not use one.
        /// </remarks>
        internal static InitialSample<T> Take(TransactionInternal transaction, Cell<T> cell)
        {
            InitialSample<T> sample = new(cell);
            transaction.Sample(sample);

            // A transaction that fails does not commit its last actions. Thus, the first value
            // never comes from a transaction that failed, and Read samples the cell instead.
            transaction.Last(sample);

            return sample;
        }

        /// <summary>
        ///     Gives the value that the last phase published, or samples the cell before
        ///     that phase.
        /// </summary>
        /// <remarks>
        ///     A sample from <see cref="Read" /> does not set <see cref="sampled" />. On the
        ///     building thread, it gets a value from before the close, and
        ///     <see cref="sampled" /> means the value at the close. Each bindable also
        ///     uses a successful read one time only.
        /// </remarks>
        internal T Read()
        {
            if (this.sampled)
            {
                return this.value;
            }

            T current = this.cell.SampleImpl();

            // A read on a different thread waits in SampleImpl for the close, and the last
            // phase runs before the close. Thus, the published value can be there now. Use
            // it and not the sample. A different transaction can run after the close and before
            // this read gets the lock. Then the sample is newer than the deliveries in the
            // queue, and those deliveries move the value back to an earlier value.
            return this.sampled ? this.value : current;
        }

        // Reads the value that the cell takes in the transaction. The drain runs this, thus the
        // last phase reads no value.
        void ISampleAction.Sample(TransactionInternal transaction) =>
            this.value = this.cell.PendingOrCurrent();

        // Does nothing. The flag stays false, thus Read samples the cell.
        void ISampleAction.Discard(bool samplePhaseThrew)
        {
        }

        // Publishes the value that the sample phase read.
        void ILastAction.Commit(TransactionInternal transaction) => this.sampled = true;

        // Does nothing. The flag stays false, thus no reader gets the value of the failed transaction.
        void ILastAction.Discard(TransactionInternal transaction)
        {
        }
    }
}
