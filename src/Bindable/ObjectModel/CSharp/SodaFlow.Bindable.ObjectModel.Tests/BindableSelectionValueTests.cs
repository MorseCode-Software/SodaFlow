using System.Collections.Generic;
using System.Threading.Tasks;
using SodaFlow.Functional;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Bindable.ObjectModel.Tests;

/// <summary>
///     Tests that a new value of the selected item comes to the control, where the comparer finds the new value equal to
///     the old one.
/// </summary>
public sealed class BindableSelectionValueTests
{
    [Test]
    public async Task ANewValueOfASelectedStructComesToTheControl()
    {
        CellSink<IReadOnlyList<Score>> itemsCellSink = Cell.CreateSink<IReadOnlyList<Score>>([new Score(Id: 1, Value: 0)]);

        SingleSelection<Score> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some(new Score(Id: 1, Value: 0)),
            comparer: new ScoreIdComparer());

        using IBindableSelection<Score> pair = new BindableFactory(ImmediateBindingScheduler.Instance).CreateSelection(selection);

        int objectRaises = 0;
        int optionRaises = 0;
        pair.Selected.PropertyChanged += (_, _) => objectRaises++;
        pair.SelectedMaybe.PropertyChanged += (_, _) => optionRaises++;

        itemsCellSink.Send([new Score(Id: 1, Value: 5)]);

        await Assert.That(pair.Selected.Value).IsEqualTo(new Score(Id: 1, Value: 5));
        await Assert.That(pair.SelectedMaybe.Value).IsEqualTo(Maybe.Some(new Score(Id: 1, Value: 5)));

        await Assert.That(pair.SelectedMaybe.Value.Match(onSome: static score => score.Value, onNone: static () => -1))
            .IsEqualTo(5);

        await Assert.That(objectRaises).IsEqualTo(1);
        await Assert.That(optionRaises).IsEqualTo(1);

        // An equal value is no change.
        itemsCellSink.Send([new Score(Id: 1, Value: 5)]);

        await Assert.That(objectRaises).IsEqualTo(1);
        await Assert.That(optionRaises).IsEqualTo(1);
    }

    [Test]
    public async Task ANewObjectOfASelectedClassComesToTheControl()
    {
        Row first = new(Id: 1, Value: 0);
        Row second = new(Id: 1, Value: 5);
        CellSink<IReadOnlyList<Row>> itemsCellSink = Cell.CreateSink<IReadOnlyList<Row>>([first]);

        SingleSelection<Row> selection = SingleSelection.Create(
            itemsCell: itemsCellSink,
            initialSelection: Maybe.Some(first),
            comparer: new RowIdComparer());

        using IBindableSelection<Row> pair = new BindableFactory(ImmediateBindingScheduler.Instance).CreateSelection(selection);

        int objectRaises = 0;
        pair.Selected.PropertyChanged += (_, _) => objectRaises++;

        itemsCellSink.Send([second]);

        Row? graphRow = selection.SelectedCell.Sample().Match<Row?>(onSome: static row => row, onNone: static () => null);

        await Assert.That(graphRow).IsSameReferenceAs(second);
        await Assert.That(pair.Selected.Value).IsSameReferenceAs(second);
        await Assert.That(pair.Selected.Value is Row { Value: 5 }).IsTrue();
        await Assert.That(objectRaises).IsEqualTo(1);
    }

    /// <summary>A value of the tests of a struct.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private readonly record struct Score(int Id, int Value);

    /// <summary>A row of the tests of a class.</summary>
    private sealed record Row(int Id, int Value);

    /// <summary>Compares two values by their id.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class ScoreIdComparer : IEqualityComparer<Score>
    {
        public bool Equals(Score x, Score y) => x.Id == y.Id;

        public int GetHashCode(Score obj) => obj.Id;
    }

    /// <summary>Compares two rows by their id.</summary>
    // ReSharper disable once InheritdocConsiderUsage
    private sealed class RowIdComparer : IEqualityComparer<Row>
    {
        public bool Equals(Row? x, Row? y) => x?.Id == y?.Id;

        public int GetHashCode(Row obj) => obj.Id;
    }
}
