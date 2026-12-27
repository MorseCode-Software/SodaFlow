using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Collections.Tests;

/// <summary>
///     The tree of the ordered fold, against a list of the same values. The
///     combine puts text together, thus it is associative and not commutative,
///     and a value in the wrong position fails the test.
/// </summary>
public sealed class OrderedFoldTreeTests
{
    private static readonly OrderedFoldTree<string> Tree = new(static (a, b) => a + b);

    [Test]
    public async Task EachOperationGivesTheValuesOfTheListInOrderAndKeepsTheTreeBalanced()
    {
        int checks = 0;

        for (int seed = 1; seed <= 200; seed++)
        {
            Random random = new(seed);
            List<string> list = [];
            OrderedFoldNode<string>? node = null;

            for (int step = 0; step < 300; step++)
            {
                // The tree before the operation must not change, as a failed transaction needs.
                OrderedFoldNode<string>? before = node;
                string valueBefore = string.Concat(list);
                string value = ((char)('a' + random.Next(26))).ToString();

                switch (list.Count == 0 ? 0 : random.Next(5))
                {
                    case 0:
                    case 1:
                    {
                        int index = random.Next(list.Count + 1);
                        node = Tree.Insert(node: node, index: index, value: value);
                        list.Insert(index: index, item: value);

                        break;
                    }

                    case 2:
                    {
                        int index = random.Next(list.Count);
                        node = Tree.Remove(node: node, index: index, removed: out string removed);

                        await Assert.That(removed).IsEqualTo(list[index]);

                        list.RemoveAt(index);

                        break;
                    }

                    case 3:
                    {
                        int index = random.Next(list.Count);
                        node = Tree.Replace(node: node, index: index, value: value);
                        list[index] = value;

                        break;
                    }

                    default:
                    {
                        // A build, as a reset gives.
                        node = Tree.Build([.. list]);

                        break;
                    }
                }

                string because = $"seed {seed}, step {step}";

                await Assert.That(Combined(before)).IsEqualTo(valueBefore).Because(because);
                await Assert.That(Combined(node)).IsEqualTo(string.Concat(list)).Because(because);
                await Assert.That(OrderedFoldNode<string>.CountOf(node)).IsEqualTo(list.Count).Because(because);
                await Assert.That(Check(node)).IsEqualTo(string.Empty).Because(because);

                checks++;
            }
        }

        await Assert.That(checks).IsEqualTo(60_000);
    }

    [Test]
    public async Task APositionOutOfTheTreeThrows()
    {
        OrderedFoldNode<string>? node = Tree.Build(["a", "b"]);

        await Assert.That(() => Tree.Insert(node: node, index: 3, value: "c"))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(() => Tree.Remove(node: node, index: 2, removed: out _))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(() => Tree.Replace(node: node, index: -1, value: "c"))
            .ThrowsExactly<InvalidOperationException>();

        await Assert.That(() => Tree.Remove(node: null, index: 0, removed: out _))
            .ThrowsExactly<InvalidOperationException>();
    }

    [Test]
    public async Task TheHeightStaysNearTheBinaryLogarithmOfTheCount()
    {
        OrderedFoldNode<string>? node = null;

        // Each insert at the end is the worst order for a tree with no balance.
        for (int index = 0; index < 10_000; index++)
        {
            node = Tree.Insert(node: node, index: index, value: "x");
        }

        await Assert.That(OrderedFoldNode<string>.HeightOf(node)).IsLessThanOrEqualTo(20);
        await Assert.That(OrderedFoldNode<string>.CountOf(node)).IsEqualTo(10_000);
    }

    private static string Combined(OrderedFoldNode<string>? node) => node?.Combined ?? string.Empty;

    /// <summary>
    ///     The first node that breaks a rule of the tree, or no text: the count, the
    ///     height, the balance, and the combined value of each branch.
    /// </summary>
    private static string Check(OrderedFoldNode<string>? node)
    {
        if (node is null)
        {
            return string.Empty;
        }

        string inner = Check(node.Left) + Check(node.Right);

        if (inner.Length > 0)
        {
            return inner;
        }

        int leftHeight = OrderedFoldNode<string>.HeightOf(node.Left);
        int rightHeight = OrderedFoldNode<string>.HeightOf(node.Right);
        int count = 1 + OrderedFoldNode<string>.CountOf(node.Left) + OrderedFoldNode<string>.CountOf(node.Right);

        return node.Count != count
            ? $"count of {node.Value}"
            : node.Height != 1 + Math.Max(val1: leftHeight, val2: rightHeight)
                ? $"height of {node.Value}"
                : Math.Abs(leftHeight - rightHeight) > 1
                    ? $"balance of {node.Value}: {leftHeight} and {rightHeight}"
                    : node.Combined != Combined(node.Left) + node.Value + Combined(node.Right)
                        ? $"combined value of {node.Value}"
                        : string.Empty;
    }
}
