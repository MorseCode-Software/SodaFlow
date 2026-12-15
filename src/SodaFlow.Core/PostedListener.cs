using System;
using System.Threading;

namespace SodaFlow;

/// <summary>
///     The listener of ListenOn in each language. The graph gives each value to a
///     post function in the transaction. The post function puts the call of the
///     handler in a queue, and the handler runs out of the transaction lock.
/// </summary>
/// <remarks>
///     The call to the post function occurs in the transaction, with the lock held.
///     Thus, the queue gets the values in the sequence of the transactions, also when
///     the transactions are on different threads. A listener that runs the handler
///     on the sending thread after the lock is free does not keep that sequence.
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

        internal void Post(T value) => this.post(() => this.Run(value));

        internal void Stop() => Volatile.Write(location: ref this.isStopped, value: true);

        private void Run(T value)
        {
            if (Volatile.Read(location: ref this.isStopped))
            {
                return;
            }

            this.handler(value);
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
