using System;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     The base of the exception for the Task of an Execute call where a MapAsync
///     pipeline cannot record the end of the item.
/// </summary>
/// <remarks>
///     <para>
///         A throw stopped the send of the outcome, and a throw also stopped the
///         end of the item. The item stays in ItemsCell, and IsRunningCell stays true,
///         until the pipeline can end the item.
///     </para>
///     <para>
///         The Task does not wait for that end. Thus, code that waits for the Task
///         can see that the item stays in ItemsCell.
///     </para>
///     <para>
///         <see cref="Exception.InnerException" /> is the report that the errors
///         get, a <see cref="MapAsyncDeliveryExceptionBase" />.
///     </para>
///     <para>
///         Each language package derives one sealed type from this base, with the
///         name MapAsyncEndNotRecordedException. A pipeline always gives that type.
///         It adds Report, which holds the report with the type of that package.
///     </para>
/// </remarks>
[PublicAPI]
// ReSharper disable once InheritdocConsiderUsage
public abstract class MapAsyncEndNotRecordedExceptionBase : Exception
{
    internal const string DefaultMessage =
        "A MapAsync pipeline could not record the end of an item, because each transaction of that end "
        + "failed. The item stays in Items until a retry of the end commits. The pipeline tries the end "
        + "again after each subsequent transaction of the pipeline. See the inner exception.";

    // Internal, and not protected: only the language packages derive from this base. Each one
    // gives MapAsyncImpl the function that makes its own type.
    internal MapAsyncEndNotRecordedExceptionBase(string? message)
        : base(message)
    {
    }

    internal MapAsyncEndNotRecordedExceptionBase(string? message, Exception? innerException)
        : base(message: message, innerException: innerException)
    {
    }
}
