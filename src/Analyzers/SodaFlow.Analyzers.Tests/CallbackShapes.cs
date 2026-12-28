using System;
using System.Collections.Generic;
using SodaFlow;
using SodaFlow.Functional;

namespace SodaFlow.Analyzers.CallbackShapes;

// Each method is one shape of a function that code gives to the library, with a Send in it. The comment SF2002 at the
// end of a line says that the rule reports the send on that line. CallbackAnalyzerTests reads these comments, runs the
// analyzer, and then runs each shape. A shape with a mark must throw InvalidOperationException, and each other shape
// must not throw.
public static class CallbackShapes
{
    // C01. A send in the handler of a listener.
    public static void SendInAListener(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Listen(x => b.Send(x)); // SF2002
        a.Send(1);
    }

    // C02. The same with ListenOnce, in a block.
    public static void SendInAListenOnce(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.ListenOnce(x =>
        {
            if (x > 0)
            {
                b.Send(x); // SF2002
            }
        });
        a.Send(1);
    }

    // C03. The send is the handler.
    public static void SendAsAMethodGroup(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Listen(b.Send); // SF2002
        a.Send(1);
    }

    // C04. A send to a cell sink, in a listener of a cell. The listener runs at the call of Listen.
    public static void SendInAListenerOfACell(StreamSink<int> a, StreamSink<int> b)
    {
        CellSink<int> cellSink = Cell.CreateSink(0);
        using IListener listener = a.Hold(0).Listen(x => cellSink.Send(x)); // SF2002
        a.Send(1);
    }

    // C05. The function of Map.
    public static void SendInAMap(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Map(x =>
        {
            b.Send(x); // SF2002
            return x;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C06. The function of Map of a cell.
    public static void SendInAMapOfACell(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Hold(0).Map(x =>
        {
            b.Send(x); // SF2002
            return x;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C07. The function of Lift.
    public static void SendInALift(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Hold(0).Lift(Cell.Constant(1), (x, y) =>
        {
            b.Send(x); // SF2002
            return x + y;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C08. The function of Filter.
    public static void SendInAFilter(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Filter(x =>
        {
            b.Send(x); // SF2002
            return true;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C09. The function of Choose.
    public static void SendInAChoose(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Choose(x =>
        {
            b.Send(x); // SF2002
            return Maybe.Some(x);
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C10. The function of Snapshot.
    public static void SendInASnapshot(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Snapshot(Cell.Constant(1), (x, y) =>
        {
            b.Send(x); // SF2002
            return x + y;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C11. The function of SnapshotLatest.
    public static void SendInASnapshotLatest(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.SnapshotLatest(Cell.Constant(1), (x, y) =>
        {
            b.Send(x); // SF2002
            return x + y;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C12. The function of Accum.
    public static void SendInAnAccum(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Accum(0, (x, sum) =>
        {
            b.Send(x); // SF2002
            return x + sum;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C13. The function of Collect.
    public static void SendInACollect(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Collect(0, (x, sum) =>
        {
            b.Send(x); // SF2002
            return (x, x + sum);
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C14. The function of Merge.
    public static void SendInAMerge(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Merge(a.Map(static x => x), (x, y) =>
        {
            b.Send(x); // SF2002
            return x + y;
        }).Listen(static _ => { });
        a.Send(1);
    }

    // C15. Transaction.RunVoid in a handler joins the transaction of the handler.
    public static void SendInARunInAListener(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Listen(x => Transaction.RunVoid(() => b.Send(x))); // SF2002
        a.Send(1);
    }

    // C16. Transaction.Post runs the send after the transaction.
    public static void PostInAListener(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Listen(x => Transaction.Post(() => b.Send(x)));
        a.Send(1);
    }

    // C17. The combine function of a sink runs with the sends of the body.
    public static void SendInTheCombineFunctionOfASink(StreamSink<int> a, StreamSink<int> b)
    {
        StreamSink<int> sums = Stream.CreateSink<int>((x, y) =>
        {
            b.Send(x + y);
            return x + y;
        });
        Transaction.RunVoid(() =>
        {
            sums.Send(1);
            sums.Send(2);
        });
    }

    // C18. The handler of ListenOn runs where the post function puts it, which is after the transaction here.
    public static void SendInTheHandlerOfAListenOn(StreamSink<int> a, StreamSink<int> b)
    {
        Queue<Action> queue = new();
        using IListener listener = a.ListenOn(post: queue.Enqueue, handler: x => b.Send(x));
        a.Send(1);
        queue.Dequeue()();
    }

    // C19. The handler only keeps the function. The shape runs it after the transaction.
    public static void SendInAFunctionThatAHandlerKeeps(StreamSink<int> a, StreamSink<int> b)
    {
        Action? later = null;
        using IListener listener = a.Listen(x => later = () => b.Send(x));
        a.Send(1);
        later?.Invoke();
    }

    // C20. A send in the function of Transaction.Run.
    public static void SendInATransaction(StreamSink<int> a, StreamSink<int> b)
    {
        Transaction.Run(() =>
        {
            a.Send(1);
            b.Send(2);
            return 0;
        });
    }

    // C21. A method of the project with the name Listen.
    public static void SendInAMethodOfTheProject(StreamSink<int> a, StreamSink<int> b)
    {
        Other.Listen(x => b.Send(x));
    }

    // C22. Transaction.Run with an action in a handler joins the transaction of the handler.
    public static void SendInARunOfAnActionInAListener(StreamSink<int> a, StreamSink<int> b)
    {
        using IListener listener = a.Listen(x => Transaction.Run(() => b.Send(x))); // SF2002
        a.Send(1);
    }

    // C23. A send in the action of Transaction.Run.
    public static void SendInATransactionOfAnAction(StreamSink<int> a, StreamSink<int> b)
    {
        Transaction.Run(() =>
        {
            a.Send(1);
            b.Send(2);
        });
    }
}

public static class Other
{
    public static void Listen(Action<int> handler) => handler(1);
}
