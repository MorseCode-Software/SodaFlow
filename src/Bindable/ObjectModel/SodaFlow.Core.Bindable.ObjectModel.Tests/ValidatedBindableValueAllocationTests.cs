// The reference assemblies of net472 do not have the read of the bytes that a thread allocated. Thus,
// these tests are for the newer targets only, and the file is empty on net472. The value is the same code
// on each target.

#if NET

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Holds the bytes of an edit of a validated value whose errors do not
///     change: the bytes of the two-way value, and nothing for the errors.
/// </summary>
public sealed class ValidatedBindableValueAllocationTests
{
    private const int WarmUpEdits = 50;
    private const int MeasuredEdits = 100;

    // The validated value raises the event of its inner value again, with the cached arguments of that
    // event. The errors cell does not fire, thus its listener does no work. Thus, an edit costs what the
    // two-way value costs. The view writes the value, or the graph sends it.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AnEditWithErrorsThatDoNotChangeCostsWhatTheTwoWayValueCosts(bool fromTheView)
    {
        (long twoWayBytes, int twoWayNotifications) = BytesOfTheEdits(fromTheView: fromTheView, validated: false);
        (long validatedBytes, int validatedNotifications) = BytesOfTheEdits(fromTheView: fromTheView, validated: true);

        Console.WriteLine(
            $"From the view {fromTheView}: {MeasuredEdits} edits, two-way {twoWayBytes} bytes, validated "
            + $"{validatedBytes} bytes.");

        await Assert.That(twoWayBytes).IsGreaterThan(0).Because("the measurement can see an allocation");
        await Assert.That(twoWayNotifications).IsEqualTo(WarmUpEdits + MeasuredEdits);
        await Assert.That(validatedNotifications).IsEqualTo(twoWayNotifications);
        await Assert.That(validatedBytes).IsLessThanOrEqualTo(twoWayBytes);
    }

    // The bytes of the measured edits, each with its job on the binding thread, and the number of events.
    private static (long Bytes, int Notifications) BytesOfTheEdits(bool fromTheView, bool validated)
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["Never changes."]);

        using ITwoWayBindableValue<int> value = validated
            ? cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: scheduler)
            : cellSink.ToTwoWayImpl(scheduler: scheduler);

        int notifications = 0;
        value.PropertyChanged += (_, _) => notifications++;

        if (value is IValidatedBindableValue<int> validatedValue)
        {
            validatedValue.ErrorsChanged += (_, _) => notifications++;
            _ = validatedValue.HasErrors;
        }

        _ = value.Value;
        int next = 0;

        for (int edit = 0; edit < WarmUpEdits; edit++)
        {
            Edit();
        }

        long bytes = 0;

        for (int edit = 0; edit < MeasuredEdits; edit++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Edit();
            bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        return (bytes, notifications);

        void Edit()
        {
            next++;

            if (fromTheView)
            {
                value.Value = next;
            }
            else
            {
                cellSink.Send(next);
            }

            context.RunAll();
        }
    }
}
#endif
