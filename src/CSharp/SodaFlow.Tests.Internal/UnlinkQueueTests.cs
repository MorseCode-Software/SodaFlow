using System;
using System.Reflection;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests an unlink whose add to the last queue throws, as at an out-of-memory
///     error (B154). The node must not keep a flag that says its unlink is queued.
///     Otherwise, it never unlinks again.
/// </summary>
public sealed class UnlinkQueueTests
{
    private static readonly FieldInfo LastQueueField =
        typeof(TransactionInternal).GetField(
            name: "lastQueue",
            bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("TransactionInternal has no field lastQueue.");

    [Test]
    public async Task ADemandNodeWhoseUnlinkCannotQueueUnlinksAtTheNextFiring()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        Stream<int> mappedStream = streamSink.Map(static v => v + 1);
        DemandStreamNode<int> node = (DemandStreamNode<int>)mappedStream.Node;

        MethodInfo fired = typeof(DemandStreamNode<int>).GetMethod(
                name: "FiredWithNoListener",
                bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("DemandStreamNode has no method FiredWithNoListener.");

        await Assert.That(node.IsUnlinked).IsFalse();

        Exception? thrown = WithALastQueueThatThrows(transaction => fired.Invoke(obj: node, parameters: [transaction]));

        await Assert.That(thrown).IsTypeOf<IndexOutOfRangeException>();

        streamSink.Send(1);

        await Assert.That(node.IsUnlinked).IsTrue();

        GC.KeepAlive(mappedStream);
    }

    // Runs the action in a transaction whose next add to the last queue throws, and gives back the
    // throw. The array of the queue is empty, and its limit sends the add to the path that writes
    // into the array. The transaction gets its own queue back before it closes.
    internal static Exception? WithALastQueueThatThrows(Action<TransactionInternal> action) =>
        TransactionInternal.Apply<Exception?>(code: (transaction, _) =>
        {
            object? saved = LastQueueField.GetValue(transaction);

            object queue = Activator.CreateInstance(type: LastQueueField.FieldType, nonPublic: true)
                ?? throw new InvalidOperationException("The last queue has no constructor.");

            queue.GetType()
                .GetField(name: "limit", bindingAttr: BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(obj: queue, value: 1);

            LastQueueField.SetValue(obj: transaction, value: queue);

            try
            {
                action(transaction);

                return null;
            }
            catch (TargetInvocationException e)
            {
                return e.InnerException;
            }
            finally
            {
                LastQueueField.SetValue(obj: transaction, value: saved);
            }
        });
}
