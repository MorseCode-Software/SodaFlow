using System;
using SodaFlow.Functional;

namespace SodaFlow.Bindable.ObjectModel;

/// <summary>The commands that the factory builds for the C# surface.</summary>
internal static class BindableActions
{
    internal sealed class BindableAction : BindableCoreExtensionMethods.BindableAction<Unit>, IBindableAction
    {
        internal BindableAction(
            StreamSink<Unit> firingsStreamSink,
            Cell<bool>? isEnabledCell,
            IBindingScheduler scheduler)
            : base(firingsStreamSink: firingsStreamSink, isEnabledCell: isEnabledCell, scheduler: scheduler)
        {
        }

        /// <inheritdoc />
        /// <remarks>
        ///     A command with no parameter discards its parameter. Thus, the type of that
        ///     parameter cannot be incorrect.
        /// </remarks>
        protected override void ValidateParameter(object? value)
        {
        }

        /// <inheritdoc />
        protected override void SendValue(StreamSink<Unit> streamSink, object? value) =>
            streamSink.SendImpl(Unit.Value);
    }

    internal sealed class BindableMaybeAction<T> : BindableCoreExtensionMethods.BindableAction<Maybe<T>>
        where T : notnull
    {
        internal BindableMaybeAction(
            StreamSink<Maybe<T>> firingsStreamSink,
            Cell<bool>? isEnabledCell,
            IBindingScheduler scheduler)
            : base(firingsStreamSink: firingsStreamSink, isEnabledCell: isEnabledCell, scheduler: scheduler)
        {
        }

        private static InvalidOperationException GetInvalidTypeException(object value) =>
            new(
                "The command parameter must be of type "
                + typeof(T).FullName
                + ", "
                + typeof(Maybe<T>).FullName
                + ", or null, but it is "
                + value.GetType().FullName
                + ".");

        /// <inheritdoc />
        /// <remarks>
        ///     The parameter can be a <typeparamref name="T" />, a
        ///     <see cref="Maybe{T}" />, or <see langword="null" />. A parameter of a
        ///     different type throws.
        /// </remarks>
        protected override void ValidateParameter(object? value)
        {
            if (value is null or T or Maybe<T>)
            {
                return;
            }

            throw GetInvalidTypeException(value);
        }

        /// <inheritdoc />
        protected override void SendValue(StreamSink<Maybe<T>> streamSink, object? value) =>
            streamSink.SendImpl(
                value switch
                {
                    Maybe<T> typedMaybeValue => typedMaybeValue,
                    T typedValue => Maybe.Some(typedValue),
                    null => Maybe.None,
                    _ => throw GetInvalidTypeException(value)
                });
    }
}
