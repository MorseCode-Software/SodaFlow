using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Tests.Support;
using SodaFlow.Time;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests;

// Each public member of the C# package SodaFlow throws ArgumentNullException at the call for a null
// reference argument. See NullArguments for the check.
public sealed class NullArgumentTests
{
    [Test]
    public async Task EachPublicMemberThrowsArgumentNullExceptionForANullArgument()
    {
        (int count, List<string> failures) =
            NullArguments.Check(package: typeof(StreamExtensionMethods).Assembly, valueFactory: Value);

        await Assert.That(count).IsGreaterThan(0);
        await Assert.That(string.Join(separator: "\n", values: failures)).IsEmpty();
    }

    [Test]
    public async Task MapWithANullFunctionThrowsAtTheCall()
    {
        CellSink<int> cellSink = Cell.CreateSink(1);

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        ArgumentNullException? e = await Assert.That(() => cellSink.Map<int, int>(null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("f");
    }

    // A null action stayed in the hooks, because the disposal of its registration did not remove
    // it. Each transaction after that threw NullReferenceException.
    [Test]
    public async Task OnStartWithANullActionThrowsAndTransactionsStillRun()
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        ArgumentNullException? e = await Assert.That(static () => Transaction.OnStart(null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("action");
        await Assert.That(Transaction.Run(static () => 1)).IsEqualTo(1);
    }

    // Before, the composite listener kept the null, and its disposal skipped it.
    [Test]
    public async Task AppendWithANullListenerThrowsAtTheCall()
    {
        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => Listener.Append(listener1: Listener.Empty, listener2: null!))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("listener2");
    }

    // A null literal takes the list, and a null sequence takes the sequence. Each throws at the call.
    [Test]
    public async Task CreateCompositeWithANullListOrSequenceThrowsAtTheCall()
    {
        ArgumentNullException? fromTheLiteral =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => Listener.CreateComposite(null!)).ThrowsExactly<ArgumentNullException>();

        ArgumentNullException? fromTheSequence =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => Listener.CreateComposite((IEnumerable<IListener>)null!))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(fromTheLiteral?.ParamName).IsEqualTo("listeners");
        await Assert.That(fromTheSequence?.ParamName).IsEqualTo("listeners");
    }

    // The constructor gives the clock to the base constructor. Thus, the check is in the
    // initializer, before the base starts the implementation.
    [Test]
    public async Task SystemClockTimerSystemWithANullClockThrowsAtTheCall()
    {
        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(static () => new SystemClockTimerSystem(now: null!, handleException: static _ => { }))
                .ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("now");
    }

    // The values of the types of the timer system, which the check cannot make itself.
    private static object? Value(Type type)
    {
        if (!type.IsGenericType)
        {
            return null;
        }

        Type definition = type.GetGenericTypeDefinition();
        Type argument = type.GetGenericArguments()[0];

        if (definition == typeof(ITimerSystemImplementation<>) || definition == typeof(TimerSystemImplementationBase<>))
        {
            return Activator.CreateInstance(typeof(TestTimerImplementation<>).MakeGenericType(argument));
        }

        if (definition == typeof(ITimerSystem<>) || definition == typeof(TimerSystem<>))
        {
            object? implementation = Activator.CreateInstance(typeof(TestTimerImplementation<>).MakeGenericType(argument));

            return Activator.CreateInstance(
                type: typeof(TimerSystem<>).MakeGenericType(argument),
                implementation,
                new Action<Exception>(IgnoreException));
        }

        return null;
    }

    private static void IgnoreException(Exception exception)
    {
        // The check does not start a timer, thus no exception occurs.
    }

    // A clock that does not move.
    private sealed class TestTimerImplementation<T> : TimerSystemImplementationBase<T>
        where T : IComparable<T>
    {
        // ReSharper disable once NullableWarningSuppressionIsUsed - The check does not use the time.
        public override T Now => default!;

        protected override TimeSpan SubtractTimes(T first, T second) => TimeSpan.Zero;
    }
}
