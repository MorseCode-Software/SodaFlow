namespace SodaFlow;

// Work that a failed transaction leaves. The failure gives the item to
// TransactionInternal.AfterFailureImpl, and the item runs in one new transaction before the lock is
// free. A switch that the failed transaction made selects here.
internal interface IAfterFailure
{
    // Runs in the transaction that the failure opens. A throw does not stop the other items, and
    // that transaction commits their work. The caller gets the throw after the exception that failed
    // the first transaction.
    void AfterFailure(TransactionInternal transaction);
}
