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

    /// <summary>
    ///     A change of the origins makes one new state for a state that two
    ///     members have. The new state has the same parts in common as the old
    ///     one, and each part has the new origin.
    /// </summary>
    /// <remarks>
    ///     Before, the change made a new state for each path to a part. Each
    ///     object that the code made from two objects before it doubled the work.
    /// </remarks>
    [Test]
    public async Task ANewOriginKeepsAStateThatTwoMembersHaveAsOneState()
    {
        INamedTypeSymbol part = PartType();
        ISymbol a = part.GetMembers("A").Single();
        ISymbol b = part.GetMembers("B").Single();
        ISymbol origin = part.GetMembers("C").Single();

        LoopState changed = Shared(part: part, levels: 4).From(origin);

        for (int level = 0; level < 3; level++)
        {
            Construction members = changed.Members ?? throw new InvalidOperationException("A level has no members.");

            await Assert.That(ReferenceEquals(objA: members.StateOf(a), objB: members.StateOf(b))).IsTrue();
            await Assert.That(SymbolEqualityComparer.Default.Equals(x: changed.Origin, y: origin)).IsTrue();

            changed = members.StateOf(a);
        }
    }

    /// <summary>
    ///     The read of an origin of a state reads each part one time, also when
    ///     many paths go to a part. Here, eight levels each have the level below
    ///     in 16 members, and no part has an origin.
    /// </summary>
    /// <remarks>
    ///     Before, the read went through each path, which is 16 to the power of 8
    ///     paths here. The test then does not end in its time. Eight is the most
    ///     levels of objects that a state keeps.
    /// </remarks>
    [Test]
    public async Task TheOriginOfAStateWithManyPathsToEachPartIsReadSoon()
    {
        LoopState shared = Shared(part: PartType(), levels: 8);

        ISymbol? found =
            await Task.Run(() => shared.AnyOrigin).WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(found).IsNull();
    }

    /// <summary>
    ///     A state that gets an origin and loses it again is the state that it
    ///     was. An object that goes into a callee and comes back is thus not a
    ///     copy, and two arguments that share an object still share it.
    /// </summary>
    [Test]
    public async Task AStateThatLosesItsOriginsIsTheStateThatItWas()
    {
        INamedTypeSymbol part = PartType();
        ISymbol origin = part.GetMembers("C").Single();
        LoopState shared = Shared(part: part, levels: 4);
        LoopState changed = shared.From(origin);

        await Assert.That(changed.AnyOrigin).IsNotNull();
        await Assert.That(ReferenceEquals(objA: shared.From(origin), objB: changed)).IsTrue();
        await Assert.That(ReferenceEquals(objA: changed.WithOrigins(static _ => null), objB: shared)).IsTrue();
        await Assert.That(ReferenceEquals(objA: shared.WithOrigins(static known => known), objB: shared)).IsTrue();
    }

    /// <summary>
    ///     A state with no more than an origin keeps that origin, and so does a
    ///     state with such a part.
    /// </summary>
    [Test]
    public async Task APartWithOnlyAnOriginKeepsItsOrigin()
    {
        INamedTypeSymbol part = PartType();
        ISymbol a = part.GetMembers("A").Single();
        ISymbol c = part.GetMembers("C").Single();
        LoopState onlyAnOrigin = LoopState.PendingPlaceholder.From(c).WithPending(false).WithLinked(false);

        LoopState owner =
            LoopState.PendingPlaceholder.WithMembers(
                Construction.Of(
                    members: ImmutableDictionary.Create<ISymbol, LoopState>(SymbolEqualityComparer.Default)
                        .Add(key: a, value: onlyAnOrigin),
                    type: part));

        LoopState changed = owner.From(a);

        await Assert.That(SymbolEqualityComparer.Default.Equals(x: changed.Origin, y: a)).IsTrue();
        await Assert.That(SymbolEqualityComparer.Default.Equals(x: changed.Members?.StateOf(a).Origin, y: c)).IsTrue();
        await Assert.That(ReferenceEquals(objA: changed.WithOrigins(static _ => null), objB: owner)).IsTrue();
    }

    /// <summary>
    ///     The state of a placeholder is static, thus it lives as long as the
    ///     compiler. It must not keep a symbol, which holds its compilation.
    /// </summary>
    [Test]
    public async Task AStaticStateKeepsNoOrigin()
    {
        ISymbol origin = PartType().GetMembers("C").Single();

        LoopState first = LoopState.PendingPlaceholder.From(origin);
        LoopState second = LoopState.PendingPlaceholder.From(origin);

        await Assert.That(ReferenceEquals(objA: first, objB: second)).IsFalse();
    }

    /// <summary>
    ///     The shape of a state reads each part one time, also when many paths go
    ///     to a part, as in <see cref="TheOriginOfAStateWithManyPathsToEachPartIsReadSoon" />.
    /// </summary>
    [Test]
    public async Task TheShapeOfAStateWithManyPathsToEachPartIsReadSoon()
    {
        LoopState shared = Shared(part: PartType(), levels: 8);

        await Assert.That(await Task.Run(() => shared.Shape).WaitAsync(TimeSpan.FromSeconds(10)))
            .IsEqualTo(Shared(part: PartType(), levels: 8).Shape);
    }

    // A type with 16 members for the object below, A to P with no C, and the member C for a value.
    private static INamedTypeSymbol PartType() =>
        CSharpCompilation.Create(
                assemblyName: "Shared",
                syntaxTrees:
                [
                    CSharpSyntaxTree.ParseText(
                        "public sealed class Part { public object C; "
                        + "public Part A, B, D, E, F, G, H, I, J, K, L, M, N, O, P, Q; }")
                ])
            .GetTypeByMetadataName("Part")
        ?? throw new InvalidOperationException("The compilation has no type Part.");

    // Levels of objects of the given type. Each level has the level below it in each member but C.
    // The C of the lowest level has a looped cell, and no part has an origin.
    private static LoopState Shared(INamedTypeSymbol part, int levels)
    {
        ISymbol c = part.GetMembers("C").Single();

        ISymbol[] links =
        [
            .. part.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(field => !field.Equals(other: c, equalityComparer: SymbolEqualityComparer.Default))
        ];

        LoopState below = LoopState.PendingPlaceholder;

        for (int level = 0; level < levels; level++)
        {
            ImmutableDictionary<ISymbol, LoopState> members =
                links.Aggregate(
                        seed: ImmutableDictionary.Create<ISymbol, LoopState>(SymbolEqualityComparer.Default),
                        func: (set, link) => set.Add(key: link, value: below))
                    .Add(key: c, value: level == 0 ? LoopState.PendingPlaceholder : LoopState.None);

            below = LoopState.None.WithMembers(Construction.Of(members: members, type: part));
        }

        return below;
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
