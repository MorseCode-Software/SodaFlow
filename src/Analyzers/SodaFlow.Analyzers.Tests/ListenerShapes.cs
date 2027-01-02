using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SodaFlow;
using SodaFlow.Async;
using SodaFlow.Bindable.ObjectModel;
using SodaFlow.Functional;

namespace SodaFlow.Analyzers.ListenerShapes;

// Each method is one shape of a listener. The comment SF2001 at the end of a line says that the rule reports the call
// on that line. ListenerAnalyzerTests reads these comments, runs the analyzer, and then runs each shape. A shape gets a
// sink and a list, and it listens with the Add of the list. Probe.Fire collects and then sends 1. Thus, the list has 1
// when the listener lived to the send.
//
// A shape that the rule reports, or that is a known miss, does not call Probe.Fire. The test calls it after the shape
// returns. Before that return, the JIT can keep a listener that nothing holds alive to the end of the method, for
// example when it inlines Listen. .NET does not limit that time. After the return, nothing holds the listener. Each other
// shape calls Probe.Fire itself, before the end of the method, where its holder is. Each shape gets the full optimization
// of the JIT at its first call. Thus, a shape that keeps its listener keeps it because of a read, and not because the JIT
// keeps each local alive.
//
// This file is test data: the harness compiles it and the analyzer reads it, and the project does not compile it.
public static class ListenerShapes
{
    // L01. A statement of the listen alone, which drops its result.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsAStatement(StreamSink<int> s, List<int> seen)
    {
        s.Listen(seen.Add); // SF2001
    }

    // L02. The same with ListenOnce.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOnceAsAStatement(StreamSink<int> s, List<int> seen)
    {
        s.ListenOnce(seen.Add); // SF2001
    }

    // L03. The same on a cell.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void CellListenAsAStatement(StreamSink<int> s, List<int> seen)
    {
        s.Hold(0).Listen(seen.Add); // SF2001
    }

    // L04. The same at the end of a chain of operators.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOnAMappedStream(StreamSink<int> s, List<int> seen)
    {
        s.Map(static x => x).Filter(static _ => true).Listen(seen.Add); // SF2001
    }

    // L05. A discard.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoADiscard(StreamSink<int> s, List<int> seen)
    {
        _ = s.Listen(seen.Add); // SF2001
    }

    // L06. A local that nothing reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        var listener = s.Listen(seen.Add); // SF2001
    }

    // L07. The same, with the type of the local written.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoATypedLocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add); // SF2001
    }

    // L08. A local with the name _, which is a local and not a discard.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalNamedUnderscore(StreamSink<int> s, List<int> seen)
    {
        var _ = s.Listen(seen.Add); // SF2001
    }

    // L09. A local that is set after its declaration, and that nothing reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalSetLater(StreamSink<int> s, List<int> seen)
    {
        IListener listener;
        listener = s.Listen(seen.Add); // SF2001
    }

    // L10. A local that gets a second listener before a read. The read is of the second one.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalThatIsSetAgain(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add); // SF2001
        listener = s.Listen(static _ => { });
        listener.Dispose();
    }

    // L11. A ListenOnce into a local that nothing reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOnceIntoALocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.ListenOnce(seen.Add); // SF2001
    }

    // L12. The body of a lambda whose delegate returns nothing.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenInAnExpressionLambda(StreamSink<int> s, List<int> seen)
    {
        Action listen = () => s.Listen(seen.Add); // SF2001
        listen();
    }

    // L13. The same as a statement of the lambda.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenInAStatementLambda(StreamSink<int> s, List<int> seen)
    {
        Action listen = () =>
        {
            s.Listen(seen.Add); // SF2001
        };
        listen();
    }

    // L14. The body of a local function that returns nothing.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenInALocalFunction(StreamSink<int> s, List<int> seen)
    {
        void Listen() => s.Listen(seen.Add); // SF2001
        Listen();
    }

    // L15. A conditional access.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenThroughAConditionalAccess(StreamSink<int> s, List<int> seen)
    {
        StreamSink<int>? sink = s;
        sink?.Listen(seen.Add); // SF2001
    }

    // L16. A listen in the function of a transaction.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenInATransaction(StreamSink<int> s, List<int> seen)
    {
        Transaction.RunVoid(() => s.Listen(seen.Add)); // SF2001
    }

    // L17. The extension method, called as a static method.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenCalledAsAStaticMethod(StreamSink<int> s, List<int> seen)
    {
        StreamExtensionMethods.Listen(s, seen.Add); // SF2001
    }

    // L18. A local of a lambda that is set after its declaration, and that nothing reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalOfALambda(StreamSink<int> s, List<int> seen)
    {
        Action listen = () =>
        {
            IListener listener;
            listener = s.Listen(seen.Add); // SF2001
        };
        listen();
    }

    // L19. A local of a different type that nothing reads. The listener goes into it through an implicit conversion.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoADisposableLocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        IDisposable listener = s.Listen(seen.Add); // SF2001
    }

    // L20. A statement of a ListenOn alone. The post function runs the action at once, thus the handler runs in the
    // send, as a Listen handler does.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOnAsAStatement(StreamSink<int> s, List<int> seen)
    {
        s.ListenOn(post: static a => a(), handler: seen.Add); // SF2001
    }

    // L21. A ListenOn of a cell into a local that nothing reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void CellListenOnIntoALocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Hold(0).ListenOn(post: static a => a(), handler: seen.Add); // SF2001
    }

    // K01. A local read after the send.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalReadAfter(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add);
        Probe.Fire(s);
        listener.Dispose();
    }

    // K21. A composite of a list, in a local read after the send. The composite holds the listener.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoACompositeOfAList(StreamSink<int> s, List<int> seen)
    {
        IListener composite = Listener.CreateComposite([s.Listen(seen.Add)]);
        Probe.Fire(s);
        composite.Dispose();
    }

    // K22. The same for a composite of a sequence.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoACompositeOfASequence(StreamSink<int> s, List<int> seen)
    {
        IListener composite = Listener.CreateComposite(Sequences.Once(() => s.Listen(seen.Add)));
        Probe.Fire(s);
        composite.Dispose();
    }

    // K02. A local that GC.KeepAlive reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalKeptAlive(StreamSink<int> s, List<int> seen)
    {
        var listener = s.Listen(seen.Add);
        Probe.Fire(s);
        GC.KeepAlive(listener);
    }

    // K03. A local read on one path only, after the send.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalReadOnOnePath(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add);
        Probe.Fire(s);

        if (seen.Count == 0)
        {
            listener.Dispose();
        }
    }

    // K04. A static field.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoAStaticField(StreamSink<int> s, List<int> seen)
    {
        Holder.Listener = s.Listen(seen.Add);
        Probe.Fire(s);
        Holder.Listener = null;
    }

    // K05. The field of an object that the shape keeps.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoTheFieldOfAKeptOwner(StreamSink<int> s, List<int> seen)
    {
        Owner owner = new(s: s, seen: seen);
        Probe.Fire(s);
        GC.KeepAlive(owner);
    }

    // K06. An element of a list that the shape keeps.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoAKeptList(StreamSink<int> s, List<int> seen)
    {
        List<IListener> keep = [s.Listen(seen.Add)];
        Probe.Fire(s);
        GC.KeepAlive(keep);
    }

    // K07. An argument.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsAnArgument(StreamSink<int> s, List<int> seen)
    {
        List<IListener> keep = [];
        keep.Add(s.Listen(seen.Add));
        Probe.Fire(s);
        GC.KeepAlive(keep);
    }

    // K08. A local that a lambda reads, and the shape runs the lambda after the send.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalThatALambdaReads(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add);
        Action stop = () => listener.Dispose();
        Probe.Fire(s);
        stop();
    }

    // K09. A local read in a finally block.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalReadInAFinally(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add);

        try
        {
            Probe.Fire(s);
        }
        finally
        {
            listener.Dispose();
        }
    }

    // K10. A local that one iteration of a loop sets and the next iteration reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalReadInTheNextPass(StreamSink<int> s, List<int> seen)
    {
        IListener? listener = null;

        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 0)
            {
                listener = s.Listen(seen.Add);
                Probe.Fire(s);
            }
            else
            {
                listener?.Dispose();
            }
        }
    }

    // K11. A lambda that returns the listener.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsTheResultOfALambda(StreamSink<int> s, List<int> seen)
    {
        Func<IListener> listen = () => s.Listen(seen.Add);
        IListener listener = listen();
        Probe.Fire(s);
        listener.Dispose();
    }

    // K12. ListenOnceAsync roots its listener, and its result is a task.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOnceAsyncIsRooted(StreamSink<int> s, List<int> seen)
    {
        Task<int> next = s.ListenOnceAsync();
        Probe.Fire(s);

        if (next.IsCompleted)
        {
            seen.Add(next.Result);
        }
    }

    // K13. A ListenOnce kept until its firing.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOnceIntoALocalReadAfter(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.ListenOnce(seen.Add);
        Probe.Fire(s);
        GC.KeepAlive(listener);
    }

    // K14. A method of the project with the name Listen, which keeps the listener of the library.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenOfTheProject(StreamSink<int> s, List<int> seen)
    {
        Holder.Listen(s: s, handler: seen.Add);
        Probe.Fire(s);
        Holder.Listener = null;
    }

    // K15. A local that a subsequent declarator of the same statement reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalReadInItsStatement(StreamSink<int> s, List<int> seen)
    {
        IListener first = s.Listen(seen.Add), second = first;
        Probe.Fire(s);
        GC.KeepAlive(second);
    }

    // K16. A local that a lambda made before the listen reads, and the shape runs the lambda after
    // the send.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalThatAnEarlierLambdaReads(StreamSink<int> s, List<int> seen)
    {
        IListener? listener = null;
        Action stop = () => listener?.Dispose();
        listener = s.Listen(seen.Add);
        Probe.Fire(s);
        stop();
    }

    // K17. A local that the body of an expression lambda sets. The lambda captures the local.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalThatAnExpressionLambdaSets(StreamSink<int> s, List<int> seen)
    {
        IListener? listener = null;
        Action listen = () => listener = s.Listen(seen.Add);
        listen();
        Probe.Fire(s);
        GC.KeepAlive(listener);
    }

    // K18. A using declaration with the type written. It disposes the listener at the end of the
    // block, thus it holds the listener until then.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoATypedUsingDeclaration(StreamSink<int> s, List<int> seen)
    {
        using IListener listener = s.Listen(seen.Add);
        Probe.Fire(s);
    }

    // K19. The same with var.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoAUsingDeclaration(StreamSink<int> s, List<int> seen)
    {
        using var listener = s.Listen(seen.Add);
        Probe.Fire(s);
    }

    // K20. A using statement with no local. It holds the listener to the end of its block.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsTheResourceOfAUsingStatement(StreamSink<int> s, List<int> seen)
    {
        using (s.Listen(seen.Add))
        {
            Probe.Fire(s);
        }
    }

    // M01. The field of an owner that nothing holds. The rule does not see the owner.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoTheFieldOfADroppedOwner(StreamSink<int> s, List<int> seen)
    {
        _ = new Owner(s: s, seen: seen);
    }

    // M02. An element of a list that nothing holds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoADroppedList(StreamSink<int> s, List<int> seen)
    {
        List<IListener> keep = [s.Listen(seen.Add)];
    }

    // M04. A composite of a list that nothing holds. The rule does not know what CreateComposite makes, as for Append.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoADroppedCompositeOfAList(StreamSink<int> s, List<int> seen)
    {
        Listener.CreateComposite([s.Listen(seen.Add)]);
    }

    // M05. The same for a composite of a sequence.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoADroppedCompositeOfASequence(StreamSink<int> s, List<int> seen)
    {
        Listener.CreateComposite(Sequences.Once(() => s.Listen(seen.Add)));
    }

    // M03. A local that a lambda reads, and nothing holds the lambda.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenIntoALocalThatADroppedLambdaReads(StreamSink<int> s, List<int> seen)
    {
        IListener listener = s.Listen(seen.Add);
        Action stop = () => listener.Dispose();
    }

    // A01. The status of ListenAsync, dropped by a statement of the call alone. The status holds
    // the pipeline as a listener holds its handler. The handler starts on the thread of the send,
    // after the transaction of the send. Thus, the list has 1 before the send returns.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsyncAsAStatement(StreamSink<int> s, List<int> seen)
    {
        s.ListenAsync( // SF2001
            handleException: static _ => { },
            handler: Work.Into(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
    }

    // A02. The same with MapAsync.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void MapAsyncAsAStatement(StreamSink<int> s, List<int> seen)
    {
        s.MapAsync( // SF2001
            results: Stream.CreateSink<int>(),
            errors: Stream.CreateSink<Exception>(),
            handleException: static _ => { },
            operation: Work.MapInto(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
    }

    // A03. A discard of the status.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsyncIntoADiscard(StreamSink<int> s, List<int> seen)
    {
        _ = s.ListenAsync( // SF2001
            handleException: static _ => { },
            handler: Work.Into(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
    }

    // A04. A local of the base type that nothing reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void MapAsyncIntoALocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        AsyncMapStatus status = s.MapAsync( // SF2001
            results: Stream.CreateSink<int>(),
            errors: Stream.CreateSink<Exception>(),
            handleException: static _ => { },
            operation: Work.MapInto(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
    }

    // A05. A using declaration holds the status to the end of the block.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsyncIntoAUsingDeclaration(StreamSink<int> s, List<int> seen)
    {
        using var status = s.ListenAsync(
            handleException: static _ => { },
            handler: Work.Into(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
        Probe.Fire(s);
    }

    // A06. A local that later code reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void MapAsyncIntoALocalThatLaterCodeReads(StreamSink<int> s, List<int> seen)
    {
        var status = s.MapAsync(
            results: Stream.CreateSink<int>(),
            errors: Stream.CreateSink<Exception>(),
            handleException: static _ => { },
            operation: Work.MapInto(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
        Probe.Fire(s);
        GC.KeepAlive(status);
    }

    // A07. Only IsRunningCell of the status is kept. The async page says that a cell from the status
    // holds the pipeline. The rule does not report a call whose result the code reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ListenAsyncWhoseIsRunningIsKept(StreamSink<int> s, List<int> seen)
    {
        Cell<bool> running = s.ListenAsync(
            handleException: static _ => { },
            handler: Work.Into(seen),
            strategy: AsyncConcurrencyStrategy.Parallel())
            .IsRunningCell;
        Probe.Fire(s);
        GC.KeepAlive(running);
    }

    // A08. A group takes a status from a local. Add gives back the status that the group holds, thus the
    // statement drops nothing.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddAStatusFromALocalToAGroup(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        AsyncMapStatus status = s.MapAsync(
            results: Stream.CreateSink<int>(),
            errors: Stream.CreateSink<Exception>(),
            handleException: static _ => { },
            operation: Work.MapInto(seen),
            strategy: AsyncConcurrencyStrategy.Parallel());
        group.Add(status);
        Probe.Fire(s);
        GC.KeepAlive(group);
    }

    // A09. A group takes the status of ListenAsync from the call.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddTheStatusOfACallToAGroup(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        group.Add(
            s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel()));
        Probe.Fire(s);
        GC.KeepAlive(group);
    }

    // A10. Sample gives back the status that the cell holds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void SampleACellOfAStatus(StreamSink<int> s, List<int> seen)
    {
        Cell<AsyncMapStatus<int, int>> cell = Cell.Constant(
            s.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: static _ => { },
                operation: Work.MapInto(seen),
                strategy: AsyncConcurrencyStrategy.Parallel()));
        cell.Sample();
        Probe.Fire(s);
        GC.KeepAlive(cell);
    }

    // A11. ValueOr gives back the status that the maybe holds. Functional is not the library, thus the
    // rule does not read the call.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ValueOrOfAMaybeOfAStatus(StreamSink<int> s, List<int> seen)
    {
        Maybe<AsyncListenStatus<int>> maybe = Maybe.Some(
            s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel()));
        maybe.ValueOr(maybe.ValueOrDefault()!);
        Probe.Fire(s);
        GC.KeepAlive(maybe);
    }

    // A12. Transaction.Run gives back the status that its function makes, and nothing else holds it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAStatus(StreamSink<int> s, List<int> seen) =>
        Transaction.Run( // SF2001
            () => s.MapAsync(
                results: Stream.CreateSink<int>(),
                errors: Stream.CreateSink<Exception>(),
                handleException: static _ => { },
                operation: Work.MapInto(seen),
                strategy: AsyncConcurrencyStrategy.Parallel()));

    // R01. Transaction.Run gives back the listener that its function makes, and nothing else holds it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAListener(StreamSink<int> s, List<int> seen)
    {
        Transaction.Run(() => s.Listen(seen.Add)); // SF2001
    }

    // R02. The same with a block, and with a call to Run in it.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAListenerInABlock(StreamSink<int> s, List<int> seen)
    {
        Transaction.Run(() => // SF2001
        {
            Stream<int> mapped = s.Map(static x => x);
            return Transaction.Run(() => mapped.Listen(seen.Add));
        });
    }

    // R03. A local of the function that only takes the listener and gives it back.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAListenerFromALocal(StreamSink<int> s, List<int> seen)
    {
        _ = Transaction.Run(() => // SF2001
        {
            IListener listener = s.Listen(seen.Add);
            return listener;
        });
    }

    // R04. The function gives back a listener on one path only.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAListenerOnOnePath(StreamSink<int> s, List<int> seen)
    {
        Transaction.Run(() => seen.Count == 0 ? s.Listen(seen.Add) : Listener.Empty); // SF2001
    }

    // R05. A ForwardReference gives back the listener that its function makes.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ForwardReferenceOfAListener(StreamSink<int> s, List<int> seen)
    {
        ForwardReference<IListener>.WithoutCaptures(_ => s.Listen(seen.Add)); // SF2001
    }

    // R06. A local that later code reads.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAListenerIntoALocalReadAfter(StreamSink<int> s, List<int> seen)
    {
        IListener listener = Transaction.Run(() => s.Listen(seen.Add));
        Probe.Fire(s);
        GC.KeepAlive(listener);
    }

    // R07. The function puts the listener in a field, and gives back the listener that the field holds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunThatSetsAField(StreamSink<int> s, List<int> seen)
    {
        Transaction.Run(() => Holder.Listener = s.Listen(seen.Add));
        Probe.Fire(s);
        Holder.Listener = null;
    }

    // R08. The function adds the status to a group, and gives back the status that the group holds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunThatAddsToAGroup(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        Transaction.Run(() => group.Add(
            s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel())));
        Probe.Fire(s);
        GC.KeepAlive(group);
    }

    // R09. The function puts the status in a field in a block, and gives back the field.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunThatReadsAField(StreamSink<int> s, List<int> seen)
    {
        Transaction.Run(() =>
        {
            Holder.Status = s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel());
            return Holder.Status;
        });
        Probe.Fire(s);
        Holder.Status = null;
    }

    // R10. The function puts the listener of its local in a list also.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunWhoseLocalGoesIntoAList(StreamSink<int> s, List<int> seen)
    {
        List<IListener> keep = [];
        Transaction.Run(() =>
        {
            IListener listener = s.Listen(seen.Add);
            keep.Add(listener);
            return listener;
        });
        Probe.Fire(s);
        GC.KeepAlive(keep);
    }

    // R11. The function is a method group, which the rule does not read. A status is then a new one.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void TransactionRunOfAMethodGroupThatGivesAStatus(StreamSink<int> s, List<int> seen)
    {
        Transaction.Run(Start); // SF2001
        return;

        AsyncListenStatus<int> Start() =>
            s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel());
    }

    // G01. A group in a local that only takes a listener. Nothing holds the group.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddAListenerToAGroupThatNothingHolds(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new(); // SF2001
        group.Add(s.Listen(seen.Add));
    }

    // G02. The same with a status, and with no local.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddAStatusToAGroupWithNoName(StreamSink<int> s, List<int> seen)
    {
        new DisposableGroup().Add( // SF2001
            s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel()));
    }

    // G03. A local takes the result of the Add, and nothing reads that local.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddToAGroupIntoALocalThatNothingReads(StreamSink<int> s, List<int> seen)
    {
        var group = new DisposableGroup(); // SF2001
        var status = group.Add(
            s.ListenAsync(
                handleException: static _ => { },
                handler: Work.Into(seen),
                strategy: AsyncConcurrencyStrategy.Parallel()));
    }

    // G04. A later disposal holds the group.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddToAGroupThatLaterCodeDisposes(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        group.Add(s.Listen(seen.Add));
        Probe.Fire(s);
        group.Dispose();
    }

    // G05. A using declaration holds the group.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddToAGroupInAUsingDeclaration(StreamSink<int> s, List<int> seen)
    {
        using DisposableGroup group = new();
        group.Add(s.Listen(seen.Add));
        Probe.Fire(s);
    }

    // G06. Later code reads the result of the Add, which holds the listener.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddToAGroupIntoALocalReadAfter(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        IListener listener = group.Add(s.Listen(seen.Add));
        Probe.Fire(s);
        GC.KeepAlive(listener);
    }

    // G07. The group takes a listener that a different local holds.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddAKeptListenerToAGroupThatNothingHolds(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        IListener listener = s.Listen(seen.Add);
        group.Add(listener);
        Probe.Fire(s);
        GC.KeepAlive(listener);
    }

    // G08. A lambda uses the group, and the shape runs the lambda after the send.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void AddToAGroupThatALambdaDisposes(StreamSink<int> s, List<int> seen)
    {
        DisposableGroup group = new();
        Action stop = () => group.Dispose();
        group.Add(s.Listen(seen.Add));
        Probe.Fire(s);
        stop();
    }
}

public static class Work
{
    // A handler of ListenAsync that adds each input to the list.
    public static Func<int, CancellationToken, Task> Into(List<int> seen) =>
        (x, _) =>
        {
            seen.Add(x);
            return Task.CompletedTask;
        };

    // An operation of MapAsync that adds each input to the list.
    public static MapAsyncOperation<int, int> MapInto(List<int> seen) =>
        (x, results, _) =>
        {
            seen.Add(x);
            return Task.FromResult(results.FromValue(x));
        };
}

public static class Holder
{
    public static IListener? Listener;

    public static AsyncListenStatus<int>? Status;

    public static IListener Listen(StreamSink<int> s, Action<int> handler) => Listener = s.Listen(handler);
}

public sealed class Owner
{
    private readonly IListener listener;

    public Owner(StreamSink<int> s, List<int> seen) => this.listener = s.Listen(seen.Add);

    public void Stop() => this.listener.Dispose();
}

// A lazy sequence: the composite reads it, and that read makes the listener.
public static class Sequences
{
    public static IEnumerable<IListener> Once(Func<IListener> make)
    {
        yield return make();
    }
}

public static class Probe
{
    // Collects, so that a listener that nothing holds goes, and then sends 1.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fire(StreamSink<int> s)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        s.Send(1);
    }
}
