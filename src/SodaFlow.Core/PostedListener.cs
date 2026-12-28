using System;
using System.Threading;

namespace SodaFlow;

/// <summary>
///     The listener of ListenOn in each language. The graph gives each value to a
///     post function when the transaction commits. The post function puts the call
///     of the handler in a queue, and the handler runs out of the transaction lock.
/// </summary>
/// <remarks>
///     <para>
///         The call to the post function occurs in the transaction, with the lock held.
///         Thus, the queue gets the values in the sequence of the transactions, also when
///         the transactions are on different threads. A listener that runs the handler
///         on the sending thread after the lock is free does not keep that sequence.
///     </para>
///     <para>
///         The call occurs after the last actions, and only when the transaction
///         commits. A listener can fire, and then a step after it can fail the
///         transaction. The post function then gets no value from that transaction.
///     </para>
///     <para>
///         A throw from the post function does not cause the transaction to fail,
///         because the transaction committed. The other after-last actions and the
///         posted actions run. Then the caller of the transaction gets the exception.
///     </para>
/// </remarks>
internal static class PostedListener
{
    internal static IListener ListenOnImpl<T>(Stream<T> stream, Action<Action> post, Action<T> handler)
    {
        ThrowHelper.ThrowIfNull(argument: stream, paramName: nameof(stream));
        ThrowHelper.ThrowIfNull(argument: post, paramName: nameof(post));
        ThrowHelper.ThrowIfNull(argument: handler, paramName: nameof(handler));

        PostedHandler<T> posted = new(post: post, handler: handler);

        return new StoppingListener<T>(handler: posted, listener: stream.ListenImpl(posted.Post));
    }

    internal static IListener ListenOnImpl<T>(Cell<T> cell, Action<Action> post, Action<T> handler)
    {
        ThrowHelper.ThrowIfNull(argument: cell, paramName: nameof(cell));
        ThrowHelper.ThrowIfNull(argument: post, paramName: nameof(post));
        ThrowHelper.ThrowIfNull(argument: handler, paramName: nameof(handler));

        PostedHandler<T> posted = new(post: post, handler: handler);

        return new StoppingListener<T>(handler: posted, listener: cell.ListenImpl(posted.Post));
    }

    private sealed class PostedHandler<T>(in Action<Action> post, in Action<T> handler)
    {
        private readonly Action<T> handler = handler;

        private readonly Action<Action> post = post;

        // A value can be in the queue when the listener stops. The check of this flag where the
        // queue runs stops that value. Thus, after Dispose returns on the thread of the queue, the
        // handler does not run again.
        private bool isStopped;

        // The value goes to the post function only when the transaction commits. An after-last
        // action runs after each step of the transaction, still with the lock held. Thus, the
        // queue keeps the sequence of the firings and of the transactions.
        //
        // One object for each value is the after-last action and carries the value. Its Run method
        // is the action that the post function gets. Before, a closure and a delegate made the
        // commit, a no-op delegate made the discard, and a second closure and delegate made the
        // posted action.
        internal void Post(T value) =>
            TransactionInternal.CurrentTransaction().AfterLast(new PostedValue(handler: this, value: value));

        internal void Stop() => Volatile.Write(location: ref this.isStopped, value: true);

        private void Run(T value)
        {
            if (Volatile.Read(location: ref this.isStopped))
            {
                return;
            }

            this.handler(value);
        }

        // One value on its way to the post function. A failed transaction posts nothing, thus the
        // discard does nothing.
        private sealed class PostedValue(in PostedHandler<T> handler, in T value) : ILastAction
        {
            private readonly PostedHandler<T> handler = handler;

            private readonly T value = value;

            void ILastAction.Commit(TransactionInternal transaction) => this.handler.post(this.Run);

            void ILastAction.Discard(TransactionInternal transaction)
            {
            }

            private void Run() => this.handler.Run(this.value);
        }
    }

    // It stops the values in the queue, and then the listener on the graph.
    private sealed class StoppingListener<T>(in PostedHandler<T> handler, in IListener listener) : IListener
    {
        private readonly PostedHandler<T> handler = handler;

        private readonly IListener listener = listener;

        public void Dispose()
        {
            this.handler.Stop();
            this.listener.Dispose();
        }
    }
}
