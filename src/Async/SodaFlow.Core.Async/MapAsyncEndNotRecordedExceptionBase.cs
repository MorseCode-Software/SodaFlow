using System;
using JetBrains.Annotations;

namespace SodaFlow.Async;

/// <summary>
///     The base of the exception that the Task of an Execute call fails with when
///     a MapAsync pipeline cannot record the end of the item of that call.
/// </summary>
/// <remarks>
///     <para>
///         A listener that throws can stop the send of an outcome. The pipeline then
///         ends the item again, in a second transaction that sends nothing. A
///         listener can stop that second transaction also. Then the pipeline cannot
///         record the end. The item stays in Items, and IsRunning stays true. The
///         pipeline tries the end again after each subsequent transaction of the
///         pipeline. The item stays in Items until a retry commits.
///     </para>
///     <para>
///         The Task does not wait for a retry. It fails immediately with this
///         exception. Thus, code that waits for the Task can see that the item is
///         still in Items. After an end that the pipeline records, the item is not
///         in Items. The Task then gives the result or an exception, or the pipeline
///         cancels it.
///     </para>
///     <para>
///         <see cref="Exception.InnerException" /> is the report that the errors
///         get, a <see cref="MapAsyncDeliveryExceptionBase" />. The exception of the
///         listener that stopped the second transaction goes to handleException,
///         with the first failure, in an AggregateException.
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
        "A MapAsync pipeline could not record the end of an item, because a listener threw in each transaction "
        + "of that end. The item stays in Items until a retry of the end commits. The pipeline tries the end "
        + "again after each subsequent transaction of the pipeline. See the inner exception.";

    // Internal, and not protected: only the language packages derive from this base. Each one
    // gives MapAsyncImpl the function that makes its own type.
    internal MapAsyncEndNotRecordedExceptionBase(string message)
        : base(message)
    {
    }

    internal MapAsyncEndNotRecordedExceptionBase(string message, Exception innerException)
        : base(message: message, innerException: innerException)
    {
    }
}
