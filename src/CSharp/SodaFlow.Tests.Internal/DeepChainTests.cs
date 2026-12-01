using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Tests long chains of demand nodes on a thread with a small stack. A walk
///     that uses one stack frame for each node stops the process with a stack
///     overflow, and no code can catch that. Thus, a test that fails here stops
///     the test run.
/// </summary>
/// <remarks>
///     Each chain is a left fold, as <c>total = total.Lift(amount, f)</c> makes
///     one. The thread has 256 KB of stack. On that thread, a chain of 500 nodes
///     stopped the process before the change that these tests are for.
/// </remarks>
public sealed class DeepChainTests
{
    private const int Length = 20_000;

    private const int StackSize = 256 * 1024;

    // The first firing of a chain that nothing observes unlinks each node of it, in the last phase.
    [Test]
    public async Task AFiringUnlinksALongChainOfMappedStreams()
    {
        (StreamSink<long> sink, DemandStreamNode<long> last) =
            RunOnASmallStack(static () =>
            {
                StreamSink<long> s = Stream.CreateSink<long>();
                Stream<long> chain = s;

                for (int i = 0; i < Length; i++)
                {
                    chain = chain.Map(static v => v + 1);
                }

                s.Send(1);

                return (s, (DemandStreamNode<long>)chain.Node);
            });

        await Assert.That(last.IsUnlinked).IsTrue();
        await Assert.That(sink.Node.GetListenersCopy().Count).IsEqualTo(0);
    }

    // Runs the code on a new thread with a small stack, and gives its result or its throw.
    private static T RunOnASmallStack<T>(Func<T> code)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;

        Thread thread =
            new(
                () =>
                {
                    try
                    {
                        result = code();
                    }
                    catch (Exception e)
                    {
                        failure = ExceptionDispatchInfo.Capture(e);
                    }
                },
                maxStackSize: StackSize);

        thread.Start();
        thread.Join();
        failure?.Throw();

        return result;
    }
}
