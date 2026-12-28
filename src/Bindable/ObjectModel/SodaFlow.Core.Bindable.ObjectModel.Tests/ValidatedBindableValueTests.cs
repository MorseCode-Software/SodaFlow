using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests what a binding gets from a two-way value with its errors: the value
///     first, then the errors in a job of their own, and the errors of the graph
///     only.
/// </summary>
public sealed class ValidatedBindableValueTests
{
    private const string TooShort = "Too short.";

    private static readonly IReadOnlyList<string> NoErrors = [];

    // A new list at each call, as a rule in the graph gives it.
    private static IReadOnlyList<string> Validate(string text) => text.Length < 3 ? [TooShort] : [];

    private static List<string> ErrorsOf(INotifyDataErrorInfo errorInfo, string? propertyName) =>
        [.. errorInfo.GetErrors(propertyName).Cast<string>()];

    private static string Joined(INotifyDataErrorInfo errorInfo) =>
        string.Join(separator: ",", values: ErrorsOf(errorInfo: errorInfo, propertyName: "Value"));

    // Logs each event with what a handler reads in it. Each event must come from the value itself.
    private static List<string> Record(IValidatedBindableValue<string> value)
    {
        List<string> log = [];

        value.PropertyChanged += (sender, e) =>
            log.Add($"{e.PropertyName} {value.Value} [{Joined(value)}] from itself {FromItself(sender)}");

        value.ErrorsChanged += (sender, e) =>
            log.Add($"Errors of {e.PropertyName} [{Joined(value)}] {value.HasErrors} from itself {FromItself(sender)}");

        return log;

        bool FromItself(object? sender) => ReferenceEquals(objA: sender, objB: value);
    }

    // In one transaction that changes the value and its errors, the binding thread gets the value
    // first and the errors after it. A control then validates the value that it shows. This is true
    // in either sequence of the sends, and for errors that the graph derives from the value.
    [Test]
    [Arguments(true, false)]
    [Arguments(true, true)]
    [Arguments(false, false)]
    [Arguments(false, true)]
    public async Task TheValueComesBeforeItsErrorsInOneTransaction(bool withAContext, bool derived)
    {
        QueueingContext context = new();

        IBindingScheduler scheduler =
            withAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        CellSink<string> cellSink = Cell.CreateSink("abc");
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink(NoErrors);
        Cell<IReadOnlyList<string>> errorsCell = derived ? cellSink.Map(Validate) : errorsCellSink;

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCell, scheduler: scheduler);

        List<string> log = Record(name);

        Transaction.RunVoid(() =>
        {
            errorsCellSink.Send([TooShort]);
            cellSink.Send("a");
        });

        context.RunAll();

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["Value a [] from itself True", "Errors of Value [Too short.] True from itself True"],
                ordering: CollectionOrdering.Matching);
    }

    // A handler of the value can open a dialog, which runs a nested message loop. That loop runs the
    // job of the errors inside the handler, one time.
    [Test]
    public async Task ANestedLoopInAHandlerOfTheValueRunsTheErrorsOneTime()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> cellSink = Cell.CreateSink("abc");

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: cellSink.Map(Validate), scheduler: scheduler);

        List<string> log = [];

        name.PropertyChanged += (_, _) =>
        {
            log.Add("the value starts");
            context.RunAll();
            log.Add("the value ends");
        };

        name.ErrorsChanged += (_, _) => log.Add("the errors");

        cellSink.Send("a");
        context.RunAll();

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["the value starts", "the errors", "the value ends"],
                ordering: CollectionOrdering.Matching);
    }

    // At each ErrorsChanged, HasErrors and GetErrors give the new errors. In a handler of the value,
    // they give the errors from before the transaction, because the errors come in the next job.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EachHandlerReadsErrorsThatAgreeAndTheValueReadsTheOldErrors(bool withAContext)
    {
        QueueingContext context = new();

        IBindingScheduler scheduler =
            withAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        CellSink<string> cellSink = Cell.CreateSink("abc");

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: cellSink.Map(Validate), scheduler: scheduler);

        List<string> log = [];
        // ReSharper disable AccessToDisposedClosure - The handlers run only in the sends, before the dispose.
        name.PropertyChanged += (_, _) => log.Add($"value {name.Value} [{Joined(name)}] {name.HasErrors}");
        name.ErrorsChanged += (_, _) => log.Add($"errors [{Joined(name)}] {name.HasErrors}");
        // ReSharper restore AccessToDisposedClosure

        cellSink.Send("a");
        context.RunAll();
        cellSink.Send("abcd");
        context.RunAll();

        await Assert.That(log)
            .IsEquivalentTo(
                expected:
                [
                    "value a [] False",
                    "errors [Too short.] True",
                    "value abcd [Too short.] True",
                    "errors [] False"
                ],
                ordering: CollectionOrdering.Matching);
    }

    // The errors of a transaction that fails stay out. The errors that the value has stay, and no
    // event comes. The next committed change raises its event.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AFailedTransactionRaisesNothingAndKeepsTheErrors(bool withAContext)
    {
        QueueingContext context = new();

        IBindingScheduler scheduler =
            withAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        CellSink<string> cellSink = Cell.CreateSink(string.Empty);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["Required."]);

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: scheduler);

        List<string> log = Record(name);
        Exception? thrown = null;

        // This listener runs after the listener of the value, thus the value has the errors when the
        // transaction fails.
        IListener throwsListener =
            errorsCellSink.Updates().Listen(static _ => throw new InvalidOperationException("fails"));

        try
        {
            errorsCellSink.Send(NoErrors);
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }
        finally
        {
            throwsListener.Dispose();
        }

        context.RunAll();
        List<string> afterTheFailure = [.. log];
        List<string> errorsAfterTheFailure = ErrorsOf(errorInfo: name, propertyName: null);
        bool hasErrorsAfterTheFailure = name.HasErrors;

        errorsCellSink.Send(["Other."]);
        context.RunAll();

        await Assert.That(thrown).IsNotNull();
        await Assert.That(afterTheFailure).IsEmpty();

        await Assert.That(errorsAfterTheFailure)
            .IsEquivalentTo(expected: ["Required."], ordering: CollectionOrdering.Matching);

        await Assert.That(hasErrorsAfterTheFailure).IsTrue();

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["Errors of Value [Other.] True from itself True"],
                ordering: CollectionOrdering.Matching);
    }

    // Errors that change with no change of the value raise ErrorsChanged only. A new list with the
    // same strings raises nothing, also when a rule over the value gives it at each edit.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task OnlyErrorsWithOtherStringsRaiseErrorsChanged(bool withAContext)
    {
        QueueingContext context = new();

        IBindingScheduler scheduler =
            withAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        CellSink<string> cellSink = Cell.CreateSink("abc");
        CellSink<IReadOnlyList<string>> otherErrorsCellSink = Cell.CreateSink(NoErrors);

        Cell<IReadOnlyList<string>> errorsCell =
            cellSink.Lift(
                cell2: otherErrorsCellSink,
                f: static IReadOnlyList<string> (text, other) => [.. Validate(text), .. other]);

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCell, scheduler: scheduler);

        List<string> log = Record(name);

        otherErrorsCellSink.Send(["Taken."]);
        context.RunAll();
        List<string> afterTheErrors = [.. log];

        otherErrorsCellSink.Send(new List<string> { "Taken." });
        cellSink.Send("abcd");
        context.RunAll();
        List<string> afterTheSameStrings = [.. log];

        cellSink.Send("a");
        context.RunAll();
        cellSink.Send("b");
        context.RunAll();

        await Assert.That(afterTheErrors)
            .IsEquivalentTo(
                expected: ["Errors of Value [Taken.] True from itself True"],
                ordering: CollectionOrdering.Matching);

        await Assert.That(afterTheSameStrings)
            .IsEquivalentTo(
                expected:
                [
                    "Errors of Value [Taken.] True from itself True",
                    "Value abcd [Taken.] from itself True"
                ],
                ordering: CollectionOrdering.Matching);

        await Assert.That(log)
            .IsEquivalentTo(
                expected:
                [
                    "Errors of Value [Taken.] True from itself True",
                    "Value abcd [Taken.] from itself True",
                    "Value a [Taken.] from itself True",
                    "Errors of Value [Too short.,Taken.] True from itself True",
                    "Value b [Too short.,Taken.] from itself True"
                ],
                ordering: CollectionOrdering.Matching);
    }

    // The errors are the errors of the property "Value". A binding engine asks for the errors of the
    // object with null or an empty name. Each other name has no errors, from one empty array.
    [Test]
    public async Task GetErrorsGivesTheErrorsForTheValueAndTheObjectOnly()
    {
        CellSink<string> cellSink = Cell.CreateSink(string.Empty);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["A.", "B."]);

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: BindingScheduler.Immediate);

        List<string> forNull = ErrorsOf(errorInfo: name, propertyName: null);
        List<string> forAnEmptyName = ErrorsOf(errorInfo: name, propertyName: string.Empty);
        List<string> forTheValue = ErrorsOf(errorInfo: name, propertyName: "Value");
        List<string> forTheCell = ErrorsOf(errorInfo: name, propertyName: "Cell");
        bool hasErrors = name.HasErrors;

        errorsCellSink.Send(NoErrors);

        await Assert.That(forNull).IsEquivalentTo(expected: ["A.", "B."], ordering: CollectionOrdering.Matching);
        await Assert.That(forAnEmptyName).IsEquivalentTo(expected: ["A.", "B."], ordering: CollectionOrdering.Matching);
        await Assert.That(forTheValue).IsEquivalentTo(expected: ["A.", "B."], ordering: CollectionOrdering.Matching);
        await Assert.That(forTheCell).IsEmpty();
        await Assert.That(name.GetErrors("Cell")).IsSameReferenceAs(name.GetErrors("Other"));
        await Assert.That(hasErrors).IsTrue();
        await Assert.That(name.HasErrors).IsFalse();
        await Assert.That(ErrorsOf(errorInfo: name, propertyName: null)).IsEmpty();
    }

    // A null list from the graph is no errors.
    [Test]
    public async Task ANullListIsNoErrors()
    {
        CellSink<string> cellSink = Cell.CreateSink(string.Empty);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["A."]);

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: BindingScheduler.Immediate);

        List<string> log = Record(name);

        // ReSharper disable once NullableWarningSuppressionIsUsed - Testing a null from the graph.
        errorsCellSink.Send(null!);

        await Assert.That(name.HasErrors).IsFalse();
        await Assert.That(ErrorsOf(errorInfo: name, propertyName: null)).IsEmpty();

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["Errors of Value [] False from itself True"],
                ordering: CollectionOrdering.Matching);
    }

    // The transaction that builds the value gives its first errors, with each change of that
    // transaction. Thus, that change raises no event.
    [Test]
    public async Task TheFirstErrorsAreTheErrorsAtTheCloseOfTheBuildingTransaction()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> cellSink = Cell.CreateSink(string.Empty);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink(NoErrors);

        using IValidatedBindableValue<string> name = Transaction.Run(() =>
        {
            IValidatedBindableValue<string> built =
                cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: scheduler);

            errorsCellSink.Send(["Required."]);

            return built;
        });

        List<string> log = Record(name);
        context.RunAll();

        await Assert.That(ErrorsOf(errorInfo: name, propertyName: null))
            .IsEquivalentTo(expected: ["Required."], ordering: CollectionOrdering.Matching);

        await Assert.That(log).IsEmpty();
    }

    // A building transaction that fails publishes no first errors. The value then samples the cell,
    // and the committed errors after it are not older than the sample.
    [Test]
    public async Task AValueFromAFailedTransactionSamplesTheErrors()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> cellSink = Cell.CreateSink(string.Empty);
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink(NoErrors);
        IValidatedBindableValue<string>? built = null;

        try
        {
            Transaction.RunVoid(() =>
            {
                built = cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: scheduler);

                throw new InvalidOperationException("fails");
            });
        }
        catch (InvalidOperationException)
        {
        }

        // ReSharper disable once NullableWarningSuppressionIsUsed - The transaction set it before it threw.
        using IValidatedBindableValue<string> name = built!;
        List<string> log = Record(name);
        errorsCellSink.Send(["A."]);
        List<string> first = ErrorsOf(errorInfo: name, propertyName: null);
        context.RunAll();
        errorsCellSink.Send(["B."]);
        context.RunAll();

        await Assert.That(first).IsEquivalentTo(expected: ["A."], ordering: CollectionOrdering.Matching);

        await Assert.That(log)
            .IsEquivalentTo(
                expected: ["Errors of Value [B.] True from itself True"],
                ordering: CollectionOrdering.Matching);
    }

    // After Dispose, the value and the errors raise nothing, and a job in the queue does nothing. The
    // two keep what they had for a control that reads them while it unbinds.
    [Test]
    public async Task DisposeStopsTheValueAndTheErrors()
    {
        QueueingContext context = new();
        SynchronizationContextBindingScheduler scheduler = new(context);
        CellSink<string> cellSink = Cell.CreateSink("a");
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["A."]);

        IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: scheduler);

        int notifications = 0;
        name.PropertyChanged += (_, _) => notifications++;
        name.ErrorsChanged += (_, _) => notifications++;
        List<string> errorsBefore = ErrorsOf(errorInfo: name, propertyName: null);

        Transaction.RunVoid(() =>
        {
            cellSink.Send("b");
            errorsCellSink.Send(["B."]);
        });

        name.Dispose();
        int jobsInTheQueue = context.RunAll();

        cellSink.Send("c");
        errorsCellSink.Send(["C."]);
        int jobsAfterTheDisposal = context.RunAll();

        await Assert.That(jobsInTheQueue).IsEqualTo(2);
        await Assert.That(jobsAfterTheDisposal).IsEqualTo(0);
        await Assert.That(notifications).IsEqualTo(0);
        await Assert.That(name.Value).IsEqualTo("a");
        await Assert.That(errorsBefore).IsEquivalentTo(expected: ["A."], ordering: CollectionOrdering.Matching);

        await Assert.That(ErrorsOf(errorInfo: name, propertyName: null))
            .IsEquivalentTo(expected: ["A."], ordering: CollectionOrdering.Matching);
    }

    // Each read of the errors checks the thread, as Value does.
    [Test]
    public async Task AReadOfTheErrorsOnADifferentThreadThrows()
    {
        SynchronizationContextBindingScheduler scheduler = new(new QueueingContext());
        CellSink<string> cellSink = Cell.CreateSink("a");
        CellSink<IReadOnlyList<string>> errorsCellSink = Cell.CreateSink<IReadOnlyList<string>>(["A."]);

        using IValidatedBindableValue<string> name =
            cellSink.ToValidatedTwoWayImpl(errorsCell: errorsCellSink, scheduler: scheduler);

        List<string> thrown = [];

        Thread reader = new(() =>
        {
            // ReSharper disable AccessToDisposedClosure - The thread ends at Join, before the dispose.
            Read(member: "Value", read: () => _ = name.Value);
            Read(member: "GetErrors", read: () => _ = name.GetErrors(null));
            Read(member: "HasErrors", read: () => _ = name.HasErrors);
            // ReSharper restore AccessToDisposedClosure
        });

        reader.Start();
        reader.Join();
        bool hasErrorsOnTheBindingThread = name.HasErrors;

        await Assert.That(thrown)
            .IsEquivalentTo(expected: ["Value", "GetErrors", "HasErrors"], ordering: CollectionOrdering.Matching);

        await Assert.That(hasErrorsOnTheBindingThread).IsTrue();

        return;

        void Read(string member, Action read)
        {
            try
            {
                read();
            }
            catch (InvalidOperationException)
            {
                thrown.Add(member);
            }
        }
    }

    // A text box with a two-way binding that validates. The user types a wrong value. The value goes
    // to the graph, the graph gives an error, and the text box keeps the text and shows the error.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task AWrongValueFromTheViewStaysAndGetsItsError(bool withAContext)
    {
        QueueingContext context = new();

        IBindingScheduler scheduler =
            withAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        StreamSink<string> editsStreamSink = Stream.CreateSink<string>();
        Cell<string> nameCell = editsStreamSink.Hold("Alice");

        using IValidatedBindableValue<string> name = nameCell.ToValidatedTwoWayImpl(
            editsStreamSink: editsStreamSink,
            errorsCell: nameCell.Map(Validate),
            scheduler: scheduler);

        FakeTextBox textBox = new(name);

        textBox.Type("Al");
        context.RunAll();

        string textAfterTheWrongValue = textBox.Text;
        string valueAfterTheWrongValue = name.Value;
        List<string> shownAfterTheWrongValue = [.. textBox.Errors];
        bool hasErrorAfterTheWrongValue = textBox.HasError;

        textBox.Type("Alan");
        context.RunAll();

        await Assert.That(textAfterTheWrongValue).IsEqualTo("Al");
        await Assert.That(valueAfterTheWrongValue).IsEqualTo("Al");

        await Assert.That(shownAfterTheWrongValue)
            .IsEquivalentTo(expected: [TooShort], ordering: CollectionOrdering.Matching);

        await Assert.That(hasErrorAfterTheWrongValue).IsTrue();
        await Assert.That(textBox.Text).IsEqualTo("Alan");
        await Assert.That(nameCell.Sample()).IsEqualTo("Alan");
        await Assert.That(textBox.Errors).IsEmpty();
        await Assert.That(textBox.HasError).IsFalse();
    }

    // A rule over two fields puts its error in the errors cell of the property that shows it. A write
    // to the other field raises ErrorsChanged only on that property.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ARuleOverTwoFieldsRaisesErrorsChangedOnlyOnTheFieldThatShowsIt(bool withAContext)
    {
        const string endIsBeforeStart = "The end is before the start.";

        QueueingContext context = new();

        IBindingScheduler scheduler =
            withAContext ? new SynchronizationContextBindingScheduler(context) : BindingScheduler.Immediate;

        CellSink<int> startCellSink = Cell.CreateSink(1);
        CellSink<int> endCellSink = Cell.CreateSink(5);

        Cell<IReadOnlyList<string>> endErrorsCell =
            startCellSink.Lift(
                cell2: endCellSink,
                f: static (start, end) => end < start ? [endIsBeforeStart] : NoErrors);

        using IValidatedBindableValue<int> start =
            startCellSink.ToValidatedTwoWayImpl(errorsCell: Cell.Constant(NoErrors), scheduler: scheduler);

        using IValidatedBindableValue<int> end =
            endCellSink.ToValidatedTwoWayImpl(errorsCell: endErrorsCell, scheduler: scheduler);

        int startErrorsChanged = 0;
        int endErrorsChanged = 0;
        int endValueChanged = 0;
        start.ErrorsChanged += (_, _) => startErrorsChanged++;
        end.ErrorsChanged += (_, _) => endErrorsChanged++;
        end.PropertyChanged += (_, _) => endValueChanged++;

        start.Value = 9;
        context.RunAll();
        List<string> endErrors = ErrorsOf(errorInfo: end, propertyName: "Value");
        bool startHasErrors = start.HasErrors;

        start.Value = 2;
        context.RunAll();

        await Assert.That(endErrors)
            .IsEquivalentTo(expected: [endIsBeforeStart], ordering: CollectionOrdering.Matching);

        await Assert.That(startHasErrors).IsFalse();
        await Assert.That(startErrorsChanged).IsEqualTo(0);
        await Assert.That(endErrorsChanged).IsEqualTo(2);
        await Assert.That(endValueChanged).IsEqualTo(0);
        await Assert.That(end.HasErrors).IsFalse();
    }

    /// <summary>
    ///     Does what a text box with a two-way binding does. It writes the text to
    ///     <c>Value</c>, reads <c>Value</c> back at its notification, and reads the
    ///     errors at <see cref="INotifyDataErrorInfo.ErrorsChanged" />.
    /// </summary>
    private sealed class FakeTextBox
    {
        private readonly IValidatedBindableValue<string> source;

        internal FakeTextBox(IValidatedBindableValue<string> source)
        {
            this.source = source;
            this.Text = source.Value;
            this.Errors = ErrorsOf(errorInfo: source, propertyName: "Value");
            this.HasError = source.HasErrors;
            source.PropertyChanged += this.OnPropertyChanged;
            source.ErrorsChanged += this.OnErrorsChanged;
        }

        internal string Text { get; private set; }

        internal List<string> Errors { get; private set; }

        internal bool HasError { get; private set; }

        internal void Type(string text)
        {
            this.Text = text;
            this.source.Value = text;
        }

        private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Value")
            {
                this.Text = this.source.Value;
            }
        }

        private void OnErrorsChanged(object? sender, DataErrorsChangedEventArgs e)
        {
            this.Errors = ErrorsOf(errorInfo: this.source, propertyName: e.PropertyName);
            this.HasError = this.source.HasErrors;
        }
    }
}
