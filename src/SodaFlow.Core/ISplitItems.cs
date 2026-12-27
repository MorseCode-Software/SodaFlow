namespace SodaFlow;

// The items of one firing of a split or of a defer, in one object. The transaction holds an entry
// for each item, with its position and this object. The drain sends the item of each position in
// the child transaction of that position. Before, each item had a closure and a delegate of its own.
internal interface ISplitItems
{
    // Sends the item at the given position, in the given child transaction.
    void Send(TransactionInternal transaction, int index);
}
