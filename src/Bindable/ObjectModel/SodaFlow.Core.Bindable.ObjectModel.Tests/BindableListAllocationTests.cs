using System;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using L = SodaFlow.Bindable.ObjectModel.Tests.TestReactiveList<string>;

namespace SodaFlow.Bindable.ObjectModel.Tests;

#if NET
// The reference assemblies of net472 do not have the read of the bytes that a thread allocated. Thus,
// these tests are for the newer target only. The list is the same code on each target.
/// <summary>
///     Holds the bytes of one job of a bindable list on the binding thread: the
///     arguments of the event of each operation, and nothing else.
/// </summary>
public sealed class BindableListAllocationTests
{
    private const int Rows = 20;
    private const int WarmUpJobs = 50;
    private const int MeasuredJobs = 100;

    // The arguments of a reset and of the two properties are cached. Thus, a job allocates one
    // NotifyCollectionChangedEventArgs for each operation that it raises, and a job that raises a reset
    // allocates nothing.
    [Test]
    [Arguments(1)]
    [Arguments(10)]
    [Arguments(64)]
    [Arguments(65)]
    public async Task AJobAllocatesTheArgumentsOfEachOperationAndNothingElse(int operations)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        string[] items = [.. Enumerable.Range(start: 0, count: Rows).Select(static row => "row " + row)];
        L rowsList = new(items);
        using IBindableList<string> rows = rowsList.List.ToBindableListImpl(scheduler);
        int events = 0;
        rows.CollectionChanged += (_, _) => events++;
        rows.PropertyChanged += static (_, _) => { };
        int first = 0;

        for (int job = 0; job < WarmUpJobs; job++)
        {
            SendMoves();
            context.RunAll();
        }

        long bytes = 0;

        for (int job = 0; job < MeasuredJobs; job++)
        {
            SendMoves();
            long before = GC.GetAllocatedBytesForCurrentThread();
            context.RunAll();
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        long forTheArguments = BytesOfTheArguments(item: items[0]);
        bool raisesAReset = operations > BindableCoreExtensionMethods.MaxOperationsOfAJob;

        await Assert.That(forTheArguments).IsGreaterThan(0).Because("the measurement can see an allocation");
        await Assert.That(events).IsEqualTo((WarmUpJobs + MeasuredJobs) * (raisesAReset ? 1 : operations));
        await Assert.That(bytes).IsEqualTo(raisesAReset ? 0 : MeasuredJobs * operations * forTheArguments);

        return;

        // Each move takes the first row to the end, thus the job changes no capacity.
        void SendMoves()
        {
            ListOperation<string>[] moves = new ListOperation<string>[operations];

            for (int index = 0; index < operations; index++)
            {
                moves[index] = L.Move(oldIndex: 0, index: Rows - 1, item: items[first]);
                first = (first + 1) % Rows;
            }

            rowsList.Send(moves);
        }
    }

    // The bytes of the arguments of one move, as the list makes them.
    private static long BytesOfTheArguments(string item)
    {
        NotifyCollectionChangedEventArgs? last = null;

        for (int index = 0; index < WarmUpJobs; index++)
        {
            last = new NotifyCollectionChangedEventArgs(
                action: NotifyCollectionChangedAction.Move,
                changedItem: item,
                index: Rows - 1,
                oldIndex: 0);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        last = new NotifyCollectionChangedEventArgs(
            action: NotifyCollectionChangedAction.Move,
            changedItem: item,
            index: Rows - 1,
            oldIndex: 0);

        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(last);

        return bytes;
    }
}
#endif
