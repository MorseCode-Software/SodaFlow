using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Analyzers.Tests;

/// <summary>Checks the state that the analyzer keeps for a value.</summary>
internal sealed class LoopStateTests
{
    /// <summary>
    ///     The join of two states has each object of the two states one time. The
    ///     objects of the first state come first, in their order, and then each
    ///     object that only the second state has.
    /// </summary>
    /// <remarks>
    ///     The join has two paths, for a short array of objects and for a long
    ///     one. The second case here is long, and it uses the path with a set.
    /// </remarks>
    /// <param name="inEach">The number of objects of each state.</param>
    /// <param name="inTheTwo">The number of objects that the two states have together.</param>
    [Test]
    [Arguments(4, 2)]
    [Arguments(18, 10)]
    public async Task TheJoinOfTwoStatesHasEachObjectOneTime(int inEach, int inTheTwo)
    {
        MadeObject[] all =
        [
            .. Enumerable.Range(start: 0, count: 2 * inEach - inTheTwo)
                .Select(static _ =>
                    new MadeObject(
                        type: null,
                        exact: false,
                        frame: null,
                        turn: null,
                        isOfTurnsBefore: false,
                        shapeOf: null,
                        shapePart: 0))
        ];

        LoopState first = LoopState.None.WithObjects([.. all.Take(inEach)]);
        LoopState second = LoopState.None.WithObjects([.. all.Skip(inEach - inTheTwo)]);

        await Assert.That(first.Join(second).Objects.SequenceEqual(all)).IsTrue();
    }

    /// <summary>
    ///     A chain of objects with more levels than the limit has the shape of a
    ///     chain with one level less. A loop that builds a chain adds a level at
    ///     each read. Thus, the walk of such a loop finds a read that gives
    ///     nothing new, and stops. The looped cell in the last object stays
    ///     pending in the summary of the levels below the limit.
    /// </summary>
    [Test]
    public async Task AChainOfObjectsLongerThanTheLimitHasTheShapeOfAShorterChain()
    {
        INamedTypeSymbol node =
            CSharpCompilation.Create(
                    assemblyName: "Chain",
                    syntaxTrees: [CSharpSyntaxTree.ParseText("public sealed class Node { public object C; public Node Next; }")])
                .GetTypeByMetadataName("Node")
            ?? throw new InvalidOperationException("The compilation has no type Node.");

        ISymbol next = node.GetMembers("Next").Single();

        await Assert.That(Chain(node: node, levels: 21).Shape).IsEqualTo(Chain(node: node, levels: 20).Shape);

        LoopState last = Chain(node: node, levels: 20);

        while (last.Members is { } members && members.Has(next))
        {
            last = members.StateOf(next);
        }

        await Assert.That(last.Pending).IsTrue();
    }

    // A chain of objects of the given type, each in the Next of the one after it. The C of the first
    // object made, which is the last in the chain, has a looped cell.
    private static LoopState Chain(INamedTypeSymbol node, int levels)
    {
        ISymbol cell = node.GetMembers("C").Single();
        ISymbol next = node.GetMembers("Next").Single();
        LoopState chain = LoopState.None;

        for (int level = 0; level < levels; level++)
        {
            ImmutableDictionary<ISymbol, LoopState> members =
                ImmutableDictionary.Create<ISymbol, LoopState>(SymbolEqualityComparer.Default)
                    .Add(key: cell, value: level == 0 ? LoopState.PendingPlaceholder : LoopState.None)
                    .Add(key: next, value: chain);

            chain = LoopState.None.WithMembers(Construction.Of(members: members, type: node));
        }

        return chain;
    }
}
