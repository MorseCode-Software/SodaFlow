using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;
using SodaFlow.Collections;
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
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = new BindableFactory(scheduler).CreateOneWay(cellSink);

        cellSink.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(scheduler.Posts).IsEqualTo(1);
    }

    [Test]
    public async Task TwoWayUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = new BindableFactory(scheduler).CreateTwoWay(cellSink);

        cellSink.Send(1);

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
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);

        using IBindableAction<int> a =
            new BindableFactory(scheduler).CreateBindableAction(
                firingsStreamSink: Stream.CreateSink<int>(),
                isEnabledCell: enabledCellSink);

        enabledCellSink.Send(true);

        await Assert.That(a.CanExecute(null)).IsTrue();

        await Assert.That(scheduler.Posts)
            .IsEqualTo(1)
            .Because("the enablement change went through the injected scheduler");
    }

    [Test]
    public async Task ParameterlessBindableActionUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        CellSink<bool> enabledCellSink = Cell.CreateSink(false);

        using IBindableAction a =
            new BindableFactory(scheduler).CreateBindableAction(
                firingsStreamSink: Stream.CreateSink<Unit>(),
                isEnabledCell: enabledCellSink);

        enabledCellSink.Send(true);

        await Assert.That(a.CanExecute(null)).IsTrue();

        await Assert.That(scheduler.Posts)
            .IsEqualTo(1)
            .Because("the enablement change went through the injected scheduler");
    }

    [Test]
    public async Task ParameterlessBindableActionIgnoresItsParameter()
    {
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(streamSink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            // A command with no parameter does not use the CommandParameter that the author of
            // the XAML supplied, and it must accept that parameter.
            a.Execute("anything at all");

            await Assert.That(fired.Count).IsEqualTo(1);
        }
    }

    // A method that is generic in T can call only the general overload.
    private static IBindableAction<T> FromAGenericMethod<T>(StreamSink<T> streamSink)
        where T : notnull =>
        new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(streamSink);

    // The general overload gets a Unit sink from a method that is generic in T, and from a call
    // with the type argument written. Before, each built a command that accepted only a Unit as its
    // parameter, and each Execute from a view threw.
    [Test]
    public async Task TheGeneralOverloadBuildsACommandThatIgnoresItsParameterForUnit()
    {
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction<Unit> fromAGenericMethod = FromAGenericMethod(streamSink);

        // With the type argument written, the compiler selects the general overload.
        using IBindableAction<Unit> withTheTypeArgument =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction<Unit>(streamSink);

        using (streamSink.Listen(fired.Add))
        {
            fromAGenericMethod.Execute(null);
            fromAGenericMethod.Execute("anything at all");
            withTheTypeArgument.Execute(null);

            await Assert.That(fired.Count).IsEqualTo(3);
        }
    }

    // The command for a Maybe needs the inner type, which the general overload does not have.
    // Thus, it refuses the sink at the construction, and the message names the correct call.
    // Before, it built a command that threw for a null and for a value of the inner type.
    [Test]
    public async Task TheGeneralOverloadRefusesAMaybe()
    {
        StreamSink<Maybe<int>> streamSink = Stream.CreateSink<Maybe<int>>();
        List<string> messages = [];

        List<Func<IDisposable>> calls =
        [
            () => FromAGenericMethod(streamSink),
            () => new BindableFactory(BindingScheduler.Immediate).CreateBindableAction<Maybe<int>>(streamSink)
        ];

        foreach (Func<IDisposable> call in calls)
        {
            try
            {
                using IDisposable built = call();
                messages.Add("no throw");
            }
            catch (ArgumentException e)
            {
                bool namesTheCall =
                    CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                        source: e.Message,
                        value: "StreamSink<Maybe<T>>",
                        options: CompareOptions.Ordinal)
                    >= 0;

                messages.Add(namesTheCall ? "names the call" : e.Message);
            }
        }

        await Assert.That(messages)
            .IsEquivalentTo(expected: ["names the call", "names the call"], ordering: CollectionOrdering.Matching);

        // With no type argument the compiler selects the overload for a Maybe, as before.
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a = new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(streamSink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            a.Execute(null);
            a.Execute(2);

            await Assert.That(fired)
                .IsEquivalentTo(expected: [Maybe.None, Maybe.Some(2)], ordering: CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task TheGeneralOverloadStillCarriesEachOtherParameterFromAGenericMethod()
    {
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> fired = [];

        using IBindableAction<int> a = FromAGenericMethod(streamSink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            a.Execute(1);

            await Assert.That(fired).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
        }
    }

    // Each type of command from the factory gets Execute from the core command. That Execute
    // reads the enablement cell when it sends. The three tests below show that each type sends
    // nothing when the cell is false at the send. Each type sends its parameter when the cell is
    // true.
    [Test]
    public async Task ACommandWithAParameterDoesNotSendWhenItsCellIsFalseAtTheSend()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> fired = [];

        using IBindableAction<int> a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(
                firingsStreamSink: streamSink,
                isEnabledCell: enabledCellSink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            ExecuteThenDisable(command: a, parameter: 1, enabledCellSink: enabledCellSink);
            EnableThenExecute(command: a, parameter: 2, enabledCellSink: enabledCellSink);

            await Assert.That(fired)
                .IsEquivalentTo(expected: [2], ordering: CollectionOrdering.Matching)
                .Because("only the second call found the cell true");
        }
    }

    [Test]
    public async Task ACommandWithNoParameterDoesNotSendWhenItsCellIsFalseAtTheSend()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(
                firingsStreamSink: streamSink,
                isEnabledCell: enabledCellSink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            ExecuteThenDisable(command: a, parameter: null, enabledCellSink: enabledCellSink);
            EnableThenExecute(command: a, parameter: null, enabledCellSink: enabledCellSink);

            await Assert.That(fired.Count).IsEqualTo(1).Because("only the second call found the cell true");
        }
    }

    [Test]
    public async Task ACommandWithAMaybeParameterDoesNotSendWhenItsCellIsFalseAtTheSend()
    {
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);
        StreamSink<Maybe<int>> streamSink = Stream.CreateSink<Maybe<int>>();
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a =
            new BindableFactory(BindingScheduler.Immediate).CreateBindableAction(
                firingsStreamSink: streamSink,
                isEnabledCell: enabledCellSink);

        using (a.FiringsStream.Listen(fired.Add))
        {
            ExecuteThenDisable(command: a, parameter: null, enabledCellSink: enabledCellSink);

            // An int and not a Maybe. Only the command for a Maybe parameter accepts it, thus
            // this also shows that the factory built that command.
            EnableThenExecute(command: a, parameter: 2, enabledCellSink: enabledCellSink);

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

    [Test]
    public async Task TheFactoryRejectsANullHandlerOfFailedWrites() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => new BindableFactory(
                bindingScheduler: BindingScheduler.Immediate,
                handleWriteFailure: null!))
            .ThrowsExactly<ArgumentNullException>();

    [Test]
    public async Task TheFactoryWithAHandlerRejectsANullScheduler() =>
        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
        await Assert.That(static () => new BindableFactory(
                bindingScheduler: null!,
                handleWriteFailure: static _ => { }))
            .ThrowsExactly<ArgumentNullException>();

    /// <summary>
    ///     Each two-way member must give the handler to the value that it makes. A
    ///     member that does not give it makes a value that throws on a write that
    ///     failed. That value operates until the graph throws.
    /// </summary>
    [Test]
    public async Task EachTwoWayValueGetsTheHandlerOfTheFactory()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        List<BindableWriteFailure> failures = [];
        BindableFactory factory = new(bindingScheduler: BindingScheduler.Immediate, handleWriteFailure: failures.Add);

        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();
        Cell<int> acceptedCell = editsStreamSink.Map(v => v < 0 ? throw defect : v).Hold(0);

        using ITwoWayBindableValue<int> fromEdits =
            factory.CreateTwoWay(cell: acceptedCell, editsStreamSink: editsStreamSink);

        CellSink<int> cellSink = Cell.CreateSink(0);
        Cell<int> checkedValueCell = cellSink.Map(v => v < 0 ? throw defect : v);

        // The listener keeps the map linked, thus a send into the sink runs it.
        using IListener listener = checkedValueCell.Listen(static _ => { });
        using ITwoWayBindableValue<int> fromSink = factory.CreateTwoWay(cellSink);

        using ITwoWayBindableValue<int> fromEditsWithComparer = factory.CreateTwoWay(
            cell: acceptedCell,
            editsStreamSink: editsStreamSink,
            comparer: EqualityComparer<int>.Default);

        using ITwoWayBindableValue<int> fromSinkWithComparer =
            factory.CreateTwoWay(cellSink: cellSink, comparer: EqualityComparer<int>.Default);

        fromEdits.Value = -1;
        fromSink.Value = -2;
        fromEditsWithComparer.Value = -3;
        fromSinkWithComparer.Value = -4;

        object?[] expected = [-1, -2, -3, -4];

        await Assert.That(failures.ConvertAll(static failure => failure.Value))
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    /// <summary>
    ///     A factory with no handler keeps the throw of a write that failed. With
    ///     BindingScheduler.Immediate, the setter throws it.
    /// </summary>
    [Test]
    public async Task AFactoryWithNoHandlerThrowsAFailedWrite()
    {
        InvalidOperationException defect = new("The graph refused the value.");
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();
        Cell<int> acceptedCell = editsStreamSink.Map(v => v < 0 ? throw defect : v).Hold(0);

        using ITwoWayBindableValue<int> b =
            new BindableFactory(BindingScheduler.Immediate).CreateTwoWay(
                cell: acceptedCell,
                editsStreamSink: editsStreamSink);

        // The assertion runs the lambda before it returns, thus the lambda cannot have a longer life
        // than the using block.
        // ReSharper disable once AccessToDisposedClosure
        Exception? thrown = await Assert.That(() => b.Value = -1).ThrowsExactly<InvalidOperationException>();

        await Assert.That(thrown).IsSameReferenceAs(defect);
    }

    // Each member that takes a comparer has a twin without it, and the twin uses the default
    // comparer. The three tests below show that each member with a comparer gives it to the
    // bindable.
    [Test]
    public async Task OneWayUsesTheSuppliedComparer()
    {
        CountingComparer comparer = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IOneWayBindableValue<int> b = Factory().CreateOneWay(cell: cellSink, comparer: comparer);

        cellSink.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoWayOnACellAndAStreamSinkUsesTheSuppliedComparer()
    {
        CountingComparer comparer = new();
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();

        using ITwoWayBindableValue<int> b =
            Factory().CreateTwoWay(cell: cellSink, editsStreamSink: editsStreamSink, comparer: comparer);

        cellSink.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoWayOnACellSinkUsesTheSuppliedComparer()
    {
        CountingComparer comparer = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using ITwoWayBindableValue<int> b = Factory().CreateTwoWay(cellSink: cellSink, comparer: comparer);

        cellSink.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    [Test]
    public async Task TwoWayOnACellAndAStreamSinkWithNoComparerSendsTheWritesOfTheView()
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();
        List<int> written = [];

        using ITwoWayBindableValue<int> b = Factory().CreateTwoWay(cell: cellSink, editsStreamSink: editsStreamSink);
        using IListener listener = editsStreamSink.Listen(written.Add);

        cellSink.Send(1);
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
        await Assert.That(static () => Factory().CreateTwoWay(cellSink: Cell.CreateSink(0), comparer: null!))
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
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        List<int> fired = [];

        using IBindableAction<int> a = Factory().CreateBindableAction(streamSink);
        using IListener listener = a.FiringsStream.Listen(fired.Add);

        await Assert.That(a.CanExecute(1)).IsTrue();

        a.Execute(1);

        await Assert.That(fired).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACommandWithNoParameterAndNoCellIgnoresItsParameter()
    {
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        // The type of the variable is the type with no type parameter. Thus, this compiles only
        // when the compiler selects the member for a StreamSink of Unit.
        using IBindableAction a = Factory().CreateBindableAction(streamSink);
        using IListener listener = a.FiringsStream.Listen(fired.Add);

        await Assert.That(a.CanExecute(null)).IsTrue();

        a.Execute("anything at all");

        await Assert.That(fired.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ACommandWithAMaybeParameterAndNoCellAcceptsAValueAndNull()
    {
        StreamSink<Maybe<int>> streamSink = Stream.CreateSink<Maybe<int>>();
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a = Factory().CreateBindableAction(streamSink);
        using IListener listener = a.FiringsStream.Listen(fired.Add);

        await Assert.That(a.CanExecute(null)).IsTrue();

        a.Execute(2);
        a.Execute(null);

        await Assert.That(fired)
            .IsEquivalentTo(expected: [Maybe.Some(2), Maybe.None], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACommandWithAMaybeParameterNamesTheTypeOfAnIncorrectParameter()
    {
        using IBindableAction<Maybe<int>> a = Factory().CreateBindableAction(Stream.CreateSink<Maybe<int>>());

        // ReSharper disable once AccessToDisposedClosure - the assertion runs the lambda before
        // the using disposes a.
        await Assert.That(() => a.Execute("not an int"))
            .ThrowsExactly<InvalidOperationException>()
            .WithMessage(
                "The command parameter must be of type System.Int32, "
                + typeof(Maybe<int>).FullName
                + ", or null, but it is System.String.");
    }

    // The member for a Maybe parameter gets a value of type T. Thus, a StreamSink of Unit with
    // a cell must also select the member with no type parameter.
    [Test]
    public async Task ACommandWithNoParameterAndACellIgnoresItsParameter()
    {
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();
        List<Unit> fired = [];

        using IBindableAction a = Factory().CreateBindableAction(
            firingsStreamSink: streamSink,
            isEnabledCell: Cell.Constant(true));

        using IListener listener = a.FiringsStream.Listen(fired.Add);

        a.Execute("anything at all");

        await Assert.That(fired.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ACommandWithAMaybeParameterAndACellAcceptsAValueAndNull()
    {
        StreamSink<Maybe<int>> streamSink = Stream.CreateSink<Maybe<int>>();
        List<Maybe<int>> fired = [];

        using IBindableAction<Maybe<int>> a = Factory().CreateBindableAction(
            firingsStreamSink: streamSink,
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
        StreamSink<int> streamSink = Stream.CreateSink<int>();
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);
        List<int> fired = [];

        using IBindableAction<int> withoutCell = CreateInGenericMethod(streamSink);

        using IBindableAction<int> withCell =
            CreateInGenericMethod(firingsStreamSink: streamSink, isEnabledCell: enabledCellSink);

        using IListener listener = streamSink.Listen(fired.Add);

        enabledCellSink.Send(false);
        withoutCell.Execute(1);
        withCell.Execute(2);

        await Assert.That(withoutCell.CanExecute(1)).IsTrue();
        await Assert.That(withCell.CanExecute(2)).IsFalse();
        await Assert.That(fired).IsEquivalentTo(expected: [1], ordering: CollectionOrdering.Matching);
    }

    // The two generic members of the interface go to the same code. Thus, the member with a cell
    // also builds the command that ignores its parameter for Unit, and refuses a Maybe. The cell
    // still controls the command.
    [Test]
    public async Task TheGenericMemberWithACellBuildsForUnitAndRefusesAMaybe()
    {
        StreamSink<Unit> streamSink = Stream.CreateSink<Unit>();
        CellSink<bool> enabledCellSink = Cell.CreateSink(true);
        List<Unit> fired = [];

        using IBindableAction<Unit> a =
            Factory().CreateBindableAction<Unit>(firingsStreamSink: streamSink, isEnabledCell: enabledCellSink);

        using IListener listener = streamSink.Listen(fired.Add);

        a.Execute("anything at all");
        enabledCellSink.Send(false);
        a.Execute(null);

        await Assert.That(fired.Count).IsEqualTo(1).Because("the cell was false at the second call");

        await Assert.That(() => Factory()
                .CreateBindableAction<Maybe<int>>(
                    firingsStreamSink: Stream.CreateSink<Maybe<int>>(),
                    isEnabledCell: enabledCellSink))
            .ThrowsExactly<ArgumentException>();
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
    private static void ExecuteThenDisable(ICommand command, object? parameter, CellSink<bool> enabledCellSink) =>
        Transaction.RunVoid(() =>
        {
            command.Execute(parameter);
            enabledCellSink.Send(false);
        });

    /// <summary>Makes the cell true, and then calls the command.</summary>
    private static void EnableThenExecute(ICommand command, object? parameter, CellSink<bool> enabledCellSink)
    {
        enabledCellSink.Send(true);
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
    // Each member with an errors cell gives the scheduler of the factory to the errors also. The value
    // gets the errors of the graph, and the view writes into the graph.
    [Test]
    [Arguments(Overload.Edits)]
    [Arguments(Overload.EditsWithAComparer)]
    [Arguments(Overload.Sink)]
    [Arguments(Overload.SinkWithAComparer)]
    public async Task ValidatedTwoWayUsesTheInjectedScheduler(Overload overload)
    {
        RecordingScheduler scheduler = new();
        CellSink<int> cellSink = Cell.CreateSink(0);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>([]);

        using IValidatedBindableValue<int> b = CreateValidated(
            factory: new BindableFactory(scheduler),
            overload: overload,
            cellSink: cellSink,
            errorsCell: errorsCellSink,
            comparer: EqualityComparer<int>.Default);

        List<string> errorsChanged = [];
        b.ErrorsChanged += (_, e) => errorsChanged.Add(e.PropertyName ?? string.Empty);

        errorsCellSink.Send(["Wrong."]);
        int postsOfTheErrors = scheduler.Posts;
        cellSink.Send(1);

        await Assert.That(postsOfTheErrors).IsEqualTo(1);
        await Assert.That(errorsChanged).IsEquivalentTo(expected: ["Value"], ordering: CollectionOrdering.Matching);
        await Assert.That(b.HasErrors).IsTrue();
        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(scheduler.Posts).IsGreaterThan(postsOfTheErrors);
    }

    [Test]
    [Arguments(Overload.EditsWithAComparer)]
    [Arguments(Overload.SinkWithAComparer)]
    public async Task ValidatedTwoWayUsesTheSuppliedComparer(Overload overload)
    {
        CountingComparer comparer = new();
        CellSink<int> cellSink = Cell.CreateSink(0);

        using IValidatedBindableValue<int> b = CreateValidated(
            factory: Factory(),
            overload: overload,
            cellSink: cellSink,
            errorsCell: Cell.Constant<IReadOnlyList<string>>([]),
            comparer: comparer);

        cellSink.Send(1);

        await Assert.That(b.Value).IsEqualTo(1);
        await Assert.That(comparer.Calls).IsGreaterThan(0);
    }

    // As for each other two-way member, the value gets the handler of the factory.
    [Test]
    [Arguments(Overload.Edits)]
    [Arguments(Overload.EditsWithAComparer)]
    [Arguments(Overload.Sink)]
    [Arguments(Overload.SinkWithAComparer)]
    public async Task EachValidatedTwoWayValueGetsTheHandlerOfTheFactory(Overload overload)
    {
        InvalidOperationException defect = new("The graph refused the value.");
        List<BindableWriteFailure> failures = [];
        BindableFactory factory = new(bindingScheduler: BindingScheduler.Immediate, handleWriteFailure: failures.Add);
        CellSink<int> cellSink = Cell.CreateSink(0);
        StreamSink<int> editsStreamSink = Stream.CreateSink<int>();

        // The listeners keep the maps linked, thus a send into a sink runs its map.
        using IListener cellListener = cellSink.Map(v => v < 0 ? throw defect : v).Listen(static _ => { });
        using IListener editsListener = editsStreamSink.Map(v => v < 0 ? throw defect : v).Listen(static _ => { });

        using IValidatedBindableValue<int> b = CreateValidated(
            factory: factory,
            overload: overload,
            cellSink: cellSink,
            errorsCell: Cell.Constant<IReadOnlyList<string>>([]),
            comparer: EqualityComparer<int>.Default,
            editsStreamSink: editsStreamSink);

        b.Value = -1;

        object?[] expected = [-1];

        await Assert.That(failures.ConvertAll(static failure => failure.Value))
            .IsEquivalentTo(expected: expected, ordering: CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(Overload.EditsWithAComparer)]
    [Arguments(Overload.SinkWithAComparer)]
    public async Task ValidatedTwoWayRejectsANullComparer(Overload overload) =>
        await Assert.That(() => CreateValidated(
                factory: Factory(),
                overload: overload,
                cellSink: Cell.CreateSink(0),
                errorsCell: Cell.Constant<IReadOnlyList<string>>([]),
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                comparer: null!))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("comparer");

    [Test]
    [Arguments(Overload.Edits)]
    [Arguments(Overload.EditsWithAComparer)]
    [Arguments(Overload.Sink)]
    [Arguments(Overload.SinkWithAComparer)]
    public async Task ValidatedTwoWayRejectsANullErrorsCell(Overload overload) =>
        await Assert.That(() => CreateValidated(
                factory: Factory(),
                overload: overload,
                cellSink: Cell.CreateSink(0),
                // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
                errorsCell: null!,
                comparer: EqualityComparer<int>.Default))
            .ThrowsExactly<ArgumentNullException>()
            .WithParameterName("errorsCell");

    // Calls one member with an errors cell. The members with an edits stream sink show the cell sink, and
    // send the writes of the view into the stream sink.
    private static IValidatedBindableValue<int> CreateValidated(
        IBindableFactory factory,
        Overload overload,
        CellSink<int> cellSink,
        Cell<IReadOnlyList<string>> errorsCell,
        IEqualityComparer<int> comparer,
        StreamSink<int>? editsStreamSink = null) =>
        overload switch
        {
            Overload.Edits => factory.CreateTwoWay(
                cell: cellSink,
                editsStreamSink: editsStreamSink ?? Stream.CreateSink<int>(),
                errorsCell: errorsCell),
            Overload.EditsWithAComparer => factory.CreateTwoWay(
                cell: cellSink,
                editsStreamSink: editsStreamSink ?? Stream.CreateSink<int>(),
                comparer: comparer,
                errorsCell: errorsCell),
            Overload.Sink => factory.CreateTwoWay(cellSink: cellSink, errorsCell: errorsCell),
            Overload.SinkWithAComparer =>
                factory.CreateTwoWay(cellSink: cellSink, comparer: comparer, errorsCell: errorsCell),
            _ => throw new ArgumentOutOfRangeException(nameof(overload))
        };

    // The list posts each change through the scheduler of the factory, and the control gets one event
    // for each operation.
    [Test]
    public async Task ListUsesTheInjectedScheduler()
    {
        RecordingScheduler scheduler = new();
        StreamSink<CollectionEdit<int, int, string>> editsStreamSink = Stream.CreateSink<CollectionEdit<int, int, string>>();

        using MappedItems<string> rowsList =
            ReactiveCollection<int, int, string>.Create(
                    keySelector: static identity => identity,
                    initialItems: [new Item<int, string>(identity: 1, state: "a")],
                    editsStreamSink)
                .Map(project: static key => "row " + key.ToString(CultureInfo.InvariantCulture));

        using IBindableList<string> rows = new BindableFactory(scheduler).CreateList(rowsList);
        List<string> events = [];
        rows.CollectionChanged += (_, e) => events.Add($"{e.Action} {e.NewStartingIndex}");

        editsStreamSink.Send(CollectionEdit<int, int, string>.Add(new Item<int, string>(identity: 2, state: "b")));

        await Assert.That(scheduler.Posts).IsEqualTo(1);
        await Assert.That(events).IsEquivalentTo(expected: ["Add 1"], ordering: CollectionOrdering.Matching);
        await Assert.That(rows).IsEquivalentTo(expected: ["row 1", "row 2"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ListWithANullListThrowsAndNamesTheList()
    {
        BindableFactory factory = new(BindingScheduler.Immediate);

        ArgumentNullException? e =
            // ReSharper disable once NullableWarningSuppressionIsUsed - Testing for exception on null.
            await Assert.That(() => factory.CreateList<string>(null!)).ThrowsExactly<ArgumentNullException>();

        await Assert.That(e?.ParamName).IsEqualTo("list");
    }

    // The list has no Cell member, thus it is covariant. A list of row view models is a list of an
    // interface of the rows, with no Map that casts each row.
    [Test]
    public async Task AListOfATypeIsAListOfItsBase()
    {
        using MappedItems<string> rowsList =
            ReactiveCollection<int, int, string>.Create(
                    keySelector: static identity => identity,
                    initialItems: [new Item<int, string>(identity: 1, state: "a")])
                .Map(project: static key => "row " + key.ToString(CultureInfo.InvariantCulture));

        BindableFactory factory = new(BindingScheduler.Immediate);
        using IBindableList<object> rows = factory.CreateList(rowsList);

        await Assert.That(rows[0]).IsEqualTo("row 1");
    }

    // A test replaces the interface, and not the class. Thus, no code derives from the factory.
    [Test]
    public async Task TheFactoryIsSealed() => await Assert.That(typeof(BindableFactory).IsSealed).IsTrue();

    /// <summary>The four members of the factory that take an errors cell.</summary>
    public enum Overload
    {
        Edits,
        EditsWithAComparer,
        Sink,
        SinkWithAComparer
    }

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
