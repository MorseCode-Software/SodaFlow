// A switch pins the stream that it selects, from the drain until the link in the last phase. A pin
// that stays after its transaction keeps a stream linked to its inputs with no listener. The stream
// then works for nothing, and its inputs keep it alive. Each test project that sees the internals of
// SodaFlow.Core links this file, and it fails each test that leaves a pin.
//
// The count is for the process. Tests run one at a time, as TestParallelism.cs gives. Thus, the test
// that ran last is the one that left the pin. The check reads the count in a new transaction, which
// holds the lock. No transaction of a different thread runs then, and the new transaction has no pin.

using System;
using JetBrains.Annotations;
using TUnit.Core;

namespace SodaFlow.Tests.Support;

[UsedImplicitly]
internal static class PinsReleased
{
    [AfterEvery(HookType.Test)]
    [UsedImplicitly]
    public static void Check(TestContext context)
    {
        // The reset makes sure that one pin fails one test, and not each test after it.
        int pins = Transaction.Run(static () =>
        {
            int count = DemandPins.Count;
            DemandPins.Count = 0;

            return count;
        });

        if (pins != 0)
        {
            throw new InvalidOperationException(
                $"{context.Metadata.DisplayName} left {pins} pin(s) on a demand stream after its transactions ended.");
        }
    }
}
