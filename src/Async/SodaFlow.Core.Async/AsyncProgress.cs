using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     One report of the progress of an item of an
///     <see cref="AsyncPipeline{TInput,TProgress,TResult}" />: the input of the
///     item, and the value that its operation reported.
/// </summary>
/// <typeparam name="TInput">The type of the input values.</typeparam>
/// <typeparam name="TProgress">The type of the reported values.</typeparam>
[PublicAPI]
public sealed class AsyncProgress<TInput, TProgress>
{
    /// <summary>Holds an input with a value that its operation reported.</summary>
    /// <param name="input">The input of the operation.</param>
    /// <param name="value">The reported value.</param>
    public AsyncProgress(TInput input, TProgress value)
    {
        this.Input = input;
        this.Value = value;
    }

    /// <summary>The input of the operation, as the source stream gave it.</summary>
    public TInput Input { get; }

    /// <summary>The value that the operation reported.</summary>
    public TProgress Value { get; }
}
