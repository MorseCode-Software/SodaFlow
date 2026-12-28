using System;
using System.Collections.Generic;
using System.ComponentModel;
using SodaFlow;
using SodaFlow.Bindable.ObjectModel;

namespace ListProbe;

/// <summary>
///     Two validated values for the V steps. A has the error "Too short." under 3
///     characters. B has the rule over two fields, "Must differ from A.", in its own
///     errors cell only.
/// </summary>
public sealed class ValidationScenario : IDisposable
{
    public const string TooShort = "Too short.";
    public const string MustDiffer = "Must differ from A.";

    private static readonly IReadOnlyList<string> NoErrors = [];

    public ValidationScenario(IBindableFactory factory)
    {
        Cell<IReadOnlyList<string>> aErrorsCell =
            this.ACellSink.Map(static text => text.Length < 3 ? (IReadOnlyList<string>)[TooShort] : NoErrors);

        Cell<IReadOnlyList<string>> bErrorsCell =
            this.BCellSink.Lift(
                this.ACellSink,
                static (b, a) => b == a ? (IReadOnlyList<string>)[MustDiffer] : NoErrors);

        this.A = factory.CreateTwoWay(cellSink: this.ACellSink, errorsCell: aErrorsCell);
        this.B = factory.CreateTwoWay(cellSink: this.BCellSink, errorsCell: bErrorsCell);
        this.A.PropertyChanged += (_, e) => this.ALog.Add($"Value {e.PropertyName}");
        this.A.ErrorsChanged += (_, e) => this.ALog.Add($"ErrorsChanged {e.PropertyName}");
    }

    public CellSink<string> ACellSink { get; } = Cell.CreateSink("start");

    public CellSink<string> BCellSink { get; } = Cell.CreateSink("other");

    public IValidatedBindableValue<string> A { get; }

    public IValidatedBindableValue<string> B { get; }

    /// <summary>The PropertyChanged and ErrorsChanged events of A, in their order, on the binding thread.</summary>
    public List<string> ALog { get; } = [];

    public void Dispose()
    {
        this.A.Dispose();
        this.B.Dispose();
    }
}
