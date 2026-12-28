using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Tests.Internal;

/// <summary>
///     Covers <see cref="ListChange{T}" /> and <see cref="ListOperation{T}" />: the
///     parts of each kind of operation, and the application of a change to a list.
/// </summary>
/// <remarks>
///     The constructors are internal, thus these tests are here. The result of
///     <c>Map</c> gives the changes to a user.
/// </remarks>
public sealed class ListChangeTests
{
    // Each index is correct for the list that the operation before it left.
    [Test]
    public async Task ApplyToAppliesTheOperationsInSequence()
    {
        List<string> list = ["a", "b", "c"];

        ListChange<string> change =
            ListChange<string>.FromOperations(
                operations:
                [
                    ListOperation<string>.Remove(index: 0, item: "a"),
                    ListOperation<string>.Insert(index: 2, item: "d"),
                    ListOperation<string>.Move(oldIndex: 0, index: 2, item: "b"),
                    ListOperation<string>.Replace(index: 0, oldItem: "c", item: "e")
                ],
                count: 3);

        change.ApplyTo(list);

        await Assert.That(change.IsReset).IsFalse();
        await Assert.That(change.ResetItems).IsEmpty();
        await Assert.That(change.Count).IsEqualTo(3);
        await Assert.That(list).IsEquivalentTo(expected: ["e", "d", "b"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ApplyToOfAResetGivesTheNewContent()
    {
        List<string> list = ["a", "b", "c"];
        ListChange<string> change = ListChange<string>.Reset(["x", "y"]);

        change.ApplyTo(list);

        await Assert.That(change.IsReset).IsTrue();
        await Assert.That(change.Operations).IsEmpty();
        await Assert.That(change.Count).IsEqualTo(2);
        await Assert.That(list).IsEquivalentTo(expected: ["x", "y"], ordering: CollectionOrdering.Matching);
    }

    [Test]
    public async Task ApplyToRefusesNoList()
    {
        ListChange<string> change = ListChange<string>.Reset([]);

        // ReSharper disable once NullableWarningSuppressionIsUsed - The test gives a null list on purpose.
        await Assert.That(() => change.ApplyTo(null!)).ThrowsExactly<ArgumentNullException>();
    }

    // Only a move has a different old position, and only a replacement has an item that left.
    [Test]
    public async Task EachKindGivesItsPositionsAndItsItems()
    {
        ListOperation<string> insert = ListOperation<string>.Insert(index: 1, item: "a");
        ListOperation<string> remove = ListOperation<string>.Remove(index: 2, item: "b");
        ListOperation<string> move = ListOperation<string>.Move(oldIndex: 3, index: 4, item: "c");
        ListOperation<string> replace = ListOperation<string>.Replace(index: 5, oldItem: "d", item: "e");

        await Assert.That(Describe(insert)).IsEqualTo("Insert 1 1 a -");
        await Assert.That(Describe(remove)).IsEqualTo("Remove 2 2 b -");
        await Assert.That(Describe(move)).IsEqualTo("Move 4 3 c -");
        await Assert.That(Describe(replace)).IsEqualTo("Replace 5 5 e d");

        return;

        // The default of a string is null, and the description shows it as a dash.
        static string Describe(ListOperation<string> operation) =>
            $"{operation.Kind} {operation.Index} {operation.OldIndex} {operation.Item} {operation.OldItem ?? "-"}";
    }
}
