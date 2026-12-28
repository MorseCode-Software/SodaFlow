namespace SodaFlow;

// The items of one firing of a split or of a defer, in one object. The transaction holds an entry
// for each item, with its position and this object. The drain sends the item of each position in
// the child transaction of that position. Before, each item had a closure and a delegate of its own.
//
// An abstract class and not an interface: the drain calls Send for each item, and a virtual call
// costs less than an interface call. With an interface, a split of one item was slower than the
// delegate before it.
internal abstract class SplitItems
{
    // Sends the item at the given position, in the given child transaction.
    internal abstract void Send(TransactionInternal transaction, int index);
}
