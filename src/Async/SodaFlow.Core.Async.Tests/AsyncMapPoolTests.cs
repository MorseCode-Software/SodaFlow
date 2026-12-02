using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace SodaFlow.Async.Tests;

/// <summary>
///     Covers the sequence in which <see cref="AsyncMapPool" /> runs its work. The
///     test keeps the work items that the pool gets, and then runs them one at a
///     time. Thus, the sequence does not change from run to run.
/// </summary>
public sealed class AsyncMapPoolTests
{
    [Test]
    public async Task AnEndRunsBeforeTheAdmissionsThatWaitBeforeIt()
    {
        List<Action> posted = [];
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Add);

        pool.Run(() => ran.Add("admission 1"));
        pool.Run(() => ran.Add("admission 2"));
        pool.RunEnd(() => ran.Add("end 1"));
        pool.Run(() => ran.Add("disposal"));
        pool.RunEnd(() => ran.Add("end 2"));

        posted[0]();

        await Assert.That(ran).IsEquivalentTo(expected: ["end 1"], ordering: CollectionOrdering.Matching);

        posted[1]();

        await Assert.That(ran).IsEquivalentTo(expected: ["end 1", "end 2"], ordering: CollectionOrdering.Matching);

        for (int i = 2; i < posted.Count; i++)
        {
            posted[i]();
        }

        await Assert.That(ran)
            .IsEquivalentTo(
                expected: ["end 1", "end 2", "admission 1", "admission 2", "disposal"],
                ordering: CollectionOrdering.Matching);
    }

    // Each call posts one work item, and each work item runs one unit. Thus, a unit that the current
    // unit adds also gets a work item of its own, and no work item finds an empty queue.
    [Test]
    public async Task EachWorkItemRunsOneUnit()
    {
        Queue<Action> posted = new();
        List<string> ran = [];
        AsyncMapPool pool = new(post: posted.Enqueue);
        int workItems = 0;

        pool.Run(() =>
        {
            ran.Add("admission");
            pool.RunEnd(() => ran.Add("end"));
            pool.Run(() => ran.Add("next admission"));
        });

        // A unit can post more work items while it runs, thus the loop reads the queue again after
        // each one.
        while (posted.Count > 0)
        {
            int before = ran.Count;

            posted.Dequeue()();
            workItems++;

            await Assert.That(ran.Count).IsEqualTo(before + 1);
        }

        await Assert.That(workItems).IsEqualTo(3);

        await Assert.That(ran)
            .IsEquivalentTo(expected: ["admission", "end", "next admission"], ordering: CollectionOrdering.Matching);
    }
}
