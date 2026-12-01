using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests the one operation that the factory does and the extension methods do
///     not: it moves one supplied scheduler into each object that it creates. A
///     method that does not pass the scheduler makes a bindable that operates.
///     Thus, only a test of this shape finds that error.
/// </summary>
public sealed class BindableFactoryTests
{
    [Test]
    public async Task OneWayUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = new BindableFactory(scheduler).CreateOneWay(c);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(scheduler.Posts).IsEqualTo(1);
    }

    [Test]
    public async Task TwoWayUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        CellSink<int> c = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = new BindableFactory(scheduler).CreateTwoWay(c);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(scheduler.Posts).IsGreaterThanOrEqualTo(1);
    }

    // The two command overloads did not supply the scheduler. A command that SodaFlow builds
    // without the supplied scheduler continues to fire. Only its CanExecuteChanged goes to an incorrect
    // thread.
    [Test]
    public async Task BindableActionUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        CellSink<bool> enabled = Cell.CreateSink(false);

        using IBindableAction<int> a =
            new BindableFactory(scheduler).CreateBindableAction(
                firingsStreamSink: Stream.CreateSink<int>(),
                isEnabledCell: enabled);

        enabled.Send(true);

        await Assert.That(a.CanExecute(null)).IsTrue();

        await Assert.That(scheduler.Posts)
            .IsEqualTo(1)
            .Because("the enablement change went through the injected scheduler");
    }

    [Test]
    public async Task ParameterlessBindableActionUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        CellSink<bool> enabled = Cell.CreateSink(false);

        using IBindableAction a =
            new BindableFactory(scheduler).CreateBindableAction(
                firingsStreamSink: Stream.CreateSink<Unit>(),
                isEnabledCell: enabled);

        enabled.Send(true);

        await Assert.That(a.CanExecute(null)).IsTrue();

        await Assert.That(scheduler.Posts)
            .IsEqualTo(1)
            .Because("the enablement change went through the injected scheduler");
    }

    [Test]
    public async Task ParameterlessBindableActionIgnoresItsParameter()
    {
        StreamSink<Unit> sink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(sink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            // A command with no parameter does not use the CommandParameter that the author of
            // the XAML supplied, and it must accept that parameter.
            a.Execute("anything at all");

            await Assert.That(fired.Count).IsEqualTo(1);
        }
    }

    // Each type of command from the factory gets Execute from the core command. That Execute
    // reads the enablement cell when it sends. The three tests below show that each type sends
    // nothing when the cell is false at the send. Each type sends its parameter when the cell is
    // true.
    [Test]
    public async Task ACommandWithAParameterDoesNotSendWhenItsCellIsFalseAtTheSend()
    {
        CellSink<bool> enabled = Cell.CreateSink(true);
        StreamSink<int> sink = Stream.CreateSink<int>();
        List<int> fired = [];

        using IBindableAction<int> a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(
                firingsStreamSink: sink,
                isEnabledCell: enabled);

        using (a.FiringsStream.Listen(fired.Add))
        {
            ExecuteThenDisable(command: a, parameter: 1, enabled: enabled);
            EnableThenExecute(command: a, parameter: 2, enabled: enabled);

            await Assert.That(fired)
                .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching)
                .Because("only the second call found the cell true");
        }
    }

    [Test]
    public async Task ACommandWithNoParameterDoesNotSendWhenItsCellIsFalseAtTheSend()
    {
        CellSink<bool> enabled = Cell.CreateSink(true);
        StreamSink<Unit> sink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(
                firingsStreamSink: sink,
                isEnabledCell: enabled);

        using (a.FiringsStream.Listen(fired.Add))
        {
            ExecuteThenDisable(command: a, parameter: null, enabled: enabled);
            EnableThenExecute(command: a, parameter: null, enabled: enabled);

            await Assert.That(fired.Count).IsEqualTo(1).Because("only the second call found the cell true");
        }
    }

    [Test]
    public async Task ACommandWithAMaybeParameterDoesNotSendWhenItsCellIsFalseAtTheSend()
    {
        CellSink<bool> enabled = Cell.CreateSink(true);
        StreamSink<Maybe<int>> sink = Stream.CreateSink<Maybe<int>>();
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(
                firingsStreamSink: sink,
                isEnabledCell: enabled);

        using (a.FiringsStream.Listen(fired.Add))
        {
            ExecuteThenDisable(command: a, parameter: null, enabled: enabled);

            // An int and not a Maybe. Only the command for a Maybe parameter accepts it, thus
            // this also shows that the factory built that command.
            EnableThenExecute(command: a, parameter: 2, enabled: enabled);

            await Assert.That(fired)
                .IsEquivalentTo(expected: [Maybe.Some(2)], ordering: CollectionOrdering.Matching)
                .Because("only the second call found the cell true");
        }
    }

    /// <summary>
    ///     The factory is the only way to build a bindable, and each bindable needs a
    ///     scheduler.
    ///     Thus, a factory with no scheduler fails at its construction, and not at the
    ///     first notification on an incorrect thread.
    /// </summary>
    [Test]
    public async Task TheFactoryRejectsANullScheduler() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => new BindableFactory(null!)).ThrowsExactly<ArgumentNullException>();

    // Each member that takes a comparer has a twin without it, and the twin uses the default
    // comparer. The three tests below show that each member with a comparer gives it to the
    // bindable.
    [Test]
    public async Task OneWayUsesTheSuppliedComparer()
    {
        CountingComparer comparer = new();
        CellSink<int> c = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = Factory().CreateOneWay(cell: c, comparer: comparer);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoWayOnACellAndAStreamSinkUsesTheSuppliedComparer()
    {
        CountingComparer comparer = new();
        CellSink<int> c = Cell.CreateSink(0);
        StreamSink<int> edits = Stream.CreateSink<int>();

        using ITwoWayBindableValue<int> b =
            Factory().CreateTwoWay(cell: c, editsStreamSink: edits, comparer: comparer);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoWayOnACellSinkUsesTheSuppliedComparer()
    {
        CountingComparer comparer = new();
        CellSink<int> c = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = Factory().CreateTwoWay(sink: c, comparer: comparer);

        c.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoWayOnACellAndAStreamSinkWithNoComparerSendsTheWritesOfTheView()
    {
        CellSink<int> c = Cell.CreateSink(0);
        StreamSink<int> edits = Stream.CreateSink<int>();
        List<int> written = [];

        using ITwoWayBindableValue<int> b = Factory().CreateTwoWay(cell: c, editsStreamSink: edits);
        using IListener listener = edits.Listen(written.Add);

        c.Send(1);
        b.Value = 2;

        // No code sends the edit to the cell. Thus, the bindable shows the value of the cell.
        await Assert.That(b.Value).IsEqualTo(1);

        await Assert.That(written)
            .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching);
    }

    // A member that requires its argument must not use the default for a null from a caller that
    // ignores the annotations. The twin without the argument is the member for the default.
    [Test]
    public async Task OneWayRejectsANullComparer() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => Factory().CreateOneWay(cell: Cell.Constant(0), comparer: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("comparer");

    [Test]
    public async Task TwoWayOnACellAndAStreamSinkRejectsANullComparer() =>
        await Assert.That(static () => Factory()
                .CreateTwoWay(
                    cell: Cell.Constant(0),
                    editsStreamSink: Stream.CreateSink<int>(),
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    comparer: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("comparer");

    [Test]
    public async Task TwoWayOnACellSinkRejectsANullComparer() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => Factory().CreateTwoWay(sink: Cell.CreateSink(0), comparer: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("comparer");

    [Test]
    public async Task ACommandWithAParameterRejectsANullCell() =>
        await Assert.That(static () => Factory()
                .CreateBindableAction(
                    firingsStreamSink: Stream.CreateSink<int>(),
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    isEnabledCell: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("isEnabledCell");

    [Test]
    public async Task ACommandWithNoParameterRejectsANullCell() =>
        await Assert.That(static () => Factory()
                .CreateBindableAction(
                    firingsStreamSink: Stream.CreateSink<Unit>(),
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    isEnabledCell: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("isEnabledCell");

    [Test]
    public async Task ACommandWithAMaybeParameterRejectsANullCell() =>
        await Assert.That(static () => Factory()
                .CreateBindableAction(
                    firingsStreamSink: Stream.CreateSink<Maybe<int>>(),
                    // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                    isEnabledCell: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("isEnabledCell");

    // The three tests below show that each command with no cell is always available. The test for
    // a Maybe parameter also shows that the compiler selects the member for a Maybe, because only
    // that command accepts an int.
    [Test]
    public async Task ACommandWithAParameterAndNoCellSendsItsParameter()
    {
        StreamSink<int> sink = Stream.CreateSink<int>();
        List<int> fired = [];

        using IBindableAction<int> a = Factory().CreateBindableAction(sink);
        using IListener listener = a.FiringsStream.Listen(fired.Add);

        await Assert.That(a.CanExecute(1)).IsTrue();

        a.Execute(1);

        await Assert.That(fired).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACommandWithNoParameterAndNoCellIgnoresItsParameter()
    {
        StreamSink<Unit> sink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        // The type of the variable is the type with no type parameter. Thus, this compiles only
        // when the compiler selects the member for a StreamSink of Unit.
        using IBindableAction a = Factory().CreateBindableAction(sink);
        using IListener listener = a.FiringsStream.Listen(fired.Add);

        await Assert.That(a.CanExecute(null)).IsTrue();

        a.Execute("anything at all");

        await Assert.That(fired.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ACommandWithAMaybeParameterAndNoCellAcceptsAValueAndNull()
    {
        StreamSink<Maybe<int>> sink = Stream.CreateSink<Maybe<int>>();
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a = Factory().CreateBindableAction(sink);
        using IListener listener = a.FiringsStream.Listen(fired.Add);

        await Assert.That(a.CanExecute(null)).IsTrue();

        a.Execute(2);
        a.Execute(null);

        await Assert.That(fired)
            .IsEquivalentTo(expected: [Maybe.Some(2), Maybe.None], ordering: CollectionOrdering.Matching);
    }

    // The member for a Maybe parameter gets a value of type T. Thus, a StreamSink of Unit with
    // a cell must also select the member with no type parameter.
    [Test]
    public async Task ACommandWithNoParameterAndACellIgnoresItsParameter()
    {
        StreamSink<Unit> sink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction a = Factory().CreateBindableAction(
            firingsStreamSink: sink,
            isEnabledCell: Cell.Constant(true));

        using IListener listener = a.FiringsStream.Listen(fired.Add);

        a.Execute("anything at all");

        await Assert.That(fired.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ACommandWithAMaybeParameterAndACellAcceptsAValueAndNull()
    {
        StreamSink<Maybe<int>> sink = Stream.CreateSink<Maybe<int>>();
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a = Factory().CreateBindableAction(
            firingsStreamSink: sink,
            isEnabledCell: Cell.Constant(true));

        using IListener listener = a.FiringsStream.Listen(fired.Add);

        a.Execute(2);
        a.Execute(null);

        await Assert.That(fired)
            .IsEquivalentTo(expected: [Maybe.Some(2), Maybe.None], ordering: CollectionOrdering.Matching);
    }

    // A method that is generic in T cannot select the member for Unit or for a Maybe. The
    // compiler selects the generic member, with and without a cell.
    [Test]
    public async Task AMethodThatIsGenericInTGetsTheGenericCommand()
    {
        StreamSink<int> sink = Stream.CreateSink<int>();
        CellSink<bool> enabled = Cell.CreateSink(true);
        List<int> fired = [];

        using IBindableAction<int> withoutCell = CreateInGenericMethod(sink);
        using IBindableAction<int> withCell = CreateInGenericMethod(firingsStreamSink: sink, isEnabledCell: enabled);
        using IListener listener = sink.Listen(fired.Add);

        enabled.Send(false);
        withoutCell.Execute(1);
        withCell.Execute(2);

        await Assert.That(withoutCell.CanExecute(1)).IsTrue();
        await Assert.That(withCell.CanExecute(2)).IsFalse();
        await Assert.That(fired).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     Gives the factory as its interface. Thus, the tests that use it select
    ///     among the members of the interface.
    /// </summary>
#pragma warning disable CA1859 // The tests select among the members of the interface on purpose.
    private static IBindableFactory Factory() => new BindableFactory(BindingScheduler.Immediate);
#pragma warning restore CA1859 // The tests select among the members of the interface on purpose.

    private static IBindableAction<T> CreateInGenericMethod<T>(StreamSink<T> firingsStreamSink)
        where T : notnull =>
        Factory().CreateBindableAction(firingsStreamSink);

    private static IBindableAction<T> CreateInGenericMethod<T>(
        StreamSink<T> firingsStreamSink,
        Cell<bool> isEnabledCell)
        where T : notnull =>
        Factory().CreateBindableAction(firingsStreamSink: firingsStreamSink, isEnabledCell: isEnabledCell);

    /// <summary>
    ///     Calls the command and makes the cell false in one transaction. The send
    ///     runs after that transaction closes, thus it finds the cell false.
    /// </summary>
    private static void ExecuteThenDisable(ICommand command, object? parameter, CellSink<bool> enabled) =>
        Transaction.RunVoid(() =>
        {
            command.Execute(parameter);
            enabled.Send(false);
        });

    /// <summary>Makes the cell true, and then calls the command.</summary>
    private static void EnableThenExecute(ICommand command, object? parameter, CellSink<bool> enabled)
    {
        enabled.Send(true);
        command.Execute(parameter);
    }

    /// <summary>
    ///     Counts the calls to <see cref="Equals(int, int)" />, and then compares as
    ///     the default comparer.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage - The summary says what this comparer counts, and the interface does not.
    private sealed class CountingComparer : IEqualityComparer<int>
    {
        public int Calls { get; private set; }

        public bool Equals(int x, int y)
        {
            this.Calls++;

            return x == y;
        }

        public int GetHashCode(int obj) => obj;
    }

    /// <summary>
    ///     Keeps a record that the code asked it, and then operates as the immediate
    ///     scheduler.
    ///     Thus, the bindable in the test continues to operate.
    /// </summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class RecordingScheduler : IBindingScheduler
    {
        public int Posts { get; private set; }

        /// <inheritdoc />
        public bool CheckAccess() => true;

        public void Post(Action action)
        {
            this.Posts++;
            BindingScheduler.Immediate.Post(action);
        }
    }
}
