using System;
using System.ComponentModel;
using System.Windows.Input;

namespace SodaFlow.Bindable.ObjectModel.Tests;

internal static class TestUtility
{
    internal static IDisposable ListenForValueChanges<T>(this IReadableBindableValue<T> bindableValue, Action<T> action)
    {
        bindableValue.PropertyChanged += Handler;

        return new ActionDisposable(() => bindableValue.PropertyChanged -= Handler);

        void Handler(object? sender, PropertyChangedEventArgs args)
        {
            if (sender is IReadableBindableValue<T> notified
                && args.PropertyName == nameof(IReadableBindableValue<>.Value))
            {
                action(notified.Value);
            }
        }
    }

    /// <summary>
    ///     Attaches a handler that does nothing, as a binding engine attaches one. A
    ///     bindable follows its cell only while a handler is attached. The first
    ///     handler posts the link, thus this links now only with a scheduler that runs
    ///     a post at once.
    /// </summary>
    internal static T Linked<T>(this T bindable)
        where T : INotifyPropertyChanged
    {
        bindable.PropertyChanged += static (_, _) => { };

        return bindable;
    }

    /// <summary>
    ///     Attaches a handler that does nothing, and runs the queue of a scheduler that
    ///     holds its posts. The first handler posts the link, thus the bindable follows
    ///     its cell after that run.
    /// </summary>
    internal static T Linked<T>(this T bindable, Func<int> runTheQueue)
        where T : INotifyPropertyChanged
    {
        bindable.PropertyChanged += static (_, _) => { };
        _ = runTheQueue();

        return bindable;
    }

    /// <summary>
    ///     Attaches a handler that does nothing to <see cref="ICommand.CanExecuteChanged" />,
    ///     and runs the queue of a scheduler that holds its posts. See
    ///     <see cref="Linked{T}(T, Func{int})" />.
    /// </summary>
    internal static T LinkedCommand<T>(this T command, Func<int> runTheQueue)
        where T : ICommand
    {
        command.CanExecuteChanged += static (_, _) => { };
        _ = runTheQueue();

        return command;
    }

    /// <summary>
    ///     Attaches a handler that does nothing to <see cref="ICommand.CanExecuteChanged" />,
    ///     as a binding engine attaches one. A command follows its availability cell only
    ///     while a handler is attached.
    /// </summary>
    internal static T LinkedCommand<T>(this T command)
        where T : ICommand
    {
        command.CanExecuteChanged += static (_, _) => { };

        return command;
    }

    // ReSharper disable once ConvertToPrimaryConstructor - a primary constructor here cannot satisfy
    // the settings of this solution. They do not permit the capture of its parameter in Dispose,
    // and a field that holds the parameter instead gets a report that it must be that
    // parameter.
    private sealed class ActionDisposable : IDisposable
    {
        private readonly Action onDispose;

        public ActionDisposable(Action onDispose) => this.onDispose = onDispose;

        /// <inheritdoc />
        public void Dispose() => this.onDispose();
    }
}
